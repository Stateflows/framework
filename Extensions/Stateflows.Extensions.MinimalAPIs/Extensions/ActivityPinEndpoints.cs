using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Extensions.MinimalAPIs.Headers;

namespace Stateflows.Extensions.MinimalAPIs;

internal static class ActivityPinEndpoints
{
    internal static bool IsMappable<TToken>()
        => IsMappable(typeof(TToken));

    private static bool IsMappable(Type tokenType)
        => !tokenType.IsDefined(typeof(NoApiMappingAttribute), inherit: true);

    internal static void RegisterPayloadPinEndpoint(this IEndpointRouteBuilder routes, Interceptor interceptor,
        PayloadDefinition definition, string activityName, bool hasDefaultInstance, HateoasLinksRegistry links, IReadOnlyCollection<Type> outputTypes)
    {
        var segment = definition.Name.ToShortName().ToCamelCase();
        foreach (var isDefault in hasDefaultInstance ? new[] { false, true } : new[] { false })
        {
            var method = HttpMethods.Post;
            var route = $"/activities/{activityName}/{(isDefault ? "" : "{instance}/")}input/{segment}";
            var behaviorClass = new BehaviorClass(BehaviorType.Activity, activityName);
            if (!interceptor.BeforePayloadEndpointDefinition(behaviorClass, definition, isDefault, ref method, ref route))
                continue;

            EndpointRouteRegistry.EnsureUnique(routes, method, route, definition.Name, isPayload: true);
            var endpointMethod = method;
            var endpointRoute = route;
            var endpoint = isDefault
                ? routes.MapBehaviorMethods(route, [method], (
                    HttpContext context, IBehaviorLocator locator,
                    [FromQuery] bool implicitInitialization = true, [FromQuery] bool sendAsStream = false,
                    [FromQuery] bool dispatchOnly = false, [FromQuery] bool stream = false)
                    => SendPayloadInputAsync(context, locator, activityName, string.Empty, definition,
                        implicitInitialization, sendAsStream, dispatchOnly, stream, endpointMethod, endpointRoute, links, outputTypes))
                : routes.MapBehaviorMethods(route, [method], (
                    HttpContext context, IBehaviorLocator locator, string instance,
                    [FromQuery] bool implicitInitialization = true, [FromQuery] bool sendAsStream = false,
                    [FromQuery] bool dispatchOnly = false, [FromQuery] bool stream = false)
                    => SendPayloadInputAsync(context, locator, activityName, instance, definition,
                        implicitInitialization, sendAsStream, dispatchOnly, stream, endpointMethod, endpointRoute, links, outputTypes));

            endpoint.WithTags($"{BehaviorType.Activity} {activityName}");
            PayloadEndpoints.ConfigureEndpoint(endpoint, behaviorClass, definition, interceptor.ValidationSchemaMappers,
                activityInput: true);
            interceptor.AfterPayloadEndpointDefinition(behaviorClass, definition, isDefault, method, route, endpoint);
            links.AddLink(activityName, new HateoasLink
            {
                Rel = $"input/{segment}", Href = route, Method = method, IsDefaultInstance = isDefault
            }, [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized]);
        }
    }

