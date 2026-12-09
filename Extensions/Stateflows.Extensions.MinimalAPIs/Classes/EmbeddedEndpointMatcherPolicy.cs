using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.StateMachines;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class EmbeddedEndpointDispatchGroup;

internal sealed record EmbeddedEndpointDispatchBranch(
    EmbeddedEndpointDispatchGroup Group, BehaviorClass Owner, string? Scope, int Order) : IDynamicEndpointMetadata
{
    public bool IsDynamic => true;
}

internal sealed class EmbeddedEndpointMatcherPolicy : MatcherPolicy, IEndpointSelectorPolicy
{
    private static readonly Endpoint Conflict = new(
        context => Results.Conflict().ExecuteAsync(context), new EndpointMetadataCollection(), "Behavior version conflict");
    private static readonly Endpoint NotFound = new(
        context => Results.NotFound().ExecuteAsync(context), new EndpointMetadataCollection(), "Embedded endpoint unavailable");

    public override int Order => -400;

    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints)
        => endpoints.Any(endpoint => endpoint.Metadata.GetMetadata<EmbeddedEndpointDispatchBranch>() != null);

    public async Task ApplyAsync(HttpContext context, CandidateSet candidates)
    {
        var matches = new Dictionary<EmbeddedEndpointDispatchGroup, List<(int Index, EmbeddedEndpointDispatchBranch Branch)>>();
        for (var index = 0; index < candidates.Count; index++)
        {
            if (!candidates.IsValidCandidate(index) ||
                candidates[index].Endpoint.Metadata.GetMetadata<EmbeddedEndpointDispatchBranch>() is not { } branch)
                continue;
            if (!matches.TryGetValue(branch.Group, out var group))
                matches.Add(branch.Group, group = []);
            group.Add((index, branch));
        }

        var states = new Dictionary<(BehaviorClass Owner, string Instance), (BehaviorStatus Status, Dictionary<string, int> Depths)?>();
        foreach (var group in matches.Values)
        {
            var first = group[0];
            var instance = candidates[first.Index].Values?["instance"] as string ?? string.Empty;
            var key = (first.Branch.Owner, instance);
            if (!states.TryGetValue(key, out var state))
            {
                var locator = context.RequestServices.GetRequiredService<IBehaviorLocator>();
                if (!locator.TryLocateBehavior(new BehaviorId(key.Owner.Type, key.Owner.Name, instance), out var behavior))
                    state = null;
                else
                {
                    var headers = HttpBehaviorVersion.Headers(context, noImplicitInitialization: true);
                    BehaviorInfo? info;
                    EventStatus status;
                    if (key.Owner.Type == BehaviorType.StateMachine)
                    {
                        var result = await behavior.RequestAsync(new StateMachineInfoRequest(), headers);
                        info = result.Response;
                        status = result.Status;
                    }
                    else
                    {
                        var result = await behavior.RequestAsync(new ActivityInfoRequest(), headers);
                        info = result.Response;
                        status = result.Status;
                    }
                    if (status == EventStatus.Rejected)
                    {
                        context.SetEndpoint(Conflict);
                        for (var index = 0; index < candidates.Count; index++)
                            candidates.SetValidity(index, false);
                        return;
                    }
                    if (info == null)
                        state = null;
                    else
                    {
                        var depths = new Dictionary<string, int>();
                        var root = info switch
                        {
                            StateMachineInfo machine => machine.CurrentStates?.Root,
                            ActivityInfo activity => activity.ActiveNodes?.Root,
                            _ => null
                        };
                        void Visit(IReadOnlyTreeNode<string>? node, int depth)
                        {
                            if (node == null) return;
                            if (node.Value != null && (!depths.TryGetValue(node.Value, out var previous) || depth > previous))
                                depths[node.Value] = depth;
                            foreach (var child in node.Nodes)
                                Visit(child, depth + 1);
                        }
                        Visit(root, 0);
                        state = (info.BehaviorStatus, depths);
                    }
                }
                states.Add(key, state);
            }

            var selected = -1;
            var selectedDepth = int.MinValue;
            var selectedOrder = int.MaxValue;
            foreach (var (index, branch) in group)
            {
                var depth = -1;
                var available = state.HasValue && (branch.Scope == null
                    ? state.Value.Status == BehaviorStatus.Initialized
                    : state.Value.Depths.TryGetValue(branch.Scope, out depth));
                if (available && (depth > selectedDepth || depth == selectedDepth && branch.Order < selectedOrder))
                {
                    selected = index;
                    selectedDepth = depth;
                    selectedOrder = branch.Order;
                }
            }
            foreach (var (index, _) in group)
                candidates.SetValidity(index, index == selected);
        }

        if (matches.Count > 0 && !Enumerable.Range(0, candidates.Count).Any(candidates.IsValidCandidate))
            context.SetEndpoint(NotFound);
    }
}
