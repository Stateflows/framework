using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Interfaces;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class EndpointMappingScope(
    IEndpointRouteBuilder root, object identity, int version, BehaviorClass behaviorClass, bool streamInput, bool standardEndpoints) : IDisposable
{
    private static readonly AsyncLocal<EndpointMappingScope?> Slot = new();
    private readonly EndpointMappingScope? previous = Slot.Value;
    public static EndpointMappingScope? Current => Slot.Value;
    public IEndpointRouteBuilder Root { get; } = root;
    public object Identity { get; } = identity;
    public int Version { get; } = version;
    public BehaviorClass BehaviorClass { get; } = behaviorClass;
    public bool StreamInput { get; } = streamInput;
    public bool StandardEndpoints { get; } = standardEndpoints;
    public bool Disabled { get; set; }
    public bool IsInstanceList { get; set; }
    public string? Description { get; set; }
    public List<Action<IEndpointConventionBuilder>> Configurators { get; } = [];

    public EndpointMappingScope Enter()
    {
        Slot.Value = this;
        return this;
    }

    public void BeginEndpoint(bool isInstanceList = false)
    {
        Disabled = false;
        IsInstanceList = isInstanceList;
        Description = null;
        Configurators.Clear();
    }

    public void Dispose() => Slot.Value = previous;
}

internal static class VersionedEndpointMapping
{
    private sealed record Registration(
        object Identity, string Description, string[] Methods, HashSet<int> Versions, Action<IEndpointConventionBuilder>[] Configurators);

    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, Dictionary<string, Registration>> Registrations = new();

    public static RouteHandlerBuilder MapBehaviorMethods(
        this IEndpointRouteBuilder routes, string pattern, IEnumerable<string> httpMethods, Delegate handler)
    {
        if (EndpointMappingScope.Current is not { } scope)
            return routes.MapMethods(pattern, httpMethods, handler);
        if (scope.Disabled)
            return new RouteHandlerBuilder([]);

        var methods = httpMethods.Select(method => method.ToUpperInvariant()).Distinct().Order().ToArray();
        var registrations = Registrations.GetValue(scope.Root, _ => new(StringComparer.OrdinalIgnoreCase));
        var keys = methods.Length == 0 ? new[] { $"* {pattern}" } : methods.Select(method => $"{method} {pattern}").ToArray();
        var existing = keys.Select(key => registrations.GetValueOrDefault(key)).FirstOrDefault(value => value != null);
        existing ??= methods.Length == 0
            ? registrations.FirstOrDefault(entry => entry.Key.EndsWith($" {pattern}", StringComparison.OrdinalIgnoreCase)).Value
            : registrations.GetValueOrDefault($"* {pattern}");
        if (existing != null)
        {
            if (!Equals(existing.Identity, scope.Identity) ||
                !existing.Methods.SequenceEqual(methods) ||
                keys.Any(key => !ReferenceEquals(registrations.GetValueOrDefault(key), existing)))
                throw new InvalidOperationException(
                    $"Endpoint '{string.Join(", ", methods)} {pattern}' conflicts: '{scope.Description ?? pattern}' and '{existing.Description}' map to the same endpoint (incompatible endpoint definitions).");
            if (!existing.Configurators.SequenceEqual(scope.Configurators))
                throw new InvalidOperationException(
                    $"Endpoint '{string.Join(", ", methods)} {pattern}' has incompatible handler conventions across versions. Configure distinct routes for these versions.");

            existing.Versions.Add(scope.Version);
            // Reused routes contribute versions and links without applying endpoint conventions again.
            return new RouteHandlerBuilder([]);
        }

        var versions = new HashSet<int> { scope.Version };
        var registration = new Registration(scope.Identity, scope.Description ?? pattern, methods, versions, scope.Configurators.ToArray());
        foreach (var key in keys)
            registrations.Add(key, registration);

        var endpoint = routes.MapMethods(pattern, methods, handler)
            .WithMetadata(new BehaviorVersionOpenApi.DefinitionVersions(versions));
        if (!scope.IsInstanceList)
        {
            var unrestrictedVersions = scope.StandardEndpoints
                ? scope.Root.ServiceProvider.GetServices<IBehaviorProvider>()
                    .Where(provider => provider.IsLocal).OfType<IVersionedBehaviorProvider>()
                    .SelectMany(provider => provider.BehaviorVersions.TryGetValue(scope.BehaviorClass, out var values)
                        ? values : Array.Empty<int>()).Distinct().ToArray()
                : [];
            AddVersionFilter(endpoint, scope.BehaviorClass, versions, scope.StreamInput, unrestrictedVersions);
        }
        return endpoint;
    }

    private static void AddVersionFilter(RouteHandlerBuilder endpoint, BehaviorClass behaviorClass,
        HashSet<int> supportedVersions, bool streamInput, int[] unrestrictedVersions)
    {
        endpoint.AddEndpointFilter(async (context, next) =>
        {
            if (unrestrictedVersions.Length > 0 && unrestrictedVersions.All(supportedVersions.Contains))
                return await next(context);

            if (streamInput && context.HttpContext.Request.Query.TryGetValue("sendAsStream", out var stream) &&
                stream.Count == 1 && bool.TryParse(stream[0], out var isStream) && isStream)
            {
                context.HttpContext.Items[HttpBehaviorVersion.EndpointVersionsKey] = supportedVersions.ToArray();
                return await next(context);
            }

            var locator = context.HttpContext.RequestServices.GetRequiredService<IBehaviorLocator>();
            var instance = context.HttpContext.Request.RouteValues["instance"] as string ?? string.Empty;
            if (!locator.TryLocateBehavior(new BehaviorId(behaviorClass.Type, behaviorClass.Name, instance), out var behavior))
                return Results.NotFound();

            var result = await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(context.HttpContext, noImplicitInitialization: true));
            if (result.Status == EventStatus.Rejected)
                return Results.Conflict();
            if (result.Response == null || result.Response.DefinitionVersion <= 0)
                throw new InvalidOperationException(
                    $"Unable to determine the definition version of behavior '{behaviorClass.Type} {behaviorClass.Name}:{instance}' (status: {result.Status}).");

            return supportedVersions.Contains(result.Response.DefinitionVersion)
                ? await next(context)
                : Results.NotFound();
        });
    }
}