    internal static void RegisterInputPinEndpoint<TToken>(this IEndpointRouteBuilder routes, Interceptor interceptor,
        string activityName, bool hasDefaultInstance, HateoasLinksRegistry links, IReadOnlyCollection<Type> outputTypes)
    {
        foreach (var isDefault in hasDefaultInstance ? new[] { false, true } : new[] { false })
        {
            var method = HttpMethods.Post;
            var segment = Utils.GetEventName<TToken>();
            var route = $"/activities/{activityName}/{(isDefault ? "" : "{instance}/")}input/{segment}";
            var behaviorClass = new BehaviorClass(BehaviorType.Activity, activityName);
            if (!interceptor.BeforeEventEndpointDefinition<TokensInput<TToken>>(behaviorClass, isDefault, ref method, ref route))
                continue;

            EndpointRouteRegistry.EnsureUnique(routes, method, route, Event<TokensInput<TToken>>.Name, isPayload: true);
            var endpointMethod = method;
            var endpointRoute = route;
            var endpoint = isDefault
                ? routes.MapBehaviorMethods(route, [method], (
                    HttpContext context, IBehaviorLocator locator, [FromBody] ActivityInputBody<TToken> payload,
                    [FromQuery] bool implicitInitialization = true, [FromQuery] bool sendAsStream = false,
                    [FromQuery] bool dispatchOnly = false, [FromQuery] bool stream = false)
                    => SendInputAsync(context, locator, activityName, string.Empty, payload,
                        implicitInitialization, sendAsStream, dispatchOnly, stream, endpointMethod, endpointRoute, links, outputTypes))
                : routes.MapBehaviorMethods(route, [method], (
                    HttpContext context, IBehaviorLocator locator, string instance, [FromBody] ActivityInputBody<TToken> payload,
                    [FromQuery] bool implicitInitialization = true, [FromQuery] bool sendAsStream = false,
                    [FromQuery] bool dispatchOnly = false, [FromQuery] bool stream = false)
                    => SendInputAsync(context, locator, activityName, instance, payload,
                        implicitInitialization, sendAsStream, dispatchOnly, stream, endpointMethod, endpointRoute, links, outputTypes));

            endpoint.WithTags($"{BehaviorType.Activity} {activityName}");
            endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
            {
                PayloadOpenApi.ApplyTypedActivityInput(operation);
                return Task.CompletedTask;
            });
            interceptor.AfterEventEndpointDefinition<TokensInput<TToken>>(behaviorClass, isDefault, method, route, endpoint);
            links.AddLink(activityName, new HateoasLink { Rel = $"input/{segment}", Href = route, Method = method, IsDefaultInstance = isDefault },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized]);
        }
    }

    private static async Task<IResult> SendInputAsync<TToken>(HttpContext context, IBehaviorLocator locator,
        string activityName, string instance, ActivityInputBody<TToken> payload, bool implicitInitialization,
        bool sendAsStream, bool dispatchOnly, bool stream, string method, string route, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> links,
        IReadOnlyCollection<Type> outputTypes)
    {
        var (authorized, failure) = await Utils.AuthorizeEventAsync(typeof(TToken), context.RequestServices, context);
        if (!authorized) return failure!;
        if (payload.Tokens == null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["tokens"] = ["A token batch is required."] });
        if (!dispatchOnly && !sendAsStream && payload.RequestedTokens?.Any(name => name == null) == true)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["requestedTokens"] = ["An array of strings is required."] });
        if (!locator.TryLocateBehavior(new BehaviorId(BehaviorType.Activity, activityName, instance), out var behavior))
            return Results.NotFound();
        using (behavior)
            return await HandleInputAsync(context, behavior, new TokensInput<TToken>().AddRange(payload.Tokens),
                payload.RequestedNotifications, payload.RequestedTokens, implicitInitialization, sendAsStream, dispatchOnly, stream, method, route, links, outputTypes);
    }

    private static async Task<IResult> SendPayloadInputAsync(HttpContext context, IBehaviorLocator locator,
        string activityName, string instance, PayloadDefinition definition, bool implicitInitialization,
        bool sendAsStream, bool dispatchOnly, bool stream, string method, string route, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> links,
        IReadOnlyCollection<Type> outputTypes)
    {
        var services = context.RequestServices;
        var payload = await PayloadRequestReader.ReadAsync(context.Request, definition,
            services.GetRequiredService<IPayloadFactory>(), services.GetRequiredService<IPayloadsRegister>(), context.RequestAborted,
            ignoreRequestedNotifications: dispatchOnly || sendAsStream, includeRequestedTokens: true);
        if (payload.Event == null)
        {
            var errors = payload.Errors.GroupBy(error => error.MemberNames.FirstOrDefault() ?? "event")
                .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage ?? "Invalid payload.").ToArray());
            return Results.ValidationProblem(errors);
        }
        if (!locator.TryLocateBehavior(new BehaviorId(BehaviorType.Activity, activityName, instance), out var behavior))
            return Results.NotFound();
        using (behavior)
            return await HandleInputAsync(context, behavior, new TokensInput().Add(payload.Event),
                payload.RequestedNotifications, payload.RequestedTokens, implicitInitialization, sendAsStream, dispatchOnly, stream, method, route, links, outputTypes);
    }

    private static async Task<IResult> HandleInputAsync<TInput>(HttpContext context, IBehavior behavior, TInput input,
        RequestedNotification[]? requestedNotifications, string[]? requestedTokens, bool implicitInitialization, bool sendAsStream,
        bool dispatchOnly, bool stream, string method, string route, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> links,
        IReadOnlyCollection<Type> outputTypes)
        where TInput : IRequest<TokensOutput>
    {
        if (dispatchOnly)
            return await behavior.DispatchEndpointAsync(input, context, stream, implicitInitialization, sendAsStream);
        var headers = HttpBehaviorVersion.Headers(context, noImplicitInitialization: !implicitInitialization);
        headers[EventHeaderNames.HttpContext] = new HttpContextHeader { Context = context };
        if (sendAsStream)
        {
            headers[EventHeaderNames.Stream] = true;
            var admission = await behavior.SendAsync(input, headers);
            return PayloadJson.SerializeObject(new ResponseBody(admission, [], [], new Dictionary<string, object>
            {
                ["id"] = behavior.Id
            })).ToResult(admission.Status);
        }

        var names = requestedNotifications.ToNotificationWatches();
        var tokenNames = requestedTokens?.Where(name => !string.IsNullOrEmpty(name)).ToHashSet(StringComparer.Ordinal) ?? [];
        var allowedTypes = new HashSet<Type>();
        foreach (var type in outputTypes.Where(type => IsMappable(type) &&
                     (type == typeof(Payload) ? tokenNames.Count > 0 : tokenNames.Contains(type.GetTokenName()))))
        {
            var (authorized, failure) = await Utils.AuthorizeEventAsync(type, context.RequestServices, context);
            if (!authorized) return failure!;
            allowedTypes.Add(type);
        }
        var notifications = new ConcurrentQueue<EventHolder>();
        using var writeLock = new SemaphoreSlim(1, 1);
        async Task WriteAsync(string name, object value)
        {
            await writeLock.WaitAsync(context.RequestAborted);
            try
            {
                await context.Response.WriteAsync($"event: {name}\ndata: {PayloadJson.SerializeObject(value)}\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
            finally { writeLock.Release(); }
        }

        await using var watcher = names.Length == 0 ? null : await behavior.WatchAsync(names, async notification =>
        {
            if (stream) await WriteAsync(notification.Name, notification);
            else notifications.Enqueue(notification);
        });
        if (stream)
        {
            context.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");
            await context.Response.StartAsync(context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }

        SendResult result;
        TokenHolder[] tokens = [];
        if (tokenNames.Count > 0)
        {
            var request = await behavior.RequestAsync(input, headers);
            result = request;
            if (request.Response != null)
            {
                var selected = request.Response.Tokens.Where(token => allowedTypes.Contains(token.PayloadType) &&
                    tokenNames.Contains(token.Name) && IsMappable(token.ActualPayloadType)).ToArray();
                foreach (var type in selected.Select(token => token.ActualPayloadType).Distinct()
                             .Where(type => !allowedTypes.Contains(type)))
                {
                    var (authorized, failure) = await Utils.AuthorizeEventAsync(type, context.RequestServices, context);
                    if (!authorized)
                    {
                        if (!stream) return failure!;
                        await WriteAsync("error", new { message = "An output token is not authorized." });
                        return Results.Empty;
                    }
                }
                tokens = selected;
            }
        }
        else
            result = await behavior.SendAsync(input, headers);

        if (watcher != null)
            await watcher.WaitForDeliveryAsync().WaitAsync(context.RequestAborted);
        if (stream)
        {
            if (result.Status.ToHttpStatusCode() >= 400)
            {
                await WriteAsync("error", new ResponseBody(result, [], [], new Dictionary<string, object>()));
                return Results.Empty;
            }
            foreach (var token in tokens)
                await WriteAsync(token.Name, token);
            try { await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            return Results.Empty;
        }
        var info = await behavior.GetBehaviorInfo(context);
        var body = new ActivityInputResponseBody(result, notifications.ToArray(), tokens,
            info.ToHateoasLinks(method, route, links), info.ToMetadata());
        return PayloadJson.SerializeObject(body).ToResult(result.Status);
    }
}
