using Stateflows.Common;
using Stateflows.Activities;
using Stateflows.Extensions.MinimalAPIs.Interfaces;
using IActivityNodeContext = Stateflows.Extensions.MinimalAPIs.Interfaces.IActivityNodeContext;

namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>Implements the request-scoped Activity endpoint context populated by the endpoint filter.</summary>
public class ActivityEndpointContext : BehaviorEndpointContext, IActivityEndpointContext
{
    private IReadOnlyTree<IActivityNodeContext>? activeNodes;
    internal Func<int, string, NodeType> GetNodeType { get; set; }
    /// <inheritdoc/>
    public IReadOnlyTree<IActivityNodeContext> ActiveNodes =>
        activeNodes ??= (ElementsTree ?? new Tree<string>())
            .Translate<IActivityNodeContext>(name => new ActivityNodeContext()
            {
                Name = name,
                NodeType = GetNodeType(DefinitionVersion, name)
            })
            .AsReadOnly();
}