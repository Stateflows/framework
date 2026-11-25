using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;

namespace Stateflows.Extensions.MinimalAPIs;

internal class ActionVisitor(
    IEndpointRouteBuilder routeBuilder,
    Interceptor interceptor,
    ITypeMapper typeMapper,
    IPayloadsRegister eventsRegister
)
    : BehaviorVisitor(routeBuilder, typeMapper), IActionVisitor, IBehaviorClassVisitor, ITypeVisitor
{
    public IEndpointRouteBuilder RouteBuilder => routeBuilder;
    public Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> HateoasLinks { get; set; } = new();
    private BehaviorClass? OwnerClass = null;
    public bool HasDefaultInstance { get; private set; } = false;
    private string CurrentActionName = string.Empty;
    private BehaviorStatus[] CurrentSupportedStatuses = [BehaviorStatus.Initialized];
    public string BehaviorClassType { get; private set; }
    protected override string CurrentBehaviorType => BehaviorClassType;
    private readonly VersionedEndpointGroups<(string Type, string Name)> standardEndpoints = new();
    private readonly VersionedEndpointGroups<(BehaviorClass Class, Type Definition)> customEndpoints = new();
    
    public Task ActionAddingAsync(string actionId, string actionName, int actionVersion, string? behaviorClassType = null,
        BehaviorClass? ownerClass = null, BehaviorClass? parentClass = null, bool hasDefaultInstance = false)
    {
        OwnerClass = ownerClass;
        CurrentVersion = actionVersion;
        HasDefaultInstance = hasDefaultInstance;
        BehaviorClassType = behaviorClassType ?? BehaviorType.Action;
        return Task.CompletedTask;
    }

    public Task ActionAddedAsync(string actionId, string actionName, int actionVersion)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        standardEndpoints.Register((BehaviorClassType, actionName), actionVersion, routeBuilder,
            new BehaviorClass(BehaviorClassType, actionName), HateoasLinks, group =>
        {
            RegisterStandardEndpoints(actionName, BehaviorClassType, group);
            if (HasDefaultInstance)
            {
                RegisterDefaultInstanceEndpoints(actionName, BehaviorClassType, group);
            }
        }, standardEndpoints: true);
        return Task.CompletedTask;
    }

    Task IActionVisitor.ActionTypeAddedAsync<TAction>(string actionId, string actionName, int actionVersion)
    {
        return ActionTypeAddedAsync<TAction>(actionId, actionName, actionVersion);
    }

    private static string GetEventName<TEvent>()
        => JsonNamingPolicy.CamelCase.ConvertName(Event<TEvent>.Name.ToShortName());

    private void RegisterStandardEndpoints(string actionName, string behaviorClassType, IEndpointRouteBuilder action)
    {
        var behaviorClass = new ActionClass(actionName);

        var method = HttpMethods.Get;
        var route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}";
        if (interceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(route, [method], async (IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
            {
                BehaviorClass[] actionClasses = [new ActionClass(actionName)];
                tenantAccessor.CurrentTenantId ??= "host";
                var contextIds = await storage.GetAllContextIdsAsync(actionClasses);
                return Results.Ok(contextIds.Select(id => new { Id = id }));
            })
            .WithTags($"{behaviorClassType} {actionName}");

            interceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }

        route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}/{{instance}}/status";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<BehaviorInfoRequest>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IBehaviorLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool stream = false,
                    [FromQuery] bool dispatchOnly = false
                ) =>
                {
                    if (locator.TryLocateBehavior(new BehaviorId(behaviorClassType, actionName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new BehaviorInfoRequest(), httpContext, stream, implicitInitialization);
                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<BehaviorInfo>.Name],
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder)
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            var requestResult = await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: !implicitInitialization));
                            // workaround for return code 200 regardless behavior actual status
                            if (requestResult.Status != EventStatus.Rejected)
                                requestResult.Status = EventStatus.Consumed;
                            return requestResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], requestResult.Response, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{behaviorClassType} {actionName}");

            interceptor.AfterEventEndpointDefinition<BehaviorInfoRequest>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "status",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }

        route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}/{{instance}}/notifications";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IBehaviorLocator locator,
                    HttpContext httpContext,
                    [FromQuery] string[] names,
                    [FromQuery] TimeSpan? period,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateBehavior(new BehaviorId(behaviorClassType, actionName, instance), out var behavior))
                    {
                        if (stream)
                        {
                            period ??= TimeSpan.FromSeconds(0);

                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                names,
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder),
                                DateTime.Now - period.Value
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            period ??= TimeSpan.FromSeconds(60);
                            var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period))
                                .ToArray();
                            var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true)))
                                .Response;
                            var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                            return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", notifications, behaviorInfo, HateoasLinks);
                        }
                    }
                    return Results.NotFound();
                })
                .WithTags($"{behaviorClassType} {actionName}");

            interceptor.AfterEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "notifications",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }

        route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}/{{instance}}/finalize";
        method = HttpMethods.Post;
        if (interceptor.BeforeEventEndpointDefinition<Finalize>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IBehaviorLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool dispatchOnly = false,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateBehavior(new BehaviorId(behaviorClassType, actionName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new Finalize(), httpContext, stream);
                        var sendResult = await behavior.FinalizeAsync(headers: HttpBehaviorVersion.Headers(httpContext));
                        var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{behaviorClassType} {actionName}");

            interceptor.AfterEventEndpointDefinition<Finalize>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "finalize",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized]
            );
        }

        route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}/{{instance}}";
        method = HttpMethods.Delete;
        if (interceptor.BeforeEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IBehaviorLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool dispatchOnly = false,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateBehavior(new BehaviorId(behaviorClassType, actionName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new Reset(), httpContext, stream);
                        var sendResult = await behavior.ResetAsync(headers: HttpBehaviorVersion.Headers(httpContext));
                        var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{behaviorClassType} {actionName}");

            interceptor.AfterEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "reset",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }

        route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}/{{instance}}/initialize";
        method = HttpMethods.Post;
        if (interceptor.BeforeEventEndpointDefinition<Initialize>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(
                    route,
                    [method],
                    async (
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        [FromQuery] bool dispatchOnly = false,
                        [FromQuery] bool stream = false
                    ) =>
                    {
                        if (locator.TryLocateBehavior(new BehaviorId(behaviorClassType, actionName, instance), out var behavior))
                        {
                            if (dispatchOnly)
                                return await behavior.DispatchEndpointAsync(new Initialize(), httpContext, stream);
                            var sendResult = await behavior.SendAsync(new Initialize(), HttpBehaviorVersion.Headers(httpContext));
                            var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                            return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);
                        }

                        return Results.NotFound();
                    }
                )
                .WithTags($"{BehaviorClassType} {actionName}");

            interceptor.AfterEventEndpointDefinition<Initialize>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "initialize",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Unknown]
            );
        }
    }

    private void RegisterDefaultInstanceEndpoints(string actionName, string behaviorClassType, IEndpointRouteBuilder action)
    {
        var behaviorClass = new ActionClass(actionName);
        const string instance = "";

        var method = HttpMethods.Get;
        var route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}";
        if (interceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(route, [method], async (IStateflowsStorage storage) =>
            {
                BehaviorClass[] actionClasses = [new ActionClass(actionName)];
                var contextIds = await storage.GetAllContextIdsAsync(actionClasses);
                return Results.Ok(contextIds.Select(id => new { Id = id }));
            })
            .WithTags($"{BehaviorClassType} {actionName}");

            interceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }

        route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}/status";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<BehaviorInfoRequest>(behaviorClass, isDefaultInstance: true, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(
                route,
                [method],
                async (
                    IBehaviorLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool stream = false,
                    [FromQuery] bool dispatchOnly = false
                ) =>
                {
                    if (locator.TryLocateBehavior(new BehaviorId(behaviorClassType, actionName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new BehaviorInfoRequest(), httpContext, stream, implicitInitialization);
                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<BehaviorInfo>.Name],
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder)
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            var requestResult = await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: !implicitInitialization));
                            // workaround for return code 200 regardless behavior actual status
                            if (requestResult.Status != EventStatus.Rejected)
                                requestResult.Status = EventStatus.Consumed;
                            return requestResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], requestResult.Response, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorClassType} {actionName}");

            interceptor.AfterEventEndpointDefinition<BehaviorInfoRequest>(behaviorClass, isDefaultInstance: true, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "status",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = true
                },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }

        route = $"/{behaviorClassType.ToCamelCase()}s/{actionName}/notifications";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: true, ref method, ref route))
        {
            var routeHandlerBuilder = action.MapBehaviorMethods(
                route,
                [method],
                async (
                    IBehaviorLocator locator,
                    HttpContext httpContext,
                    [FromQuery] string[] names,
                    [FromQuery] TimeSpan? period,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateBehavior(new BehaviorId(behaviorClassType, actionName, instance), out var behavior))
                    {
                        if (stream)
                        {
                            period ??= TimeSpan.FromSeconds(0);

                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                names,
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder),
                                DateTime.Now - period.Value
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            period ??= TimeSpan.FromSeconds(60);
                            var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period))
                                .ToArray();
                            var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true)))
                                .Response;
                            var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                            return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", notifications, behaviorInfo, HateoasLinks);
                        }
                    }
                    return Results.NotFound();
                })
                .WithTags($"{BehaviorClassType} {actionName}");

            interceptor.AfterEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: true, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "notifications",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = true
                },
                [BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }
    }

    public Task ActionTypeAddedAsync<TAction>(string actionId, string actionName, int actionVersion)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        var actionType = typeof(TAction);
        if (typeof(IActionEndpoints).IsAssignableFrom(actionType))
        {
            var behaviorClass = new BehaviorClass(BehaviorClassType, actionName);
            customEndpoints.Register((behaviorClass, actionType), actionVersion, routeBuilder, behaviorClass, HateoasLinks, group =>
            {
                var endpointsBuilder = new EndpointsBuilder(group, this, interceptor, behaviorClass, HasDefaultInstance);
                actionType.CallStaticMethod(nameof(IActionEndpoints.RegisterEndpoints), [typeof(IEndpointsBuilder)], [endpointsBuilder]);
            });
        }

        return Task.CompletedTask;
    }

    public Task CustomEventAddedAsync<TEvent>(string bindingId, string actionName, int actionVersion, IReadOnlyList<string> eventNames, BehaviorStatus[] supportedStatuses)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        if (typeof(TEvent) == typeof(Payload))
        {
            foreach (var eventName in eventNames)
            {
                PayloadTriggers.Register((BehaviorClassType, actionName, eventName), actionVersion,
                    routeBuilder, new BehaviorClass(BehaviorClassType, actionName), HateoasLinks, group =>
                        group.RegisterPayloadEndpoint(interceptor, BehaviorClassType, actionName, eventsRegister.GetPayload(eventName), HateoasLinks, HasDefaultInstance, supportedStatuses),
                    supportedStatuses);
            }
            return Task.CompletedTask;
        }

        CurrentActionName = actionName;
        CurrentSupportedStatuses = supportedStatuses;
        typeMapper.VisitMappedTypes<TEvent>(this);
        CurrentActionName = string.Empty;
        CurrentSupportedStatuses = [BehaviorStatus.Initialized];

        return Task.CompletedTask;
    }

    public void Visit<T>()
    {
        RegisterEventEndpoint<T>(CurrentActionName, CurrentSupportedStatuses);
    }
    
    protected override void RegisterEventEndpoint<TEvent>(string activityName, IEndpointRouteBuilder activity, BehaviorStatus[]? supportedStatuses = null)
        => activity.RegisterEventEndpoint<TEvent>(interceptor, BehaviorClassType, activityName, HateoasLinks, HasDefaultInstance, supportedStatuses);

    protected override void RegisterRequestEndpoint<TRequest, TResponse>(string activityName, IEndpointRouteBuilder activity, BehaviorStatus[]? supportedStatuses = null)
        => activity.RegisterRequestEndpoint<TRequest, TResponse>(interceptor, BehaviorClassType, activityName, HateoasLinks, HasDefaultInstance, supportedStatuses);
}