using System.ComponentModel.DataAnnotations;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Extensions;
using Stateflows.Entities;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Extensions.MinimalAPIs.Headers;
using Stateflows.StateMachines;

namespace Stateflows.Extensions.MinimalAPIs;

internal static class RequestBodyExtensions
{
    internal static async Task<IResult> DispatchEndpointAsync<TEvent>(this IBehavior behavior, TEvent @event,
        HttpContext context, bool stream, bool implicitInitialization = true, bool sendAsStream = false,
        BehaviorId? ownerId = null)
    {
        SendResult result;
        if (EqualityComparer<TEvent>.Default.Equals(@event, default))
            result = new SendResult(EventStatus.Invalid, new EventValidation(false, [new ValidationResult("Event not provided")]));
        else
        {
            var headers = HttpBehaviorVersion.Headers(context, noImplicitInitialization: !implicitInitialization);
            if (ownerId.HasValue)
            {
                headers.Remove(EventHeaderNames.BehaviorVersion);
                headers.Remove(EventHeaderNames.EndpointDefinitionVersions);
                headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding { OwnerId = ownerId.Value, ParentId = ownerId.Value };
            }
            headers[EventHeaderNames.HttpContext] = new HttpContextHeader { Context = context };
            if (sendAsStream)
                headers[EventHeaderNames.Stream] = true;
            result = await behavior.DispatchAsync(@event, headers);
        }

        return result.ToDispatchResult(ownerId ?? behavior.Id, stream);
    }

    internal static async Task<BehaviorInfo> GetBehaviorInfo(this IBehavior behavior, HttpContext context)
    {
        var headers = HttpBehaviorVersion.Headers(context, noImplicitInitialization: true);
        var behaviorInfo = behavior.Id.Type switch
        {
            BehaviorType.StateMachine => (await behavior.RequestAsync(new StateMachineInfoRequest(), headers)).Response,
            BehaviorType.Activity => (await behavior.RequestAsync(new ActivityInfoRequest(), headers)).Response,
            BehaviorType.Entity => (await behavior.RequestAsync(new EntityInfoRequest(), headers)).Response,
            _ => (await behavior.GetStatusAsync(headers)).Response
        };
        return behaviorInfo;
    }

