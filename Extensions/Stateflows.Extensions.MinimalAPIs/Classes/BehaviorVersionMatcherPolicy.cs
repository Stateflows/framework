using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class BehaviorVersionDispatchRegistration;

internal sealed class BehaviorVersionDispatchGroup
{
    public bool RequiresDispatch { get; set; }
    public List<VersionedEndpointMapping.Registration> Registrations { get; } = [];
}

internal sealed record BehaviorVersionDispatchBranch(
    BehaviorVersionDispatchGroup Group, BehaviorClass BehaviorClass, IReadOnlySet<int> Versions, bool IsInstanceList) : IDynamicEndpointMetadata
{
    // Contract-dependent routing policies must run after version selection, not prune branches in the DFA.
    public bool IsDynamic => Group.RequiresDispatch && !IsInstanceList;
}

internal sealed class BehaviorVersionMatcherPolicy : MatcherPolicy, IEndpointSelectorPolicy
{
    private static readonly Endpoint Conflict = new(
        context => Results.Conflict().ExecuteAsync(context), new EndpointMetadataCollection(), "Behavior version conflict");
    private static readonly Endpoint NotFound = new(
        context => Results.NotFound().ExecuteAsync(context), new EndpointMetadataCollection(), "Behavior version not found");

    // HTTP method matching runs at -1000; content-type matching runs at -100.
    public override int Order => -500;

    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints)
        => endpoints.Any(endpoint => endpoint.Metadata.GetMetadata<BehaviorVersionDispatchBranch>() is { IsInstanceList: false, Group.RequiresDispatch: true });

    public async Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
    {
        var selections = new Dictionary<(BehaviorClass Class, string Instance), int?>();
        for (var index = 0; index < candidates.Count; index++)
        {
            if (!candidates.IsValidCandidate(index) ||
                candidates[index].Endpoint.Metadata.GetMetadata<BehaviorVersionDispatchBranch>() is not { IsInstanceList: false, Group.RequiresDispatch: true } branch)
                continue;

            var instance = candidates[index].Values?["instance"] as string ?? string.Empty;
            var key = (branch.BehaviorClass, instance);
            if (!selections.TryGetValue(key, out var version))
            {
                var locator = httpContext.RequestServices.GetRequiredService<IBehaviorLocator>();
                var behaviorClass = branch.BehaviorClass;
                if (!locator.TryLocateBehavior(new BehaviorId(behaviorClass.Type, behaviorClass.Name, instance), out var behavior))
                    version = null;
                else
                {
                    var result = await behavior.RequestAsync(new BehaviorInfoRequest { DefinitionVersionOnly = true },
                        HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true));
                    if (result.Status == EventStatus.Rejected)
                    {
                        httpContext.SetEndpoint(Conflict);
                        for (var candidate = 0; candidate < candidates.Count; candidate++)
                            candidates.SetValidity(candidate, false);
                        return;
                    }
                    if (result.Response == null || result.Response.DefinitionVersion <= 0)
                        throw new InvalidOperationException(
                            $"Unable to determine the definition version of behavior '{behaviorClass.Type} {behaviorClass.Name}:{instance}' (status: {result.Status}).");
                    version = result.Response.DefinitionVersion;
                }
                selections.Add(key, version);
            }
            candidates.SetValidity(index, version.HasValue && branch.Versions.Contains(version.Value));
        }
        if (!Enumerable.Range(0, candidates.Count).Any(candidates.IsValidCandidate))
            httpContext.SetEndpoint(NotFound);
    }
}
