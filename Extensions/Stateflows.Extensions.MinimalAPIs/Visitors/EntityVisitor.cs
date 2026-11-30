using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
using Stateflows.Common;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Extensions.MinimalAPIs.Headers;

namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>
/// Maps Minimal API endpoints for registered Entities. Elements of each Entity are collected while visiting and mapped
/// by <see cref="RegisterEndpoints"/>, so that only the newest version of each Entity is exposed.
/// </summary>
internal class EntityVisitor(
    IEndpointRouteBuilder routeBuilder,
    Interceptor interceptor,
    ITypeMapper typeMapper,
    IPayloadsRegister payloadsRegister
) : Entities.EntityVisitor
{
    private sealed class EntityDefinition(string name, int version)
    {
        public string Name { get; } = name;
        public int Version { get; } = version;
        // keyed by event name: one endpoint per payload name or (mapped) event type
        public Dictionary<string, System.Action> Initializers { get; } = new();
        public Dictionary<string, System.Action> Mutations { get; } = new();
        public Dictionary<Type, System.Action> Projections { get; } = new();
        public Dictionary<Type, System.Action> Queries { get; } = new();
        public Dictionary<string, System.Action> Fields { get; } = new();
        public Dictionary<string, System.Action> NestedFields { get; } = new();
        public Dictionary<string, FieldAccess> FieldAccess { get; } = new();
        public Dictionary<(string Field, string Method), IAuthorizeData[]> AggregateAuthorization { get; } = new();
    }

    private readonly Dictionary<string, EntityDefinition> definitions = new();
    private EntityDefinition? current;

    public Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> HateoasLinks { get; } = new();

    // Runs after all configured interceptors, so it observes the final method and route of every entity endpoint.
    private readonly RouteConflictDetector routeConflicts = new();
    private Interceptor? cachedEntityInterceptor;
    private Interceptor entityInterceptor => cachedEntityInterceptor ??= new([interceptor, routeConflicts]);

    public override Task EntityAddingAsync<TTemplate>(string id, string entityName, int entityVersion,
        BehaviorClass? ownerClass, BehaviorClass? parentClass, bool hasDefaultInstance)
    {
        current = ownerClass == null
            ? new EntityDefinition(entityName, entityVersion)
            : null;

        return Task.CompletedTask;
    }

    public override Task EntityAddedAsync<TTemplate>(string id, string entityName, int entityVersion)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            if (!definitions.TryGetValue(entityName, out var existing) || existing.Version < entityVersion)
            {
                definitions[entityName] = current!;
            }
        }

        current = null;

        return Task.CompletedTask;
    }

    public override Task InitializerAddedAsync<TTemplate, TInitializationEvent>(string id, string entityName, int entityVersion, IReadOnlyList<string> eventNames)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            if (typeof(TInitializationEvent) == typeof(Payload))
            {
                foreach (var eventName in eventNames)
                    current!.Initializers[eventName] = () =>
                        RegisterPayloadEndpoint(entityName, eventName, [BehaviorStatus.NotInitialized]);
            }
            else
            {
                foreach (var (eventName, register) in GetMappedEndpoints<TInitializationEvent>(entityName, [BehaviorStatus.NotInitialized], null))
                    current!.Initializers[eventName] = register;
            }
        }

        return Task.CompletedTask;
    }

    public override Task MutationAddedAsync<TTemplate, TMutationEvent>(string id, string entityName, int entityVersion, IReadOnlyList<string> eventNames)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            var methods = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetMethods())
                .Where(method => method.GetCustomAttribute<MutationAttribute>() is { } attribute &&
                    method.GetParameters() is [var parameter] && parameter.ParameterType == typeof(TMutationEvent) &&
                    (typeof(TMutationEvent) != typeof(Payload) || attribute.EventNames.Any(eventNames.Contains)))
                .Distinct();
            var authorization = GetAccessorAuthorization(methods);
            if (typeof(TMutationEvent) == typeof(Payload))
            {
                foreach (var eventName in eventNames)
                    current!.Mutations[eventName] = () =>
                        RegisterPayloadEndpoint(entityName, eventName, [BehaviorStatus.Initialized], authorization);
            }
            else
            {
                foreach (var (eventName, register) in GetMappedEndpoints<TMutationEvent>(entityName, [BehaviorStatus.Initialized], authorization))
                    current!.Mutations[eventName] = register;
            }
        }

        return Task.CompletedTask;
    }

    public override Task ProjectionAddedAsync<TTemplate, TProjectionTemplate>(string id, string entityName, int entityVersion, PublishScope publishScope)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            var getters = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetProperties())
                .Where(property => property.PropertyType == typeof(TProjectionTemplate) &&
                    property.IsDefined(typeof(ProjectionAttribute)))
                .Select(property => property.GetMethod)
                .Distinct();
            var authorization = GetAccessorAuthorization(getters);
            current!.Projections[typeof(TProjectionTemplate)] = () =>
                RegisterProjectionEndpoint<TProjectionTemplate>(entityName, publishScope.HasFlag(PublishScope.Self), authorization);
        }

        return Task.CompletedTask;
    }

    public override Task QueryAddedAsync<TTemplate, TQuery, TResult>(string id, string entityName, int entityVersion)
    {
        if (IsCurrent(entityName, entityVersion) && IsMappable(typeof(TQuery)))
        {
            var methods = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetMethods())
                .Where(method => method.IsDefined(typeof(QueryAttribute), true) &&
                    method.ReturnType == typeof(TResult) &&
                    method.GetParameters() is [var parameter] && parameter.ParameterType == typeof(TQuery))
                .Distinct().ToArray();
            if (!methods.Any(method => method.IsDefined(typeof(NoApiMappingAttribute), true)))
                current!.Queries[typeof(TQuery)] = () =>
                    RegisterQueryEndpoint<TQuery, TResult>(entityName, GetAccessorAuthorization(methods));
        }
        return Task.CompletedTask;
    }

    public override Task FieldAddedAsync<TTemplate, TField>(string id, string entityName, int entityVersion, string fieldName,
        bool hasDefaultValue, TField defaultValue, bool computed, FieldAccess access)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            current!.FieldAccess[fieldName] = access;
            var properties = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetProperties())
                .Where(property => property.Name == fieldName && property.PropertyType == typeof(TField))
                .Distinct()
                .ToArray();
            if (properties.Any(property => property.IsDefined(typeof(NoApiMappingAttribute), inherit: true)))
            {
                return Task.CompletedTask;
            }
            var mapGetter = !properties.Any(property =>
                property.GetMethod?.IsDefined(typeof(NoApiMappingAttribute), inherit: true) == true);
            var mapSetter = !properties.Any(property =>
                property.SetMethod?.IsDefined(typeof(NoApiMappingAttribute), inherit: true) == true);
            var getterAuthorization = GetAccessorAuthorization(properties.Select(property => property.GetMethod));
            var setterAuthorization = GetAccessorAuthorization(properties.Select(property => property.SetMethod));
            var definition = current!;
            IAuthorizeData[] Authorization(IAuthorizeData[] accessor, string method)
                => definition.AggregateAuthorization.TryGetValue((fieldName, method), out var nested)
                    ? accessor.Concat(nested).ToArray() : accessor;

            current!.Fields[fieldName] = () =>
            {
                if (mapGetter && access.HasFlag(FieldAccess.Get))
                {
                    RegisterFieldGetEndpoint<TField>(entityName, fieldName, Authorization(getterAuthorization, HttpMethods.Get));
                }

                if (mapSetter && access.HasFlag(FieldAccess.Set))
                {
                    RegisterFieldSetEndpoint<TField>(entityName, fieldName, Authorization(setterAuthorization, HttpMethods.Put));
                }
                if (mapSetter && access.HasFlag(FieldAccess.Delete))
                {
                    RegisterFieldDeleteEndpoint(entityName, fieldName, setterAuthorization);
                }
            };
        }

        return Task.CompletedTask;
    }

    public override Task StructuredFieldAddedAsync<TTemplate, TField>(string id, string entityName, int entityVersion,
        string fieldName, StructuredFieldDefinition definition)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            var currentAccess = current!.FieldAccess[fieldName];
            current.AggregateAuthorization[(fieldName, HttpMethods.Get)] = EntityFieldRoutes.AggregateAuthorization(definition, null, HttpMethods.Get);
            current.AggregateAuthorization[(fieldName, HttpMethods.Put)] = EntityFieldRoutes.AggregateAuthorization(definition, null, HttpMethods.Put);
            current!.NestedFields[fieldName] = () => RegisterNestedFields(entityName,
                new EntityFieldRoutes(typeof(TTemplate), fieldName, definition, null, currentAccess, CollectionFieldAccess.None));
        }
        return Task.CompletedTask;
    }

    public override Task CollectionFieldAddedAsync<TTemplate, TCollection>(string id, string entityName, int entityVersion,
        string fieldName, CollectionFieldAccess access, CollectionFieldDefinition definition)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            current!.AggregateAuthorization[(fieldName, HttpMethods.Get)] = EntityFieldRoutes.AggregateAuthorization(null, definition, HttpMethods.Get);
            current!.NestedFields[fieldName] = () => RegisterNestedFields(entityName,
                new EntityFieldRoutes(typeof(TTemplate), fieldName, null, definition, FieldAccess.None, access));
        }
        return Task.CompletedTask;
    }

    private static IAuthorizeData[] GetAccessorAuthorization(IEnumerable<MethodInfo?> accessors)
        => accessors.OfType<MethodInfo>()
            .SelectMany(accessor => accessor.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>())
            .ToArray();

    private bool IsCurrent(string entityName, int entityVersion)
        => current != null && current.Name == entityName && current.Version == entityVersion;

    public void RegisterEndpoints()
    {
        foreach (var definition in definitions.Values)
        {
            RegisterStandardEndpoints(definition.Name);

            if (definition.Initializers.Count == 0)
            {
                RegisterEventEndpoint<Initialize>(definition.Name, [BehaviorStatus.NotInitialized]);
            }

            foreach (var register in definition.Initializers.Values
                         .Concat(definition.Mutations.Values)
                         .Concat(definition.Projections.Values)
                         .Concat(definition.Queries.Values)
                         .Concat(definition.Fields.Values)
                         .Concat(definition.NestedFields.Values))
            {
                register();
            }
        }
    }

    private static string GetRoute(string entityName, string suffix = "")
        => $"/{BehaviorType.Entity.ToResource()}/{entityName}/{{instance}}{suffix}";

    private static Dictionary<string, EventHeader> GetHeaders(bool implicitInitialization, HttpContext httpContext)
        => implicitInitialization
            ? new Dictionary<string, EventHeader>
            {
                { nameof(HttpContextHeader), new HttpContextHeader() { Context = httpContext } }
            }
            : new Dictionary<string, EventHeader>
            {
                { nameof(NoImplicitInitialization), new NoImplicitInitialization() },
                { nameof(HttpContextHeader), new HttpContextHeader() { Context = httpContext } }
            };

    private static Dictionary<string, EventHeader> NoImplicitInitializationHeaders
        => new() { { nameof(NoImplicitInitialization), new NoImplicitInitialization() } };

    private static bool IsMappable(Type eventType)
        => !(
            eventType.GetCustomAttributes<NoApiMappingAttribute>().Any() ||
            eventType.IsAssignableTo(typeof(SystemEvent)) ||
            eventType.IsAssignableTo(typeof(Exception))
        );

    private IEnumerable<(string EventName, System.Action Register)> GetMappedEndpoints<TEvent>(string entityName,
        BehaviorStatus[] supportedStatuses, IAuthorizeData[]? authorization)
        => typeMapper.GetMappedTypes(typeof(TEvent))
            .Distinct()
            .Select(eventType => (
                Event.GetName(eventType),
                (System.Action)(() => RegisterEventEndpointMethod
                    .MakeGenericMethod(eventType)
                    .Invoke(this, [entityName, supportedStatuses, authorization]))
            ))
            .ToArray();

    private static readonly MethodInfo RegisterEventEndpointMethod = typeof(EntityVisitor)
        .GetMethod(nameof(RegisterEventEndpoint), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private void RegisterPayloadEndpoint(string entityName, string eventName, BehaviorStatus[] supportedStatuses,
        IAuthorizeData[]? authorization = null)
        => routeBuilder.RegisterPayloadEndpoint(entityInterceptor, BehaviorType.Entity, entityName,
            payloadsRegister.GetPayload(eventName), HateoasLinks, hasDefaultInstance: false, supportedStatuses, authorization);

    private void RegisterEventEndpoint<TEvent>(string entityName, BehaviorStatus[] supportedStatuses,
        IAuthorizeData[]? authorization = null)
    {
        if (!IsMappable(typeof(TEvent)))
        {
            return;
        }

        routeBuilder.RegisterEventEndpoint<TEvent>(entityInterceptor, BehaviorType.Entity, entityName, HateoasLinks,
            hasDefaultInstance: false, supportedStatuses, authorization);
    }

    private void RegisterStandardEndpoints(string entityName)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var tags = $"{BehaviorType.Entity} {entityName}";

        var method = HttpMethods.Get;
        var route = $"/{BehaviorType.Entity.ToResource()}/{entityName}";
        if (entityInterceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapMethods(route, [method], async (IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
                {
                    tenantAccessor.CurrentTenantId ??= "host";
                    var contextIds = await storage.GetAllContextIdsAsync([behaviorClass]);
                    return Results.Ok(contextIds.Select(id => new { Id = id }));
                })
                .WithTags(tags);

            entityInterceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }

        var statusMethod = HttpMethods.Get;
        var statusRoute = GetRoute(entityName, "/status");
        if (entityInterceptor.BeforeEventEndpointDefinition<EntityInfoRequest>(behaviorClass, isDefaultInstance: false, ref statusMethod, ref statusRoute))
        {
            var routeHandlerBuilder = routeBuilder.MapMethods(
                    statusRoute,
                    [statusMethod],
                    async (
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        [FromQuery] bool implicitInitialization = false,
                        [FromQuery] bool stream = false
                    ) =>
                    {
                        if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<EntityInfo>.Name],
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder)
                            );

                            await WaitForAbortAsync(httpContext);

                            return Results.Empty;
                        }

                        var requestResult = await behavior.RequestAsync(
                            new EntityInfoRequest(),
                            implicitInitialization ? new Dictionary<string, EventHeader>() : NoImplicitInitializationHeaders
                        );
                        // status endpoint returns 200 regardless of entity status
                        requestResult.Status = EventStatus.Consumed;
                        return requestResult.ToResult(statusMethod, statusRoute, [], requestResult.Response, HateoasLinks);
                    }
                )
                .WithTags(tags);

            entityInterceptor.AfterEventEndpointDefinition<EntityInfoRequest>(behaviorClass, isDefaultInstance: false, statusMethod, statusRoute, routeHandlerBuilder);

            HateoasLinks.AddLink(
                entityName,
                new HateoasLink() { Rel = "status", Href = statusRoute, Method = statusMethod },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized]
            );
        }

        var notificationsMethod = HttpMethods.Get;
        var notificationsRoute = GetRoute(entityName, "/notifications");
        if (entityInterceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, ref notificationsMethod, ref notificationsRoute))
        {
            var routeHandlerBuilder = routeBuilder.MapMethods(
                    notificationsRoute,
                    [notificationsMethod],
                    async (
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        [FromQuery] string[] names,
                        [FromQuery] TimeSpan? period,
                        [FromQuery] bool stream = false
                    ) =>
                    {
                        if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (stream)
                        {
                            period ??= TimeSpan.FromSeconds(0);

                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                names,
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder),
                                DateTime.Now - period.Value
                            );

                            await WaitForAbortAsync(httpContext);

                            return Results.Empty;
                        }

                        period ??= TimeSpan.FromSeconds(60);
                        var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period)).ToArray();
                        var behaviorInfo = await behavior.GetBehaviorInfo();
                        var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                        return sendResult.ToResult(notificationsMethod, notificationsRoute, notifications, behaviorInfo, HateoasLinks);
                    })
                .WithTags(tags);

            entityInterceptor.AfterEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, notificationsMethod, notificationsRoute, routeHandlerBuilder);

            HateoasLinks.AddLink(
                entityName,
                new HateoasLink() { Rel = "notifications", Href = notificationsRoute, Method = notificationsMethod },
                [BehaviorStatus.Initialized]
            );
        }

        var resetMethod = HttpMethods.Delete;
        var resetRoute = GetRoute(entityName);
        if (entityInterceptor.BeforeEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, ref resetMethod, ref resetRoute))
        {
            var routeHandlerBuilder = routeBuilder.MapMethods(
                    resetRoute,
                    [resetMethod],
                    async (
                        string instance,
                        IBehaviorLocator locator
                    ) =>
                    {
                        if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                        {
                            return Results.NotFound();
                        }

                        var sendResult = await behavior.ResetAsync();
                        var behaviorInfo = await behavior.GetBehaviorInfo();
                        return sendResult.ToResult(resetMethod, resetRoute, [], behaviorInfo, HateoasLinks);
                    }
                )
                .WithTags(tags);

            entityInterceptor.AfterEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, resetMethod, resetRoute, routeHandlerBuilder);

            HateoasLinks.AddLink(
                entityName,
                new HateoasLink() { Rel = "reset", Href = resetRoute, Method = resetMethod },
                [BehaviorStatus.Initialized]
            );
        }
    }

    private void RegisterQueryEndpoint<TQuery, TResult>(string entityName, IAuthorizeData[] authorization)
        where TQuery : IQuery<TResult>
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Post;
        var route = GetRoute(entityName, $"/queries/{Utils.GetEventName<TQuery>()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<TQuery>(behaviorClass, false, ref method, ref route))
            return;

        var handler = routeBuilder.MapMethods(route, [method], async (
            HttpContext httpContext, string instance, IBehaviorLocator locator, RequestBody<TQuery> payload,
            [FromQuery] bool implicitInitialization = false) =>
        {
            var (success, authorizationResult) = await Utils.AuthorizeEventAsync(typeof(TQuery), httpContext.RequestServices, httpContext);
            if (!success)
                return authorizationResult!;
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();
            return await payload.RequestEndpointAsync<TQuery, TResult>(method, route, payload.Event, behavior,
                implicitInitialization, HateoasLinks, httpContext, includeDefaultResponse: true, allowDefaultRequest: true);
        }).WithTags($"{BehaviorType.Entity} {entityName}");
        if (authorization.Length > 0)
            handler.RequireAuthorization(authorization);
        entityInterceptor.AfterEventEndpointDefinition<TQuery>(behaviorClass, false, method, route, handler);
        HateoasLinks.AddLink(entityName,
            new HateoasLink { Rel = $"queries/{Utils.GetEventName<TQuery>()}", Href = route, Method = method },
            [BehaviorStatus.Initialized]);
    }

    private void RegisterProjectionEndpoint<TProjection>(string entityName, bool streamable, IAuthorizeData[] authorization)
    {
        var projectionType = typeof(TProjection);
        if (!IsMappable(projectionType))
        {
            return;
        }

        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Get;
        var route = GetRoute(entityName, $"/{Utils.GetEventName<TProjection>()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<ProjectionRequest<TProjection>>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            return;
        }

        async Task<IResult> HandleAsync(HttpContext httpContext, IServiceProvider serviceProvider, string instance,
            IBehaviorLocator locator, bool implicitInitialization, bool stream)
        {
            var (success, authorizationResult) = await Utils.AuthorizeEventAsync(projectionType, serviceProvider, httpContext);
            if (!success)
            {
                return authorizationResult!;
            }

            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
            {
                return Results.NotFound();
            }

            return stream
                ? await StreamProjectionAsync<TProjection>(httpContext, behavior, implicitInitialization, method, route, HateoasLinks)
                : await new RequestBody().RequestEndpointAsync<ProjectionRequest<TProjection>, TProjection>(method, route,
                    new ProjectionRequest<TProjection>(), behavior, implicitInitialization, HateoasLinks, httpContext);
        }

        // Only projections published to the entity itself can be watched, so only they accept the "stream" parameter.
        var routeHandlerBuilder = streamable
            ? routeBuilder.MapMethods(
                route,
                [method],
                (
                    HttpContext httpContext,
                    IServiceProvider serviceProvider,
                    string instance,
                    IBehaviorLocator locator,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool stream = false
                ) => HandleAsync(httpContext, serviceProvider, instance, locator, implicitInitialization, stream)
            )
            : routeBuilder.MapMethods(
                route,
                [method],
                (
                    HttpContext httpContext,
                    IServiceProvider serviceProvider,
                    string instance,
                    IBehaviorLocator locator,
                    [FromQuery] bool implicitInitialization = false
                ) => HandleAsync(httpContext, serviceProvider, instance, locator, implicitInitialization, false)
            );

        routeHandlerBuilder.WithTags($"{BehaviorType.Entity} {entityName}");
        if (authorization.Length > 0)
            routeHandlerBuilder.RequireAuthorization(authorization);

        entityInterceptor.AfterEventEndpointDefinition<ProjectionRequest<TProjection>>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

        HateoasLinks.AddLink(
            entityName,
            new HateoasLink() { Rel = Utils.GetEventName<TProjection>(), Href = route, Method = method },
            [BehaviorStatus.Initialized]
        );
    }

    private static async Task<IResult> StreamProjectionAsync<TProjection>(HttpContext httpContext, IBehavior behavior,
        bool implicitInitialization, string method, string route, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> hateoasLinks)
    {
        // Recalculations are held back until the current value is written, so the stream always starts with it.
        // A recalculation published just before the request is processed may therefore repeat the current value.
        var gate = new SemaphoreSlim(0, 1);
        await using var watcher = await behavior.WatchAsync(
            [Event<TProjection>.Name],
            async eventHolder =>
            {
                try
                {
                    await gate.WaitAsync(httpContext.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    await httpContext.WriteEventAsync(eventHolder);
                }
                finally
                {
                    gate.Release();
                }
            }
        );

        var requestResult = await behavior.RequestAsync(new ProjectionRequest<TProjection>(), GetHeaders(implicitInitialization, httpContext));
        if (requestResult.Status != EventStatus.Consumed)
        {
            var behaviorInfo = await behavior.GetBehaviorInfo();
            return requestResult.ToResult(method, route, [], behaviorInfo, hateoasLinks);
        }

        httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");
        await httpContext.WriteEventAsync(requestResult.Response.ToEventHolder(behavior.Id));
        gate.Release();

        await WaitForAbortAsync(httpContext);

        return Results.Empty;
    }

    private void RegisterFieldDeleteEndpoint(string entityName, string fieldName, IAuthorizeData[] authorization)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Delete;
        var route = GetRoute(entityName, $"/{fieldName.ToCamelCase()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<DeleteField>(behaviorClass, false, ref method, ref route))
            return;

        var handler = routeBuilder.MapMethods(route, [method], async (
            HttpContext httpContext, string instance, IBehaviorLocator locator,
            [FromQuery] bool implicitInitialization = true) =>
        {
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();
            return await new RequestBody().SendEndpointAsync(method, route, new DeleteField { Name = fieldName },
                behavior, implicitInitialization, HateoasLinks, httpContext);
        }).WithTags($"{BehaviorType.Entity} {entityName}");
        if (authorization.Length > 0)
            handler.RequireAuthorization(authorization);
        entityInterceptor.AfterEventEndpointDefinition<DeleteField>(behaviorClass, false, method, route, handler);
        HateoasLinks.AddLink(entityName, new HateoasLink { Rel = fieldName.ToCamelCase(), Href = route, Method = method },
            [BehaviorStatus.Initialized]);
    }

    private static readonly MethodInfo RegisterNestedEndpointMethod = typeof(EntityVisitor)
        .GetMethod(nameof(RegisterNestedEndpoint), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private void RegisterNestedFields(string entityName, EntityFieldRoutes routes)
    {
        foreach (var endpoint in routes.Operations())
        {
            try
            {
                RegisterNestedEndpointMethod.MakeGenericMethod(endpoint.Type).Invoke(this, [entityName, endpoint]);
            }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }
    }

    private void RegisterNestedEndpoint<TField>(string entityName, EntityFieldRoutes.Endpoint endpoint)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var operation = endpoint.Method;
        var method = endpoint.Method;
        var route = GetRoute(entityName, endpoint.Route);
        var enabled = operation switch
        {
            "GET" => entityInterceptor.BeforeEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, false, ref method, ref route),
            "PUT" => entityInterceptor.BeforeEventEndpointDefinition<FieldState<TField>>(behaviorClass, false, ref method, ref route),
            "DELETE" => entityInterceptor.BeforeEventEndpointDefinition<DeleteField>(behaviorClass, false, ref method, ref route),
            "POST" => entityInterceptor.BeforeEventEndpointDefinition<AppendField<TField>>(behaviorClass, false, ref method, ref route),
            _ => false
        };
        if (!enabled) return;
        var pattern = RoutePatternFactory.Parse(route);
        foreach (var part in endpoint.Parts.Where(part => part.IsKey))
            if (!pattern.PathSegments.Any(segment => segment.Parts is [RoutePatternParameterPart parameter] &&
                parameter.Name == part.Name && !parameter.IsCatchAll && !parameter.IsOptional))
                throw new InvalidOperationException($"Nested entity field endpoint route must retain the {{{part.Name}}} parameter as a path segment.");
        if (pattern.Parameters.Any(parameter => parameter.IsCatchAll))
            throw new InvalidOperationException("Nested entity field endpoint routes cannot use catch-all parameters.");

        async Task<IResult> HandleAsync(HttpContext context, string instance, IBehaviorLocator locator,
            bool implicitInitialization)
        {
            var fieldPath = endpoint.GetFieldPath(context, pattern);
            if (fieldPath == null)
                return Results.NotFound();
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();

            if (operation == HttpMethods.Get)
                return await new RequestBody().RequestEndpointAsync<FieldStateRequest<TField>, FieldState<TField>>(method, route,
                    new FieldStateRequest<TField> { Name = fieldPath }, behavior, implicitInitialization, HateoasLinks, context);
            if (operation == HttpMethods.Delete)
                return (await new RequestBody().SendEndpointAsync(method, route, new DeleteField { Name = fieldPath },
                    behavior, implicitInitialization, HateoasLinks, context))!;
            if (!context.Request.HasJsonContentType())
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            RequestBody<TField>? payload;
            try
            {
                payload = EntityValue.ContainsFieldInterface(typeof(TField))
                    ? await StructuredFieldRequestBody<TField>.ReadAsync(context)
                    : await context.Request.ReadFromJsonAsync<RequestBody<TField>>(cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
            if (payload == null) return Results.BadRequest();
            if (operation == HttpMethods.Post)
                return (await payload.SendEndpointAsync(method, route,
                    new AppendField<TField> { Name = fieldPath, Value = payload.Event }, behavior,
                    implicitInitialization, HateoasLinks, context))!;
            return (await payload.SendEndpointAsync(method, route,
                new FieldState<TField> { Name = fieldPath, Value = payload.Event }, behavior,
                implicitInitialization, HateoasLinks, context))!;
        }

        var handler = routeBuilder.MapMethods(route, [method], (HttpContext context, string instance,
            IBehaviorLocator locator, [FromQuery] bool? implicitInitialization = null) =>
            HandleAsync(context, instance, locator, implicitInitialization ?? operation != HttpMethods.Get));
        if (operation == HttpMethods.Put || operation == HttpMethods.Post)
            handler.Accepts<RequestBody<TField>>("application/json");

        handler.WithTags($"{BehaviorType.Entity} {entityName}");
        if (endpoint.Parts.Any(part => part.IsKey))
            handler.AddOpenApiOperationTransformer(async (operationDescription, context, cancellationToken) =>
            {
                operationDescription.Parameters ??= [];
                foreach (var part in endpoint.Parts.Where(part => part.IsKey))
                    operationDescription.Parameters.Add(new OpenApiParameter
                    {
                        Name = part.Name,
                        In = ParameterLocation.Path,
                        Required = true,
                        Schema = await context.GetOrCreateSchemaAsync(part.KeyType ?? typeof(int), null, cancellationToken)
                    });
            });
        if (endpoint.Authorization.Count > 0)
            handler.RequireAuthorization(endpoint.Authorization.ToArray());
        switch (operation)
        {
            case "GET":
                entityInterceptor.AfterEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, false, method, route, handler);
                break;
            case "PUT":
                entityInterceptor.AfterEventEndpointDefinition<FieldState<TField>>(behaviorClass, false, method, route, handler);
                break;
            case "DELETE":
                entityInterceptor.AfterEventEndpointDefinition<DeleteField>(behaviorClass, false, method, route, handler);
                break;
            case "POST":
                entityInterceptor.AfterEventEndpointDefinition<AppendField<TField>>(behaviorClass, false, method, route, handler);
                break;
        }
    }

    private void RegisterFieldGetEndpoint<TField>(string entityName, string fieldName, IAuthorizeData[] authorization)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Get;
        var route = GetRoute(entityName, $"/{fieldName.ToCamelCase()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            return;
        }

        var routeHandlerBuilder = routeBuilder.MapMethods(
                route,
                [method],
                async (
                    HttpContext httpContext,
                    string instance,
                    IBehaviorLocator locator,
                    [FromQuery] bool implicitInitialization = false
                ) =>
                {
                    if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                    {
                        return Results.NotFound();
                    }

                    return await new RequestBody().RequestEndpointAsync<FieldStateRequest<TField>, FieldState<TField>>(method, route,
                        new FieldStateRequest<TField>() { Name = fieldName }, behavior, implicitInitialization, HateoasLinks, httpContext);
                }
            )
            .WithTags($"{BehaviorType.Entity} {entityName}");

        if (authorization.Length > 0)
        {
            routeHandlerBuilder.RequireAuthorization(authorization);
        }

        entityInterceptor.AfterEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

        HateoasLinks.AddLink(
            entityName,
            new HateoasLink() { Rel = fieldName.ToCamelCase(), Href = route, Method = method },
            [BehaviorStatus.Initialized]
        );
    }

    private void RegisterFieldSetEndpoint<TField>(string entityName, string fieldName, IAuthorizeData[] authorization)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Put;
        var route = GetRoute(entityName, $"/{fieldName.ToCamelCase()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<FieldState<TField>>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            return;
        }

        async Task<IResult> HandleAsync(HttpContext httpContext, string instance, IBehaviorLocator locator,
            RequestBody<TField> payload, bool implicitInitialization)
        {
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();

            return await payload.SendEndpointAsync(method, route,
                new FieldState<TField>() { Name = fieldName, Value = payload.Event }, behavior, implicitInitialization, HateoasLinks, httpContext);
        }

        var structured = EntityValue.ContainsFieldInterface(typeof(TField));
        var routeHandlerBuilder = structured
            ? routeBuilder.MapMethods(route, [method], async (
                HttpContext httpContext, string instance, IBehaviorLocator locator, StructuredFieldRequestBody<TField> payload,
                [FromQuery] bool implicitInitialization = true) =>
                    await HandleAsync(httpContext, instance, locator, payload, implicitInitialization))
            : routeBuilder.MapMethods(
                route,
                [method],
                async (
                    HttpContext httpContext,
                    string instance,
                    IBehaviorLocator locator,
                    RequestBody<TField> payload,
                    [FromQuery] bool implicitInitialization = true
                ) => await HandleAsync(httpContext, instance, locator, payload, implicitInitialization));
        if (structured)
            routeHandlerBuilder.Accepts<RequestBody<TField>>("application/json");
        routeHandlerBuilder.WithTags($"{BehaviorType.Entity} {entityName}");

        if (authorization.Length > 0)
        {
            routeHandlerBuilder.RequireAuthorization(authorization);
        }

        entityInterceptor.AfterEventEndpointDefinition<FieldState<TField>>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

        HateoasLinks.AddLink(
            entityName,
            new HateoasLink() { Rel = fieldName.ToCamelCase(), Href = route, Method = method },
            [BehaviorStatus.Initialized]
        );
    }

    private static async Task WaitForAbortAsync(HttpContext httpContext)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, httpContext.RequestAborted);
        }
        catch (OperationCanceledException)
        { }
    }

    /// <summary>
    /// Fails endpoint mapping when two entity endpoints resolve to the same HTTP method and route
    /// (f.e. a field named "Status" and the standard status endpoint).
    /// </summary>
    private sealed class RouteConflictDetector : EndpointDefinitionInterceptor
    {
        private readonly Dictionary<string, string> routes = new(StringComparer.OrdinalIgnoreCase);
        private void Register(string method, string route, string description)
        {
            var normalizedRoute = Regex.Replace(route, @"(?<!\{)\{(\*{0,2})[^{}: ?=]+(?=[:?=}])", "{$1_");
            var key = $"{method} {normalizedRoute}";
            if (routes.TryGetValue(key, out var existing))
            {
                throw new InvalidOperationException(
                    $"Stateflows Minimal APIs: endpoint {method} {route} for {description} conflicts with endpoint for {existing}. Change the route of one of them using endpoint configuration or an interceptor.");
            }

            routes.Add(key, description);
        }

        public override bool BeforeEventEndpointDefinition<TEvent>(BehaviorClass behaviorClass, bool isDefaultInstance, ref string method, ref string route)
        {
            Register(method, route, $"{behaviorClass.Type} '{behaviorClass.Name}' event '{Event<TEvent>.Name}'");
            return true;
        }

        public override bool BeforeGetInstancesEndpointDefinition(BehaviorClass behaviorClass, ref string method, ref string route)
        {
            Register(method, route, $"{behaviorClass.Type} '{behaviorClass.Name}' instances");
            return true;
        }
    }
}