    public static void RegisterEventEndpoint<TEvent>(
        this IEndpointRouteBuilder routeBuilder,
        Interceptor interceptor,
        string behaviorType,
        string behaviorName,
        HateoasLinksRegistry customHateoasLinks,
        bool hasDefaultInstance = false,
        BehaviorStatus[]? supportedStatuses = null,
        IAuthorizeData[]? authorization = null
    )
    {
        var eventType = typeof(TEvent);
        var eventName = Utils.GetEventName<TEvent>();
        var watchedNotificationTypes = GetWatchedNotificationTypes(eventType);
        supportedStatuses ??= [BehaviorStatus.Initialized];
        var route = $"/{behaviorType.ToResource()}/{behaviorName}/{{instance}}/{eventName}";
        var method = HttpMethods.Post;
        var behaviorClass = new BehaviorClass(behaviorType, behaviorName);
        if (interceptor.BeforeEventEndpointDefinition<TEvent>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            EndpointRouteRegistry.EnsureUnique(routeBuilder, method, route, Event<TEvent>.Name, isPayload: false);
            var routeHandlerBuilder = Utils.IsEventEmpty(eventType)
                ? routeBuilder.MapBehaviorMethods(
                    route,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody payload,
                        [FromQuery] bool implicitInitialization = true,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) =
                            await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, instance),
                                out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(StateflowsActivator.CreateUninitializedInstance<TEvent>(),
                                context, stream, implicitInitialization);
                        MergeNotificationNames(watchedNotificationTypes, payload);
                        
                        var processingAction = () => payload.SendEndpointAsync(method, route,
                            StateflowsActivator.CreateUninitializedInstance<TEvent>(), behavior, implicitInitialization,
                            customHateoasLinks, context);

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                )
                : routeBuilder.MapBehaviorMethods(
                    route,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody<TEvent> payload,
                        [FromQuery] bool implicitInitialization = true,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) =
                            await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, instance),
                                out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(payload.Event, context, stream, implicitInitialization);
                        MergeNotificationNames(watchedNotificationTypes, payload);
                        
                        var processingAction = () => payload.SendEndpointAsync(method, route, payload.Event, behavior, implicitInitialization,
                            customHateoasLinks, context);

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                );

            routeHandlerBuilder.WithTags($"{behaviorClass.Type} {behaviorClass.Name}");
            if (authorization is { Length: > 0 })
                routeHandlerBuilder.RequireAuthorization(authorization);

            interceptor.AfterEventEndpointDefinition<TEvent>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            customHateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = eventName.ToShortName().ToCamelCase(),
                    Href = route,
                    Method = method
                },
                supportedStatuses,
                eventName,
                "standard:event"
            );
        }

        if (!hasDefaultInstance)
        {
            return;
        }

        if (typeof(TEvent) == typeof(Initialize))
        {
            return;
        }

        var defaultInstanceRoute = $"/{behaviorType.ToResource()}/{behaviorName}/{eventName}";
        if (interceptor.BeforeEventEndpointDefinition<TEvent>(behaviorClass, isDefaultInstance: true, ref method, ref defaultInstanceRoute))
        {
            EndpointRouteRegistry.EnsureUnique(routeBuilder, method, defaultInstanceRoute, Event<TEvent>.Name, isPayload: false);
            var routeHandlerBuilder = Utils.IsEventEmpty(eventType)
                ? routeBuilder.MapBehaviorMethods(
                    defaultInstanceRoute,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody payload,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) =
                            await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, string.Empty),
                                out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(StateflowsActivator.CreateUninitializedInstance<TEvent>(), context, stream);
                        MergeNotificationNames(watchedNotificationTypes, payload);

                        var processingAction = () => payload.SendEndpointAsync(method, route,
                            StateflowsActivator.CreateUninitializedInstance<TEvent>(), behavior, true,
                            customHateoasLinks, context);

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                )
                : routeBuilder.MapBehaviorMethods(
                    defaultInstanceRoute,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody<TEvent> payload,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) = await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, string.Empty),
                                out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(payload.Event, context, stream);
                        MergeNotificationNames(watchedNotificationTypes, payload);

                        var processingAction = () => payload.SendEndpointAsync(method, route, payload.Event, behavior, true,
                            customHateoasLinks, context);

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                );

            routeHandlerBuilder.WithTags($"{behaviorClass.Type} {behaviorClass.Name}");

            if (authorization is { Length: > 0 })
                routeHandlerBuilder.RequireAuthorization(authorization);
            interceptor.AfterEventEndpointDefinition<TEvent>(behaviorClass, isDefaultInstance: true, method, defaultInstanceRoute, routeHandlerBuilder);

            customHateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = eventName.ToShortName().ToCamelCase(),
                    Href = defaultInstanceRoute,
                    Method = method
                },
                [BehaviorStatus.Initialized],
                eventName,
                "default:event"
            );
        }
    }

    internal static void MergeNotificationNames(string[] watchedNotificationTypes, RequestBody payload)
    {
        if (watchedNotificationTypes.Any())
        {
            payload.RequestedNotifications = (payload.RequestedNotifications ?? [])
                .Concat(watchedNotificationTypes.Select(name => new RequestedNotification(name)))
                .Distinct()
                .ToArray();
        }
    }

    internal static NotificationWatch[] ToNotificationWatches(this IEnumerable<RequestedNotification>? notifications)
        => notifications?.Select(notification => new NotificationWatch(notification.Name, notification.Topic)).ToArray() ?? [];

    internal static string[] GetWatchedNotificationTypes(Type eventType)
    {
        var notificationWatchType = typeof(NotificationWatchAttribute<>);
        var watchedNotificationTypes = eventType
            .GetCustomAttributes(true)
            .Where(a =>
            {
                var t = a.GetType();
                return t.IsGenericType && t.IsSubclassOfRawGeneric(notificationWatchType);
            })
            .Select(a => a.GetType().GetGenericArguments().First().GetReadableName(TypedElements.Events))
            .Distinct()
            .ToArray();
        return watchedNotificationTypes;
    }

    public static void RegisterRequestEndpoint<TRequest, TResponse>(
        this IEndpointRouteBuilder routeBuilder,
        Interceptor interceptor,
        string behaviorType,
        string behaviorName,
        HateoasLinksRegistry customHateoasLinks,
        bool hasDefaultInstance = false,
        BehaviorStatus[]? supportedStatuses = null
    )
        where TRequest : IRequest<TResponse>
    {
        supportedStatuses ??= [BehaviorStatus.Initialized];
        var eventType = typeof(TRequest);
        var eventName = Utils.GetEventName<TRequest>();
        var watchedNotificationTypes = GetWatchedNotificationTypes(eventType);
        var route = $"/{behaviorType.ToResource()}/{behaviorName}/{{instance}}/" + Utils.GetEventName<TRequest>();
        var method = HttpMethods.Post;
        var behaviorClass = new BehaviorClass(behaviorType, behaviorName);
        if (interceptor.BeforeEventEndpointDefinition<TRequest>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            EndpointRouteRegistry.EnsureUnique(routeBuilder, method, route, Event<TRequest>.Name, isPayload: false);
            var routeHandlerBuilder = Utils.IsEventEmpty(eventType)
                ? routeBuilder.MapBehaviorMethods(
                    route,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody payload,
                        [FromQuery] bool implicitInitialization = true,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) =
                            await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, instance),
                                out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(StateflowsActivator.CreateUninitializedInstance<TRequest>(),
                                context, stream, implicitInitialization);
                        MergeNotificationNames(watchedNotificationTypes, payload);
                        
                        var processingAction = () => payload.RequestEndpointAsync<TRequest, TResponse>(
                            method, route, StateflowsActivator.CreateUninitializedInstance<TRequest>(), behavior,
                            implicitInitialization, customHateoasLinks, context
                        );

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                )
                : routeBuilder.MapBehaviorMethods(
                    route,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody<TRequest> payload,
                        [FromQuery] bool implicitInitialization = true,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) = await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, instance),
                                out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(payload.Event, context, stream, implicitInitialization);
                        MergeNotificationNames(watchedNotificationTypes, payload);

                        var processingAction = () => payload.RequestEndpointAsync<TRequest, TResponse>(method, route, payload.Event, behavior,
                            implicitInitialization, customHateoasLinks, context);

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                );

            routeHandlerBuilder.WithTags($"{behaviorClass.Type} {behaviorClass.Name}");

            interceptor.AfterEventEndpointDefinition<TRequest>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            customHateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = eventName.ToShortName().ToCamelCase(),
                    Href = route,
                    Method = method
                },
                supportedStatuses,
                eventName,
                "standard:event"
            );
        }

        if (!hasDefaultInstance)
        {
            return;
        }

        if (interceptor.BeforeEventEndpointDefinition<TRequest>(behaviorClass, isDefaultInstance: true, ref method, ref route))
        {
            var defaultInstanceRoute = $"/{behaviorType.ToResource()}/{behaviorName}/{Utils.GetEventName<TRequest>()}";

            EndpointRouteRegistry.EnsureUnique(routeBuilder, method, defaultInstanceRoute, Event<TRequest>.Name, isPayload: false);

            var routeHandlerBuilder = Utils.IsEventEmpty(eventType)
                ? routeBuilder.MapBehaviorMethods(
                    defaultInstanceRoute,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody payload,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) =
                            await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, string.Empty), out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(StateflowsActivator.CreateUninitializedInstance<TRequest>(), context, stream);
                        MergeNotificationNames(watchedNotificationTypes, payload);

                        var processingAction = () => payload.RequestEndpointAsync<TRequest, TResponse>(
                            method, route, StateflowsActivator.CreateUninitializedInstance<TRequest>(), behavior, true,
                            customHateoasLinks, context);

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                )
                : routeBuilder.MapBehaviorMethods(
                    defaultInstanceRoute,
                    [method],
                    async (
                        HttpContext context,
                        IServiceProvider serviceProvider,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        RequestBody<TRequest> payload,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        var (success, authorizationResult) = await Utils.AuthorizeEventAsync(eventType, serviceProvider, context);
                        if (!success)
                        {
                            return authorizationResult;
                        }

                        if (!locator.TryLocateBehavior(new BehaviorId(behaviorType, behaviorName, string.Empty),
                                out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(payload.Event, context, stream);
                        MergeNotificationNames(watchedNotificationTypes, payload);

                        var processingAction = () => payload.RequestEndpointAsync<TRequest, TResponse>(method, route, payload.Event, behavior, true, customHateoasLinks, context);

                        if (stream)
                        {
                            await SSENotificationsWatchAsync(httpContext, behavior, payload, processingAction);

                            return Results.Empty;
                        }

                        return await processingAction();
                    }
                );

            routeHandlerBuilder.WithTags($"{behaviorClass.Type} {behaviorClass.Name}");

            interceptor.AfterEventEndpointDefinition<TRequest>(behaviorClass, isDefaultInstance: true, method, route, routeHandlerBuilder);

            customHateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = eventName.ToShortName().ToCamelCase(),
                    Href = route,
                    Method = method
                },
                [BehaviorStatus.Initialized],
                eventName,
                "default:event"
            );
        }
    }

    internal static async Task SSENotificationsWatchAsync(HttpContext httpContext, IBehavior behavior, RequestBody payload, Func<Task> processingAction)
    {
        httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

        var notificationNames = payload.RequestedNotifications.ToNotificationWatches();
        
        await using var watcher = notificationNames.Length > 0
            ? await behavior.WatchAsync(notificationNames, eventHolder => httpContext.WriteEventAsync(eventHolder))
            : null;

        await httpContext.Response.StartAsync(httpContext.RequestAborted);
        await httpContext.Response.Body.FlushAsync(httpContext.RequestAborted);
        await processingAction();
        if (watcher != null)
            await watcher.WaitForDeliveryAsync().WaitAsync(httpContext.RequestAborted);
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, httpContext.RequestAborted);
        }
        catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
        { }
    }

    internal static async Task<IResult?> SendEndpointAsync<TEvent>(this RequestBody payload, string method, string path, TEvent @event, IBehavior behavior,
        bool implicitInitialization, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> customHateoasLinks, HttpContext context,
        IBehavior? owner = null)
    {
        var notifications = new ConcurrentQueue<EventHolder>();
        var notificationNames = payload.RequestedNotifications.ToNotificationWatches();
        await using var watcher = notificationNames.Any()
            ? await behavior.WatchAsync(
                notificationNames,
                notifications.Enqueue
            )
            : null;

        if (EqualityComparer<TEvent>.Default.Equals(@event, default))
        {
            var result = new SendResult(
                EventStatus.Invalid,
                new EventValidation(false, [new ValidationResult("Event not provided")])
            );

            var behaviorInfo = await (owner ?? behavior).GetBehaviorInfo(context);
            return result.ToResult(method ?? "[no method]", path ?? "[no path]", [], behaviorInfo, customHateoasLinks);
        }
        else
        {
            var headers = HttpBehaviorVersion.Headers(context, noImplicitInitialization: !implicitInitialization);
            if (owner != null)
            {
                headers.Remove(EventHeaderNames.BehaviorVersion);
                headers.Remove(EventHeaderNames.EndpointDefinitionVersions);
                headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding { OwnerId = owner.Id, ParentId = owner.Id };
            }
            headers[EventHeaderNames.HttpContext] = new HttpContextHeader() { Context = context };
            var result = await behavior.SendAsync(@event, headers);
            var behaviorInfo = await (owner ?? behavior).GetBehaviorInfo(context);
            
            if (watcher != null)
                await watcher.WaitForDeliveryAsync().WaitAsync(context.RequestAborted);

            return result.ToResult(method ?? "[no method]", path ?? "[no path]", notifications.ToArray(), behaviorInfo, customHateoasLinks);
        }
    }

    internal static async Task<IResult> RequestEndpointAsync<TRequest, TResponse>(this RequestBody payload, string method, string path, TRequest request, IBehavior behavior,
        bool implicitInitialization, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> customHateoasLinks, HttpContext context,
        bool includeDefaultResponse = false, bool allowDefaultRequest = false, IBehavior? owner = null)
        where TRequest : IRequest<TResponse>
    {
        var notifications = new ConcurrentQueue<EventHolder>();
        var notificationNames = payload.RequestedNotifications.ToNotificationWatches();
        await using var watcher = notificationNames.Any()
            ? await behavior.WatchAsync(
                notificationNames,
                notifications.Enqueue
            )
            : null;

        if (request is null || (!allowDefaultRequest && EqualityComparer<TRequest>.Default.Equals(request, default)))
        {
            var result = new SendResult(
                EventStatus.Invalid,
                new EventValidation(false, [new ValidationResult("Event not provided")])
            );

            var behaviorInfo = await (owner ?? behavior).GetBehaviorInfo(context);

            return result.ToResult(method ?? "[no method]", path ?? "[no path]", [], behaviorInfo, customHateoasLinks);
        }
        else
        {
            var headers = HttpBehaviorVersion.Headers(context, noImplicitInitialization: !implicitInitialization);
            if (owner != null)
            {
                headers.Remove(EventHeaderNames.BehaviorVersion);
                headers.Remove(EventHeaderNames.EndpointDefinitionVersions);
                headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding { OwnerId = owner.Id, ParentId = owner.Id };
            }
            headers[EventHeaderNames.HttpContext] = new HttpContextHeader() { Context = context };
            var requestResult = await behavior.RequestAsync(request, headers);
            var behaviorInfo = await (owner ?? behavior).GetBehaviorInfo(context);

            if (watcher != null)
                await watcher.WaitForDeliveryAsync().WaitAsync(context.RequestAborted);

            return requestResult.ToResult(method ?? "[no method]", path ?? "[no path]", notifications.ToArray(), behaviorInfo, customHateoasLinks, includeDefaultResponse);
        }
    }
}