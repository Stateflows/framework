using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Routing.Matching;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Registration;
using Stateflows.Entities;
using Stateflows.Activities;
using Stateflows.Activities.Registration.Interfaces;
using Stateflows.Activities.Registration.Interfaces.Base;
using Stateflows.Extensions.MinimalAPIs.Interfaces;
using Stateflows.StateMachines;
using Stateflows.StateMachines.Registration.Interfaces;
using Stateflows.StateMachines.Registration.Interfaces.Base;

namespace Stateflows.Extensions.MinimalAPIs;
   
/// <summary>Registers custom behavior endpoints and maps Stateflows' generated HTTP API.</summary>
/// <remarks>See <see href="https://github.com/Stateflows/framework/wiki/6.4.-Minimal-APIs"/>.</remarks>
public static class DependencyInjection
{
    /// <summary>Enables version dispatch and embedded entity scope selection for behavior endpoints, and combines versioned OpenAPI contracts.</summary>
    /// <remarks>
    /// Register before building the application. Each version retains its own binding, authorization, middleware metadata and endpoint filters.
    /// This registration is required to expose embedded entity endpoints.
    /// Resolve the request's tenant before routing. OpenAPI uses oneOf for distinct version-specific contracts, which must be mutually exclusive.
    /// </remarks>
    public static IServiceCollection AddStateflowsMinimalAPIs(this IServiceCollection services)
    {
        services.TryAddSingleton<BehaviorVersionDispatchRegistration>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<MatcherPolicy, BehaviorVersionMatcherPolicy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<MatcherPolicy, EmbeddedEndpointMatcherPolicy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<OpenApiOptions>, BehaviorVersionDispatchOpenApiOptions>());
        return services;
    }

    internal sealed record CustomEndpointRegistration(BehaviorClass BehaviorClass, int Version, string? Scope,
        System.Action<IEndpointsBuilder> Configure);

    internal sealed class CustomEndpointRegistrations
    {
        public List<CustomEndpointRegistration> StateMachines { get; } = [];
        public List<CustomEndpointRegistration> Activities { get; } = [];
    }

    private static CustomEndpointRegistrations GetCustomEndpointRegistrations(IBehaviorBuilder builder)
    {
        var services = builder.RegistrationServices;
        var descriptor = services.FirstOrDefault(service => service.ServiceType == typeof(CustomEndpointRegistrations));
        if (descriptor != null)
            return (CustomEndpointRegistrations)descriptor.ImplementationInstance!;

        var registrations = new CustomEndpointRegistrations();
        services.AddSingleton(registrations);
        return registrations;
    }
    
    /// <summary>
    /// Registers custom Minimal API endpoints scoped to a State Machine state.
    /// </summary>
    /// <remarks>Endpoints are available only while the containing state is active.</remarks>
    /// <typeparam name="TReturn">Fluent state builder returned after registration.</typeparam>
    /// <param name="stateBuilder">State whose active configuration controls endpoint availability.</param>
    /// <param name="endpointsBuilder">Callback defining the custom routes and handlers.</param>
    /// <returns>The original state builder.</returns>
    public static TReturn AddEndpoints<TReturn>(this IStateEvents<TReturn> stateBuilder,
        System.Action<IEndpointsBuilder> endpointsBuilder)
    {
        var behaviorBuilder = (IBehaviorBuilder)stateBuilder;
        var stateMachineClass = behaviorBuilder.BehaviorClass;
        var stateName = ((IStateBuilderInfo)stateBuilder).Name;
        GetCustomEndpointRegistrations(behaviorBuilder).StateMachines.Add(
            new(stateMachineClass, behaviorBuilder.BehaviorVersion, stateName, endpointsBuilder));
        
        return (TReturn)stateBuilder;
    }

    /// <summary>
    /// Registers custom Minimal API endpoints for a State Machine class.
    /// </summary>
    /// <typeparam name="TReturn">Fluent State Machine builder returned after registration.</typeparam>
    /// <param name="stateMachineBuilder">Definition receiving the endpoints.</param>
    /// <param name="endpointsBuilder">Callback defining the custom routes and handlers.</param>
    /// <returns>The original State Machine builder.</returns>
    public static TReturn AddEndpoints<TReturn>(this IStateMachineEvents<TReturn> stateMachineBuilder,
        System.Action<IEndpointsBuilder> endpointsBuilder)
    {
        var behaviorBuilder = (IBehaviorBuilder)stateMachineBuilder;
        GetCustomEndpointRegistrations(behaviorBuilder).StateMachines.Add(new(behaviorBuilder.BehaviorClass, behaviorBuilder.BehaviorVersion, null, endpointsBuilder));

        return (TReturn)stateMachineBuilder;
    }

    /// <summary>
    /// Registers custom Minimal API endpoints for an Activity class.
    /// </summary>
    /// <typeparam name="TReturn">Fluent Activity builder returned after registration.</typeparam>
    /// <param name="activityBuilder">Definition receiving the endpoints.</param>
    /// <param name="endpointsBuilder">Callback defining the custom routes and handlers.</param>
    /// <returns>The original Activity builder.</returns>
    public static TReturn AddEndpoints<TReturn>(this IActivityEvents<TReturn> activityBuilder,
        System.Action<IEndpointsBuilder> endpointsBuilder)
    {
        var behaviorBuilder = (IBehaviorBuilder)activityBuilder;
        GetCustomEndpointRegistrations(behaviorBuilder).Activities.Add(new(behaviorBuilder.BehaviorClass, behaviorBuilder.BehaviorVersion, null, endpointsBuilder));

        return (TReturn)activityBuilder;
    }

    /// <summary>
    /// Registers custom Minimal API endpoints scoped to a structured Activity node.
    /// </summary>
    /// <remarks>Endpoints are available only while the containing node is active.</remarks>
    /// <typeparam name="TReturn">Fluent structured-node builder returned after registration.</typeparam>
    /// <param name="structuredActivityBuilder">Node whose active configuration controls endpoint availability.</param>
    /// <param name="endpointsBuilder">Callback defining the custom routes and handlers.</param>
    /// <returns>The original structured-node builder.</returns>
    public static TReturn AddEndpoints<TReturn>(this IStructuredActivityEvents<TReturn> structuredActivityBuilder,
        System.Action<IEndpointsBuilder> endpointsBuilder)
    {
        var behaviorBuilder = (IBehaviorBuilder)structuredActivityBuilder;
        var activityClass = behaviorBuilder.BehaviorClass;
        var nodeName = ((INodeBuilder)structuredActivityBuilder).Name;
        GetCustomEndpointRegistrations(behaviorBuilder).Activities.Add(
            new(activityClass, behaviorBuilder.BehaviorVersion, nodeName, endpointsBuilder));

        return (TReturn)structuredActivityBuilder;
    }

    /// <summary>
    /// Maps discovery, event, and custom endpoints for registered Stateflows behavior definitions.
    /// </summary>
    /// <param name="builder">Application or route group on which to map the API.</param>
    /// <param name="minimalAPIsBuilderAction">Optional callback configuring route prefixes, endpoint rules, interceptors, and validation schemas.</param>
    /// <remarks>
    /// The default prefix is <c>/stateflows</c>. Behavior definitions must be registered before mapping:
    /// mapping visits the registered definitions to discover events and custom endpoints.
    /// Each call owns its prefix, interceptors, and HATEOAS links. Call this method multiple times
    /// with distinct prefixes to expose independent API layers for the same behaviors.
    /// Endpoint conventions, including authorization, must be configured for the application's needs.
    /// Compatible version-specific routes are shared. With AddStateflowsMinimalAPIs service registration,
    /// different pipelines on the same method/path dispatch by instance version before binding and middleware.
    /// Overlapping definitions within one version still fail mapping, except for the same embedded entity operation exposed in different scopes.
    /// Instance-list routes cannot dispatch by instance version.
    /// Before executing a version-specific endpoint, the instance's definition version is checked and a
    /// mismatch returns 404. Non-dispatched routes use endpoint filters, so binding may fail before their check.
    /// Version checks are not atomic with a concurrent reset. HATEOAS links are filtered by the instance's definition version.
    /// OpenAPI operations describe supported definition versions and document the optional
    /// <c>x-stateflows-behavior-version</c> header on instance endpoints.
    /// </remarks>
    public static void MapStateflowsMinimalAPIsEndpoints(this IEndpointRouteBuilder builder, System.Action<IMinimalAPIsBuilder>? minimalAPIsBuilderAction = null)
    {
        var interceptors = GetInterceptors(builder, minimalAPIsBuilderAction, out var minimalAPIsBuilder);

        var interceptor = new Interceptor(interceptors)
        {
            ValidationSchemaMappers = new Dictionary<Type, System.Action<System.ComponentModel.DataAnnotations.ValidationAttribute, Microsoft.OpenApi.OpenApiSchema>>(minimalAPIsBuilder.ValidationSchemaMappers)
        };
        
        var root = string.IsNullOrEmpty(minimalAPIsBuilder.ApiRoutePrefix)
            ? builder
            : builder.MapGroup($"/{minimalAPIsBuilder.ApiRoutePrefix}");

        var route = "/classes";
        var method = HttpMethods.Get;
        if (interceptor.BeforeGetAllClassesEndpointDefinition(ref method, ref route))
        {
            var allClasses = root.MapMethods(
                route,
                [method],
                (IBehaviorClassesProvider provider) => GetClasses(provider, interceptor)
            )
            .WithTags(nameof(Stateflows));
            
            interceptor.AfterGetAllClassesEndpointDefinition(method, route, allClasses);
        }

        route = "/";
        if (interceptor.BeforeGetAllInstancesEndpointDefinition(ref method, ref route))
        {
            var endpointRouteBuilder = root.MapMethods(
                route,
                [method],
                async (IBehaviorClassesProvider provider, IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
                {
                    tenantAccessor.CurrentTenantId ??= "host";
                    var behaviorClasses = interceptor.FilterBehaviorClasses(provider.AllBehaviorClasses)
                        .ToArray();
                    var contextIds = await storage.GetAllContextIdsAsync(behaviorClasses);
                    return Results.Ok(contextIds.Select(id => new { Id = id }));
                }
            )
            .WithTags(nameof(Stateflows));

            interceptor.AfterGetAllInstancesEndpointDefinition(method, route, endpointRouteBuilder);
        }

        var apiRoutePrefix = string.IsNullOrEmpty(minimalAPIsBuilder.ApiRoutePrefix)
            ? string.Empty
            : $"/{minimalAPIsBuilder.ApiRoutePrefix}";

        EntityVisitor? entityVisitor = null;
        if (builder.ServiceProvider.GetService<IEntitiesRegister>() is { } entities)
        {
            entityVisitor = new EntityVisitor(root, interceptor,
                builder.ServiceProvider.GetRequiredService<ITypeMapper>(),
                builder.ServiceProvider.GetRequiredService<IPayloadsRegister>(), apiRoutePrefix);
            entities.VisitEntitiesAsync(entityVisitor).GetAwaiter().GetResult();
        }
        var embeddedEndpoints = new EmbeddedEndpointRegistry(entityVisitor);

        RegisterActionsApi(builder, interceptor, root, apiRoutePrefix);
        RegisterActivitiesApi(builder, interceptor, root, apiRoutePrefix, embeddedEndpoints);
        RegisterStateMachinesApi(builder, interceptor, root, apiRoutePrefix, embeddedEndpoints);
        RegisterEntitiesApi(builder, interceptor, root, entityVisitor);
    }

    private static IResult GetClasses(IBehaviorClassesProvider provider, Interceptor interceptor, string? behaviorType = null)
    {
        var classes = interceptor.FilterBehaviorClasses(provider.AllBehaviorClasses
            .Where(behaviorClass => behaviorType == null || behaviorClass.Type == behaviorType)).ToArray();
        if (classes.Length == 0)
            return Results.NotFound();

        var versions = (provider as IVersionedBehaviorProvider)?.BehaviorVersions;
        var discovered = classes.Select(behaviorClass => new
        {
            behaviorClass.Type,
            behaviorClass.Name,
            Versions = versions != null && versions.TryGetValue(behaviorClass, out var supportedVersions)
                ? interceptor.FilterBehaviorVersions(behaviorClass, supportedVersions).ToArray() : Array.Empty<int>(),
            HasVersionMetadata = versions != null && versions.TryGetValue(behaviorClass, out var knownVersions) && knownVersions.Length > 0
        }).Where(entry => !entry.HasVersionMetadata || entry.Versions.Length > 0)
            .Select(entry => new { entry.Type, entry.Name, entry.Versions }).ToArray();
        return discovered.Length > 0 ? Results.Ok(discovered) : Results.NotFound();
    }

    private static IEnumerable<IEndpointDefinitionInterceptor> GetInterceptors(IEndpointRouteBuilder builder, System.Action<IMinimalAPIsBuilder>? minimalAPIsBuilderAction, out MinimalAPIsBuilder minimalAPIsBuilder)
    {
        minimalAPIsBuilder = new MinimalAPIsBuilder(builder.ServiceProvider);
        minimalAPIsBuilderAction?.Invoke(minimalAPIsBuilder);
        
        var actionsRegister = builder.ServiceProvider.GetService<IActionsRegister>();
        if (actionsRegister != null)
        {
            var visitor = new ActionConfigurationVisitor(minimalAPIsBuilder);
            actionsRegister.VisitActionsAsync(visitor).GetAwaiter().GetResult();
        }
        
        var activitiesRegister = builder.ServiceProvider.GetService<IActivitiesRegister>();
        if (activitiesRegister != null)
        {
            var visitor = new ActivityConfigurationVisitor(minimalAPIsBuilder);
            activitiesRegister.VisitActivitiesAsync(visitor).GetAwaiter().GetResult();
        }
        
        var stateMachinesRegister = builder.ServiceProvider.GetService<IStateMachinesRegister>();
        if (stateMachinesRegister != null)
        {
            var visitor = new StateMachineConfigurationVisitor(minimalAPIsBuilder);
            stateMachinesRegister.VisitStateMachinesAsync(visitor).GetAwaiter().GetResult();
        }

        var entitiesRegister = builder.ServiceProvider.GetService<IEntitiesRegister>();
        if (entitiesRegister != null)
        {
            var visitor = new EntityConfigurationVisitor(minimalAPIsBuilder);
            entitiesRegister.VisitEntitiesAsync(visitor).GetAwaiter().GetResult();
        }

        return minimalAPIsBuilder.GetInterceptors();
    }

    private static void RegisterActivitiesApi(IEndpointRouteBuilder builder, Interceptor interceptor,
        IEndpointRouteBuilder root, string apiRoutePrefix, EmbeddedEndpointRegistry embeddedEndpoints)
    {
        var activitiesRegister = builder.ServiceProvider.GetService<IActivitiesRegister>();
        if (activitiesRegister != null)
        {
            var route = "/classes/activities";
            var method = HttpMethods.Get;
            if (interceptor.BeforeGetClassesEndpointDefinition(BehaviorType.Activity, ref method, ref route))
            {
                var endpointRouteBuilder = root.MapMethods(
                    route,
                    [method],
                    (IBehaviorClassesProvider provider) => GetClasses(provider, interceptor, ActivityClass.Type)
                )
                .WithTags(nameof(Stateflows));

                interceptor.AfterGetClassesEndpointDefinition(BehaviorType.Activity, method, route, endpointRouteBuilder);
            }

            route = "/activities";
            if (interceptor.BeforeGetInstancesEndpointDefinition(ActivityClass.Type, ref method, ref route))
            {
                var endpointRouteBuilder = root.MapMethods(
                    route,
                    [method],
                    async (IBehaviorClassesProvider provider, IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
                    {
                        tenantAccessor.CurrentTenantId ??= "host";
                        var activityClasses = interceptor.FilterBehaviorClasses(provider.AllBehaviorClasses
                            .Where(c => c.Type == ActivityClass.Type))
                            .ToArray();
                        var contextIds = await storage.GetAllContextIdsAsync(activityClasses);
                        return Results.Ok(contextIds.Select(id => new { Id = id }));
                    }
                )
                .WithTags(nameof(Stateflows));
            
                interceptor.AfterGetInstancesEndpointDefinition(ActivityClass.Type, method, route, endpointRouteBuilder);
            }

            var visitor = new ActivityVisitor(
                root,
                interceptor,
                builder.ServiceProvider.GetRequiredService<ITypeMapper>(),
                builder.ServiceProvider.GetRequiredService<IPayloadsRegister>(),
                apiRoutePrefix,
                embeddedEndpoints
            );

            activitiesRegister.VisitActivitiesAsync(visitor).GetAwaiter().GetResult();
            visitor.RegisterPinEndpoints();

            foreach (var registration in builder.ServiceProvider.GetService<CustomEndpointRegistrations>()?.Activities ?? [])
            {
                visitor.RegisterCustomEndpoints(registration);
            }
        }
    }

    private static void RegisterActionsApi(IEndpointRouteBuilder builder, Interceptor interceptor,
        IEndpointRouteBuilder root, string apiRoutePrefix)
    {
        var actionsRegister = builder.ServiceProvider.GetService<IActionsRegister>();
        if (actionsRegister != null)
        {
            var route = "/classes/actions";
            var method = HttpMethods.Get;
            if (interceptor.BeforeGetClassesEndpointDefinition(BehaviorType.Action, ref method, ref route))
            {
                var endpointRouteBuilder = root.MapMethods(
                    route,
                    [method],
                    (IBehaviorClassesProvider provider) => GetClasses(provider, interceptor, ActionClass.Type)
                )
                .WithTags(nameof(Stateflows));

                interceptor.AfterGetClassesEndpointDefinition(BehaviorType.Action, method, route, endpointRouteBuilder);
            }

            route = "/actions";
            if (interceptor.BeforeGetInstancesEndpointDefinition(ActionClass.Type, ref method, ref route))
            {
                var endpointRouteBuilder = root.MapMethods(
                    route,
                    [method],
                    async (IBehaviorClassesProvider provider, IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
                    {
                        tenantAccessor.CurrentTenantId ??= "host";
                        var actionClasses = interceptor.FilterBehaviorClasses(provider.AllBehaviorClasses
                            .Where(c => c.Type == ActionClass.Type))
                            .ToArray();
                        var contextIds = await storage.GetAllContextIdsAsync(actionClasses);
                        return Results.Ok(contextIds.Select(id => new { Id = id }));
                    }
                )
                .WithTags(nameof(Stateflows));
            
                interceptor.AfterGetInstancesEndpointDefinition(ActionClass.Type, method, route, endpointRouteBuilder);
            }

            var visitor = new ActionVisitor(root, interceptor, builder.ServiceProvider.GetRequiredService<ITypeMapper>(),
                builder.ServiceProvider.GetRequiredService<IPayloadsRegister>(), apiRoutePrefix);

            actionsRegister.VisitActionsAsync(visitor).GetAwaiter().GetResult();
        }
    }

    private static void RegisterStateMachinesApi(IEndpointRouteBuilder builder, Interceptor interceptor,
        IEndpointRouteBuilder root, string apiRoutePrefix, EmbeddedEndpointRegistry embeddedEndpoints)
    {
        var stateMachinesRegister = builder.ServiceProvider.GetService<IStateMachinesRegister>();
        if (stateMachinesRegister != null)
        {
            var route = "/classes/stateMachines";
            var method = HttpMethods.Get;
            if (interceptor.BeforeGetClassesEndpointDefinition(BehaviorType.StateMachine, ref method, ref route))
            {
                var endpointRouteBuilder = root.MapMethods(
                    route,
                    [method],
                    (IBehaviorClassesProvider provider) => GetClasses(provider, interceptor, StateMachineClass.Type)
                )
                .WithTags(nameof(Stateflows));

                interceptor.AfterGetClassesEndpointDefinition(BehaviorType.StateMachine, method, route, endpointRouteBuilder);
            }

            route = "/stateMachines";
            if (interceptor.BeforeGetInstancesEndpointDefinition(StateMachineClass.Type, ref method, ref route))
            {
                var endpointRouteBuilder = root.MapMethods(
                    route,
                    [method],
                    async (IBehaviorClassesProvider provider, IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
                    {
                        tenantAccessor.CurrentTenantId ??= "host";
                        var actionClasses = interceptor.FilterBehaviorClasses(provider.AllBehaviorClasses
                            .Where(c => c.Type == StateMachineClass.Type))
                            .ToArray();
                        var contextIds = await storage.GetAllContextIdsAsync(actionClasses);
                        return Results.Ok(contextIds.Select(id => new { Id = id }));
                    }
                )
                .WithTags(nameof(Stateflows));
            
                interceptor.AfterGetInstancesEndpointDefinition(StateMachineClass.Type, method, route, endpointRouteBuilder);
            }
            
            var visitor = new StateMachineVisitor(
                root,
                interceptor,
                builder.ServiceProvider.GetRequiredService<ITypeMapper>(),
                apiRoutePrefix,
                embeddedEndpoints
            );
            
            stateMachinesRegister.VisitStateMachinesAsync(visitor).GetAwaiter().GetResult();

            foreach (var registration in builder.ServiceProvider.GetService<CustomEndpointRegistrations>()?.StateMachines ?? [])
            {
                visitor.RegisterCustomEndpoints(registration);
            }
        }
    }

    private static void RegisterEntitiesApi(IEndpointRouteBuilder builder, Interceptor interceptor,
        IEndpointRouteBuilder root, EntityVisitor? visitor)
    {
        if (visitor == null)
        {
            return;
        }

        var route = "/classes/entities";
        var method = HttpMethods.Get;
        if (interceptor.BeforeGetClassesEndpointDefinition(BehaviorType.Entity, ref method, ref route))
        {
            var endpointRouteBuilder = root.MapMethods(
                    route,
                    [method],
                    (IBehaviorClassesProvider provider) => GetClasses(provider, interceptor, EntityClass.Type)
                )
                .WithTags(nameof(Stateflows));

            interceptor.AfterGetClassesEndpointDefinition(BehaviorType.Entity, method, route, endpointRouteBuilder);
        }

        var instancesRoute = "/entities";
        var instancesMethod = HttpMethods.Get;
        if (interceptor.BeforeGetInstancesEndpointDefinition(EntityClass.Type, ref instancesMethod, ref instancesRoute))
        {
            var endpointRouteBuilder = root.MapMethods(
                    instancesRoute,
                    [instancesMethod],
                    async (IBehaviorClassesProvider provider, IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
                    {
                        tenantAccessor.CurrentTenantId ??= "host";
                        var entityClasses = interceptor.FilterBehaviorClasses(provider.AllBehaviorClasses
                                .Where(c => c.Type == EntityClass.Type))
                            .ToArray();
                        var contextIds = await storage.GetAllContextIdsAsync(entityClasses);
                        return Results.Ok(contextIds.Select(id => new { Id = id }));
                    }
                )
                .WithTags(nameof(Stateflows));

            interceptor.AfterGetInstancesEndpointDefinition(EntityClass.Type, instancesMethod, instancesRoute, endpointRouteBuilder);
        }

        visitor.RegisterEndpoints();
    }
}