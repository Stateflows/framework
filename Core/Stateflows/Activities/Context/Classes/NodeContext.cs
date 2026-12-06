using System.Linq;
using System.Collections.Generic;
using Stateflows.Activities.Models;
using Stateflows.Activities.Context.Interfaces;
using Stateflows.Activities.Engine;

namespace Stateflows.Activities.Context.Classes;

internal class NodeContext(Node node, Edge? edge, RootContext context, NodeScope nodeScope)
    : ICurrentNodeContext
{
    public readonly Node Node = node;

    public string Name => Node.Name;
    public string Identifier => Node.DefinitionIdentifier;

    public NodeType NodeType => Node.Type;
    public IEnumerable<IPinContext> InputPins
        => Node.InputPins.Select(pin => new PinContext(pin, Context, NodeScope)).ToArray();
    public IEnumerable<IPinContext> OutputPins
        => Node.OutputPins.Select(pin => new PinContext(pin, Context, NodeScope)).ToArray();

    internal RootContext Context { get; } = context;

    private NodeScope NodeScope { get; } = nodeScope;

    public IEnumerable<IIncomingFlowContext> IncomingFlows
        => field ??= Node.IncomingEdges.Select(e => new FlowContext(Context, NodeScope, e));

    public IEnumerable<IFlowContext> OutgoingFlows
        => field ??= Node.Edges.Select(e => new FlowContext(Context, NodeScope, e));

    public bool TryGetParentNode(out INodeContext parentNodeContext)
    {
        var parent = Node.Parent;

        parentNodeContext = parent != null
            ? new NodeContext(parent, null, Context, null)
            : null;

        return parentNodeContext != null;
    }

    public bool TryGetCurrentFlow(out IIncomingFlowContext flowContext)
    {
        flowContext = edge != null
            ? new FlowContext(Context, NodeScope, edge)
            : null;

        return flowContext != null;
    }
}