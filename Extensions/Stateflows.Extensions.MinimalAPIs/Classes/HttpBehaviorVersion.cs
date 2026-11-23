using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal static class HttpBehaviorVersion
{
    internal static readonly object EndpointVersionsKey = new();

    internal static Dictionary<string, object> Headers(HttpContext context, bool noImplicitInitialization = false)
    {
        var headers = new Dictionary<string, object>();
        if (noImplicitInitialization)
            headers[EventHeaderNames.NoImplicitInitialization] = true;
        if (context.Request.Headers.TryGetValue(EventHeaderNames.BehaviorVersion, out var version))
            headers[EventHeaderNames.BehaviorVersion] = version.Count == 1 ? version[0]! : version.ToArray();
        if (context.Items.TryGetValue(EndpointVersionsKey, out var endpointVersions))
            headers[EventHeaderNames.EndpointDefinitionVersions] = endpointVersions!;
        return headers;
    }

    internal static async ValueTask<object?> CheckAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next, BehaviorClass behaviorClass, bool isDefaultInstance)
    {
        if (!context.HttpContext.Request.Headers.ContainsKey(EventHeaderNames.BehaviorVersion) ||
            context.HttpContext.Items.ContainsKey(EndpointVersionsKey))
            return await next(context);

        var locator = context.HttpContext.RequestServices.GetRequiredService<IBehaviorLocator>();
        var instance = isDefaultInstance ? string.Empty : context.HttpContext.Request.RouteValues["instance"] as string ?? string.Empty;
        if (!locator.TryLocateBehavior(new BehaviorId(behaviorClass.Type, behaviorClass.Name, instance), out var behavior))
            return Results.NotFound();

        var result = await behavior.GetStatusAsync(Headers(context.HttpContext, noImplicitInitialization: true));
        if (result.Status == EventStatus.Rejected)
            return Results.Conflict();
        if (result.Response == null)
            return Results.NotFound();
        return await next(context);
    }
}
