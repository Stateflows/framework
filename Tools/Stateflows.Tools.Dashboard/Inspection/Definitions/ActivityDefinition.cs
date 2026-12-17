using System.Collections.Generic;
using Stateflows.Activities;

namespace Stateflows.Tools.Dashboard.Inspection.Definitions;

/// <summary>A detached structural view of a registered Activity, including nested scopes and resolved endpoints.</summary>
public sealed record ActivityDefinition(
    string Name, int Version, IReadOnlyList<ActivityNodeDefinition> Nodes,
    IReadOnlyList<ActivityFlowDefinition> Flows)
{
    public bool Embedded { get; init; }
}

/// <summary>A node whose identity can be correlated with runtime node contexts.</summary>
public sealed record ActivityNodeDefinition(
    string Id, string Name, NodeType Kind, string? ParentId, string? PinTokenType, IReadOnlyList<string> PinTokenNames,
    string? EventName, NodeOptions Options,
    string? BehaviorType = null, string? BehaviorName = null, string? BehaviorImplementation = null,
    bool RegisteredForEmbedding = false, bool StreamingOutput = false);

/// <summary>A flow including its actual endpoints, token conversion, weight, and fallback semantics.</summary>
public sealed record ActivityFlowDefinition(
    string Id, string SourceId, string TargetId, string TokenType, string TargetTokenType,
    int Weight, bool IsElse, bool IsCrossScope, IReadOnlyList<string> TokenNames,
    IReadOnlyList<string> TargetTokenNames);
