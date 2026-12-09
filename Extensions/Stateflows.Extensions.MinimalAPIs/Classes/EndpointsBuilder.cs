using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Extensions;
using Stateflows.Entities;
using Stateflows.Extensions.MinimalAPIs.Interfaces;

namespace Stateflows.Extensions.MinimalAPIs;

internal class EndpointsBuilder(
    IEndpointRouteBuilder routeBuilder,
    IBehaviorClassVisitor visitor,
    Interceptor interceptor,
    BehaviorClass behaviorClass,
    bool hasDefaultInstance,
    string? scopeName = null
) : IEndpointsBuilder
{
    public List<HateoasLink> Links { get; set; } = [];

    private RouteGroupBuilder AddEndpoint(string pattern, string[] methods, Delegate handler)
    {
        var instanceHandler = handler;
        var route = $"/{behaviorClass.Type.ToResource()}/{behaviorClass.Name}/{{instance}}{pattern}";
        var endpointEnabled = interceptor.BeforeCustomEndpointDefinition(behaviorClass, isDefaultInstance: false, ref methods, ref route);
        interceptor.TrackCustomRoute(methods, route);
        EndpointRouteRegistry.EnsureCustomUnique(routeBuilder, methods, route);

        var requireContext = instanceHandler.Method.GetParameters().Any(parameter =>
            parameter.ParameterType == typeof(IBehaviorEndpointContext) ||
            parameter.ParameterType == typeof(IStateEndpointContext) ||
            parameter.ParameterType == typeof(IStateMachineEndpointContext) ||
            parameter.ParameterType == typeof(IActivityNodeEndpointContext) ||
            parameter.ParameterType == typeof(IActivityEndpointContext) ||
                parameter.ParameterType == typeof(IActionEndpointContext)
        );

        if (!endpointEnabled)
        {
            instanceHandler = () => Results.NotFound();
        }
        else
        {
            visitor.HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "custom",
                    Href = route,
                    Method = string.Join(',', methods),
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized],
                scopeName ?? "",
                string.IsNullOrEmpty(scopeName) ? "standard" : "standard:node"
            );
        }
        var group = routeBuilder.MapGroup("");

        var endpoint = group
                .MapBehaviorMethods(
                    route,
                    methods,
                    instanceHandler,
                    customHandler: handler
                )
                .WithMetadata(new EndpointMetadata()
                {
                    BehaviorClass = behaviorClass,
                    Pattern = pattern,
                    RequireContext = requireContext,
                    ScopeName = scopeName,
                    ActivityNodeType = visitor is ActivityVisitor activityVisitor
                        ? (version, name) => activityVisitor.GetNodeType(behaviorClass.Name, version, name)
                        : null,
                    HateoasLinks = visitor.HateoasLinks
                })
                .WithTags($"{behaviorClass.Type} {behaviorClass.Name}")
            ;

        if (!endpointEnabled)
        {
            endpoint.ExcludeFromDescription();
        }
        else
        {
            endpoint = behaviorClass.Type switch
            {
                BehaviorType.Action => endpoint.AddEndpointFilter<ActionEndpointFilter>(),
                BehaviorType.Activity => endpoint.AddEndpointFilter<ActivityEndpointFilter>(),
                BehaviorType.StateMachine => endpoint.AddEndpointFilter<StateMachineEndpointFilter>(),
                _ => endpoint
            };

            interceptor.AfterCustomEndpointDefinition(behaviorClass, isDefaultInstance: false, methods, route, endpoint);
        }

        if (hasDefaultInstance)
        {
            var defaultHandler = handler;
            route = $"/{behaviorClass.Type.ToResource()}/{behaviorClass.Name}{pattern}";
            endpointEnabled = interceptor.BeforeCustomEndpointDefinition(behaviorClass, isDefaultInstance: true, ref methods, ref route);
            interceptor.TrackCustomRoute(methods, route);
            EndpointRouteRegistry.EnsureCustomUnique(routeBuilder, methods, route);

            requireContext = defaultHandler.Method.GetParameters().Any(parameter =>
                parameter.ParameterType == typeof(IBehaviorEndpointContext) ||
                parameter.ParameterType == typeof(IStateEndpointContext) ||
                parameter.ParameterType == typeof(IStateMachineEndpointContext) ||
                parameter.ParameterType == typeof(IActivityNodeEndpointContext) ||
                parameter.ParameterType == typeof(IActivityEndpointContext) ||
                parameter.ParameterType == typeof(IActionEndpointContext)
            );

            if (!endpointEnabled)
            {
                defaultHandler = () => Results.NotFound();
            }
            else
            {
                visitor.HateoasLinks.AddLink(
                    behaviorClass.Name,
                    new HateoasLink()
                    {
                        Rel = "custom",
                        Href = route,
                        Method = string.Join(',', methods),
                        IsDefaultInstance = true
                    },
                    [BehaviorStatus.Initialized],
                    scopeName ?? "",
                    string.IsNullOrEmpty(scopeName) ? "default" : "default:node"
                );
            }

            endpoint = group
                    .MapBehaviorMethods(
                        route,
                        methods,
                        defaultHandler,
                        customHandler: handler
                    )
                    .WithMetadata(new EndpointMetadata()
                    {
                        BehaviorClass = behaviorClass,
                        Pattern = pattern,
                        RequireContext = requireContext,
                        ScopeName = scopeName,
                        ActivityNodeType = visitor is ActivityVisitor defaultActivityVisitor
                            ? (version, name) => defaultActivityVisitor.GetNodeType(behaviorClass.Name, version, name)
                            : null,
                        HateoasLinks = visitor.HateoasLinks
                    })
                    .WithTags($"{behaviorClass.Type} {behaviorClass.Name}")
                ;

            if (!endpointEnabled)
            {
                endpoint.ExcludeFromDescription();
            }
            else
            {
                endpoint = behaviorClass.Type switch
                {
                    BehaviorType.Action => endpoint.AddEndpointFilter<ActionEndpointFilter>(),
                    BehaviorType.Activity => endpoint.AddEndpointFilter<ActivityEndpointFilter>(),
                    BehaviorType.StateMachine => endpoint.AddEndpointFilter<StateMachineEndpointFilter>(),
                    _ => endpoint
                };

                interceptor.AfterCustomEndpointDefinition(behaviorClass, isDefaultInstance: true, methods, route, endpoint);
            }
        }

        return group;
    }

    public RouteGroupBuilder AddGet(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Get.Method], handler);

    public RouteGroupBuilder AddPost(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Post.Method], handler);

    public RouteGroupBuilder AddPatch(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Patch.Method], handler);

    public RouteGroupBuilder AddPut(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Put.Method], handler);

    public RouteGroupBuilder AddDelete(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Delete.Method], handler);

    public RouteGroupBuilder AddMethods(string pattern, string[] methods, Delegate handler)
        => AddEndpoint(pattern, methods, handler);

    private EmbeddedEndpointRegistry Embedded
        => visitor.EmbeddedEndpoints
           ?? throw new InvalidOperationException("Embedded entity endpoints are supported only by state machines and activities.");

    private bool TryLocateEntity(HttpContext context, string entityName, out IBehavior owner, out IBehavior entity)
    {
        var instance = context.Request.RouteValues["instance"] as string ?? string.Empty;
        var locator = context.RequestServices.GetRequiredService<IBehaviorLocator>();
        var ownerId = new BehaviorId(behaviorClass.Type, behaviorClass.Name, instance);
        var entityId = new EntityId($"{behaviorClass.Name}.entity.{entityName}", instance);
        entity = null!;
        return locator.TryLocateBehavior(ownerId, out owner) && locator.TryLocateBehavior(entityId, out entity);
    }

    private RouteGroupBuilder Expose<TEvent>(string entityName, string suffix, string method, string operation,
        EntityVisitor.EntityEndpoint definition, Delegate handler, PayloadDefinition? payload = null)
        => Embedded.Register<TEvent>(routeBuilder, visitor, interceptor, behaviorClass, hasDefaultInstance,
            scopeName, entityName, suffix, method, operation, definition.Authorization, handler, payload);

    public RouteGroupBuilder ExposeFieldGet<TField>(string entityName, string fieldName)
    {
        var (definition, suffix, match) = Embedded.FindField(behaviorClass, entityName, fieldName, HttpMethods.Get, typeof(TField));
        return Expose<FieldStateRequest<TField>>(entityName, suffix, HttpMethods.Get,
            $"field-get:{fieldName}", definition,
            async (HttpContext context, [FromQuery] bool implicitInitialization = false,
                [FromQuery] bool dispatchOnly = false, [FromQuery] bool stream = false) =>
            {
                if (match != null && !match(context) || !TryLocateEntity(context, entityName, out var owner, out var entity))
                    return Results.NotFound();
                var request = new FieldStateRequest<TField> { Name = fieldName };
                if (dispatchOnly)
                    return await entity.DispatchEndpointAsync(request, context, stream, implicitInitialization, ownerId: owner.Id);
                return await new RequestBody().RequestEndpointAsync<FieldStateRequest<TField>, FieldState<TField>>(
                    context.Request.Method, context.Request.Path, request, entity, implicitInitialization,
                    visitor.HateoasLinks, context, owner: owner);
            });
    }

    public RouteGroupBuilder ExposeFieldSet<TField>(string entityName, string fieldName)
    {
        var (definition, suffix, match) = Embedded.FindField(behaviorClass, entityName, fieldName, HttpMethods.Put, typeof(TField));
        async Task<IResult> Handle(HttpContext context, RequestBody<TField> payload, bool implicitInitialization, bool dispatchOnly, bool stream)
        {
            if (match != null && !match(context) || !TryLocateEntity(context, entityName, out var owner, out var entity))
                return Results.NotFound();
            var request = new FieldState<TField> { Name = fieldName, Value = payload.Event };
            if (dispatchOnly)
                return await entity.DispatchEndpointAsync(request, context, stream, implicitInitialization, ownerId: owner.Id);
            return (await payload.SendEndpointAsync(context.Request.Method, context.Request.Path, request, entity,
                implicitInitialization, visitor.HateoasLinks, context, owner))!;
        }

        Delegate handler = EntityValue.ContainsFieldInterface(typeof(TField))
            ? async (HttpContext context, StructuredFieldRequestBody<TField> payload,
                [FromQuery] bool implicitInitialization = true, [FromQuery] bool dispatchOnly = false,
                [FromQuery] bool stream = false) => await Handle(context, payload, implicitInitialization, dispatchOnly, stream)
            : async (HttpContext context, RequestBody<TField> payload,
                [FromQuery] bool implicitInitialization = true, [FromQuery] bool dispatchOnly = false,
                [FromQuery] bool stream = false) => await Handle(context, payload, implicitInitialization, dispatchOnly, stream);
        return Expose<FieldState<TField>>(entityName, suffix, HttpMethods.Put,
            $"field-set:{fieldName}", definition, handler);
    }

    public RouteGroupBuilder ExposeFieldDelete(string entityName, string fieldName)
    {
        var (definition, suffix, match) = Embedded.FindField(behaviorClass, entityName, fieldName, HttpMethods.Delete, null);
        return Expose<DeleteField>(entityName, suffix, HttpMethods.Delete,
            $"field-delete:{fieldName}", definition,
            async (HttpContext context, [FromQuery] bool implicitInitialization = true) =>
            {
                if (match != null && !match(context) || !TryLocateEntity(context, entityName, out var owner, out var entity))
                    return Results.NotFound();
                return (await new RequestBody().SendEndpointAsync(context.Request.Method, context.Request.Path,
                    new DeleteField { Name = fieldName }, entity, implicitInitialization, visitor.HateoasLinks,
                    context, owner))!;
            });
    }

    public RouteGroupBuilder ExposeMutation<TMutation>(string entityName)
    {
        if (typeof(TMutation) == typeof(Payload))
            throw new InvalidOperationException("Use ExposePayloadMutation to expose a named payload mutation.");
        var name = Event<TMutation>.Name;
        var definition = Embedded.Find(behaviorClass, entityName, $"event:{name}", "mutation", typeof(TMutation));
        async Task<IResult> Handle(HttpContext context, RequestBody payload, TMutation mutation,
            bool implicitInitialization, bool stream, bool dispatchOnly)
        {
            var (authorized, result) = await Utils.AuthorizeEventAsync(typeof(TMutation), context.RequestServices, context);
            if (!authorized)
                return result!;
            if (!TryLocateEntity(context, entityName, out var owner, out var entity))
                return Results.NotFound();
            if (dispatchOnly)
                return await entity.DispatchEndpointAsync(mutation, context, stream, implicitInitialization, ownerId: owner.Id);
            RequestBodyExtensions.MergeNotificationNames(RequestBodyExtensions.GetWatchedNotificationTypes(typeof(TMutation)), payload);
            Func<Task<IResult>> process = async () => (await payload.SendEndpointAsync(context.Request.Method, context.Request.Path,
                mutation, entity, implicitInitialization, visitor.HateoasLinks, context, owner))!;
            if (stream)
            {
                await RequestBodyExtensions.SSENotificationsWatchAsync(context, entity, payload, process);
                return Results.Empty;
            }
            return await process();
        }

        Delegate handler = Utils.IsEventEmpty(typeof(TMutation))
            ? async (HttpContext context, RequestBody payload, [FromQuery] bool implicitInitialization = true,
                [FromQuery] bool stream = false, [FromQuery] bool dispatchOnly = false) =>
                    await Handle(context, payload, StateflowsActivator.CreateUninitializedInstance<TMutation>(),
                        implicitInitialization, stream, dispatchOnly)
            : async (HttpContext context, RequestBody<TMutation> payload, [FromQuery] bool implicitInitialization = true,
                [FromQuery] bool stream = false, [FromQuery] bool dispatchOnly = false) =>
                    await Handle(context, payload, payload.Event, implicitInitialization, stream, dispatchOnly);
        return Expose<TMutation>(entityName, $"/{Utils.GetEventName<TMutation>()}", HttpMethods.Post,
            $"event:{name}", definition, handler);
    }

    public RouteGroupBuilder ExposePayloadMutation(string entityName, string payloadName)
    {
        var definition = Embedded.Find(behaviorClass, entityName, $"event:{payloadName}", "mutation", typeof(Payload));
        var payload = routeBuilder.ServiceProvider.GetRequiredService<IPayloadsRegister>().GetPayload(payloadName);
        return Expose<Payload>(entityName, $"/{payloadName.ToShortName().ToCamelCase()}", HttpMethods.Post,
            $"event:{payloadName}", definition,
            async (HttpContext context, [FromQuery] bool implicitInitialization = true,
                [FromQuery] bool stream = false, [FromQuery] bool dispatchOnly = false) =>
            {
                if (!TryLocateEntity(context, entityName, out var owner, out var entity))
                    return Results.NotFound();
                return await PayloadEndpoints.HandleAsync(context, entity.Id, payload, context.Request.Method,
                    context.Request.Path, implicitInitialization, stream, dispatchOnly, visitor.HateoasLinks, owner.Id);
            }, payload);
    }

    public RouteGroupBuilder ExposeProjection<TProjection>(string entityName)
    {
        var name = Event<TProjection>.Name;
        var definition = Embedded.Find(behaviorClass, entityName, $"projection:{name}", "projection", typeof(TProjection));
        return Expose<ProjectionRequest<TProjection>>(entityName, $"/{Utils.GetEventName<TProjection>()}", HttpMethods.Get,
            $"projection:{name}", definition,
            async (HttpContext context, [FromQuery] bool implicitInitialization = false,
                [FromQuery] bool stream = false, [FromQuery] bool dispatchOnly = false) =>
            {
                var (authorized, result) = await Utils.AuthorizeEventAsync(typeof(TProjection), context.RequestServices, context);
                if (!authorized)
                    return result!;
                if (!TryLocateEntity(context, entityName, out var owner, out var entity))
                    return Results.NotFound();
                var request = new ProjectionRequest<TProjection>();
                if (dispatchOnly)
                    return await entity.DispatchEndpointAsync(request, context, stream, implicitInitialization, ownerId: owner.Id);
                if (definition.Streamable && stream)
                    return await EntityVisitor.StreamProjectionAsync<TProjection>(context, entity, implicitInitialization,
                        context.Request.Method, context.Request.Path, visitor.HateoasLinks, owner);
                return await new RequestBody().RequestEndpointAsync<ProjectionRequest<TProjection>, TProjection>(
                    context.Request.Method, context.Request.Path, request, entity, implicitInitialization,
                    visitor.HateoasLinks, context, owner: owner);
            });
    }

    public RouteGroupBuilder ExposeQuery<TQuery, TResult>(string entityName) where TQuery : IQuery<TResult>
    {
        var name = Event<TQuery>.Name;
        var definition = Embedded.Find(behaviorClass, entityName, $"query:{name}", "query", typeof(TQuery), typeof(TResult));
        return Expose<TQuery>(entityName, $"/queries/{Utils.GetEventName<TQuery>()}", HttpMethods.Post,
            $"query:{name}", definition,
            async (HttpContext context, RequestBody<TQuery> payload, [FromQuery] bool implicitInitialization = false) =>
            {
                var (authorized, result) = await Utils.AuthorizeEventAsync(typeof(TQuery), context.RequestServices, context);
                if (!authorized)
                    return result!;
                if (!TryLocateEntity(context, entityName, out var owner, out var entity))
                    return Results.NotFound();
                return await payload.RequestEndpointAsync<TQuery, TResult>(context.Request.Method, context.Request.Path,
                    payload.Event, entity, implicitInitialization, visitor.HateoasLinks, context,
                    includeDefaultResponse: true, allowDefaultRequest: true, owner: owner);
            });
    }
}