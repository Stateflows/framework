using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Routing;

namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>
/// Detects event endpoints whose shortened route segments collide although their full event names differ.
/// Collisions between distinct events, payloads, typed Activity pins, and custom endpoints fail fast.
/// </summary>
internal static class EndpointRouteRegistry
{
    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, Dictionary<string, (string EventName, bool IsPayload, bool IsCustom)>> MappedRoutes = new();
    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, IEndpointRouteBuilder> ParentRoutes = new();

    public static void RegisterGroup(IEndpointRouteBuilder group, IEndpointRouteBuilder parent)
        => ParentRoutes.Add(group, parent);

    private static IEndpointRouteBuilder GetRoot(IEndpointRouteBuilder routeBuilder)
    {
        while (ParentRoutes.TryGetValue(routeBuilder, out var parent))
            routeBuilder = parent;
        return routeBuilder;
    }

    public static void EnsureUnique(IEndpointRouteBuilder routeBuilder, string method, string route, string eventName, bool isPayload)
    {
        if (EndpointMappingScope.Current != null)
            return;
        routeBuilder = GetRoot(routeBuilder);
        var routes = MappedRoutes.GetOrCreateValue(routeBuilder);
        var key = $"{method.ToUpperInvariant()} {route.ToLowerInvariant()}";
        lock (routes)
        {
            if (routes.TryGetValue(key, out var existing) && (existing.IsCustom || existing.EventName != eventName))
            {
                throw new InvalidOperationException(
                    $"Events '{existing.EventName}' and '{eventName}' map to the same endpoint '{key}'. " +
                    "Use ConfigureEventEndpoint(...) with UpdateRoute(...) to give one of them a distinct route.");
            }

            routes.TryAdd(key, (eventName, isPayload, false));
        }
    }

    public static void EnsureCustomUnique(IEndpointRouteBuilder routeBuilder, IEnumerable<string> methods, string route)
    {
        if (EndpointMappingScope.Current != null)
            return;
        var routes = MappedRoutes.GetOrCreateValue(GetRoot(routeBuilder));
        lock (routes)
        {
            foreach (var method in methods)
            {
                var key = $"{method.ToUpperInvariant()} {route.ToLowerInvariant()}";
                if (routes.TryGetValue(key, out var existing))
                    throw new InvalidOperationException(
                        $"Custom endpoint '{key}' conflicts with endpoint '{existing.EventName}'. Configure distinct routes for conflicting definitions.");
                routes.Add(key, ("custom endpoint", false, true));
            }
        }
    }
}
