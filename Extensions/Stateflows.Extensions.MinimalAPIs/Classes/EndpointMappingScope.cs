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
    internal sealed record Registration(
        object Identity, string Description, string[] Methods, HashSet<int> Versions, Action<IEndpointConventionBuilder>[] Configurators,
        BehaviorClass BehaviorClass, bool IsInstanceList, EmbeddedEndpointDispatchGroup? EmbeddedGroup);

    private static readonly ConditionalWeakTable<IEndpointRouteBuilder, Dictionary<string, BehaviorVersionDispatchGroup>> Registrations = new();

    public static RouteHandlerBuilder MapBehaviorMethods(
        this IEndpointRouteBuilder routes, string pattern, IEnumerable<string> httpMethods, Delegate handler, Delegate? customHandler = null,
        object? identityOverride = null, EmbeddedEndpointDispatchBranch? embeddedBranch = null)
    {
        if (EndpointMappingScope.Current is not { } scope)
            return ConfigureNotificationSchema(routes.MapMethods(pattern, httpMethods, handler), handler);
        if (scope.Disabled)
            return new RouteHandlerBuilder([]);

        object identity = identityOverride ?? (customHandler == null ? scope.Identity : (scope.Identity, customHandler));
        var methods = httpMethods.Select(method => method.ToUpperInvariant()).Distinct().Order().ToArray();
        var registrations = Registrations.GetValue(scope.Root, _ => new(StringComparer.OrdinalIgnoreCase));
        if (!registrations.TryGetValue(pattern, out var group))
            registrations.Add(pattern, group = new BehaviorVersionDispatchGroup());
        var overlapping = group.Registrations
            .Where(existing => methods.Length == 0 || existing.Methods.Length == 0 || existing.Methods.Intersect(methods).Any())
            .ToArray();
        var compatible = overlapping.FirstOrDefault(existing => Equals(existing.Identity, identity) &&
            existing.Methods.SequenceEqual(methods) && existing.Configurators.SequenceEqual(scope.Configurators));
        foreach (var existing in overlapping)
        {
            if ((existing.Versions.Contains(scope.Version) && !ReferenceEquals(existing, compatible) &&
                 (embeddedBranch == null || !ReferenceEquals(existing.EmbeddedGroup, embeddedBranch.Group))) ||
                existing.BehaviorClass != scope.BehaviorClass ||
                existing.IsInstanceList != scope.IsInstanceList)
                throw new InvalidOperationException(
                    $"Endpoint '{string.Join(", ", methods)} {pattern}' conflicts: '{scope.Description ?? pattern}' and '{existing.Description}' map to the same endpoint (incompatible endpoint definitions).");
        }
        if (compatible != null)
        {
            compatible.Versions.Add(scope.Version);
            // Reused routes contribute versions and links without applying endpoint conventions again.
            return new RouteHandlerBuilder([]);
        }
        if (overlapping.Length > 0)
        {
            if (scope.IsInstanceList)
                throw new InvalidOperationException(
                    $"Endpoint '{pattern}' has incompatible handler conventions across versions. Instance-list endpoints cannot dispatch by instance version; configure distinct routes.");
            if (scope.Root.ServiceProvider.GetService<BehaviorVersionDispatchRegistration>() == null)
                throw new InvalidOperationException(
                    $"Endpoint '{string.Join(", ", methods)} {pattern}' has incompatible endpoint definitions or handler conventions across versions. Call services.AddStateflowsMinimalAPIs() before building the application to enable shared version dispatch.");
            group.RequiresDispatch = true;
        }

        var versions = new HashSet<int> { scope.Version };
        var registration = new Registration(identity, scope.Description ?? pattern, methods, versions, scope.Configurators.ToArray(),
            scope.BehaviorClass, scope.IsInstanceList, embeddedBranch?.Group);
        group.Registrations.Add(registration);

        var endpoint = ConfigureNotificationSchema(routes.MapMethods(pattern, methods, handler), handler)
            .WithMetadata(new BehaviorVersionOpenApi.DefinitionVersions(versions),
                new BehaviorVersionDispatchBranch(group, scope.BehaviorClass, versions, scope.IsInstanceList),
                new HttpBehaviorVersion.DispatchOnlyEndpoint(customHandler == null &&
                    handler.Method.GetParameters().Any(parameter => parameter.Name == "dispatchOnly" && parameter.ParameterType == typeof(bool))));
        if (embeddedBranch != null)
            endpoint.WithMetadata(embeddedBranch);
        endpoint.AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
        {
            BehaviorVersionDispatchOpenApi.Capture(operation, context, group, versions);
            return Task.CompletedTask;
        });
        if (!scope.IsInstanceList)
        {
            var unrestrictedVersions = scope.Root.ServiceProvider.GetServices<IBehaviorProvider>()
                    .Where(provider => provider.IsLocal).OfType<IVersionedBehaviorProvider>()
                    .SelectMany(provider => provider.BehaviorVersions.TryGetValue(scope.BehaviorClass, out var values)
                        ? values : Array.Empty<int>()).Distinct().ToArray();
            AddVersionFilter(endpoint, scope.BehaviorClass, versions, scope.StreamInput, unrestrictedVersions, scope.StandardEndpoints);
        }
        return endpoint;
    }

    private static RouteHandlerBuilder ConfigureNotificationSchema(RouteHandlerBuilder endpoint, Delegate handler)
    {
        if (handler.Method.GetParameters().Any(parameter => typeof(RequestBody).IsAssignableFrom(parameter.ParameterType)))
            endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
            {
                PayloadOpenApi.ApplyRequestedNotificationsSchema(operation);
                return Task.CompletedTask;
            });
        return endpoint;
    }

    private static void AddVersionFilter(RouteHandlerBuilder endpoint, BehaviorClass behaviorClass,
        HashSet<int> supportedVersions, bool streamInput, int[] unrestrictedVersions, bool standardEndpoints)
    {
        endpoint.AddEndpointFilter(async (context, next) =>
        {
            var dispatchOnly = HttpBehaviorVersion.IsDispatchOnly(context.HttpContext);
            if ((standardEndpoints || dispatchOnly) && unrestrictedVersions.Length > 0 && unrestrictedVersions.All(supportedVersions.Contains))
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

            var result = await behavior.RequestAsync(new BehaviorInfoRequest { DefinitionVersionOnly = dispatchOnly },
                HttpBehaviorVersion.Headers(context.HttpContext, noImplicitInitialization: true));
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
