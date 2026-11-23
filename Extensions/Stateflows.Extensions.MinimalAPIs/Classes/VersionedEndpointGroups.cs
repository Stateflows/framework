using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class VersionedEndpointGroups<TKey> where TKey : notnull
{
    public void Register(TKey key, int version, IEndpointRouteBuilder routes, BehaviorClass behaviorClass,
        Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> links, Action<IEndpointRouteBuilder> register,
        BehaviorStatus[]? supportedStatuses = null, bool streamInput = false, bool standardEndpoints = false)
    {
        var group = routes.MapGroup("");
        EndpointRouteRegistry.RegisterGroup(group, routes);
        using var scope = new EndpointMappingScope(routes, (this, key), version, behaviorClass, streamInput, standardEndpoints).Enter();
        var counts = links.ToDictionary(entry => entry.Key, entry => entry.Value.Count);
        register(group);
        foreach (var (name, scopedLinks) in links)
        {
            var start = counts.TryGetValue(name, out var count) ? count : 0;
            for (var index = start; index < scopedLinks.Count; index++)
            {
                var (link, statuses) = scopedLinks[index];
                link.DefinitionVersions = new HashSet<int> { version };
                link.DefinitionStatuses = supportedStatuses == null
                    ? null
                    : new Dictionary<int, HashSet<BehaviorStatus>> { [version] = supportedStatuses.ToHashSet() };
                scopedLinks[index] = (link, statuses);
            }
        }
    }
}
