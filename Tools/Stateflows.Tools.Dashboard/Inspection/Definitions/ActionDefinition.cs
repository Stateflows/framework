namespace Stateflows.Tools.Dashboard.Inspection.Definitions;

public sealed class ActionDefinition(string name, int version)
{
    public string Name { get; } = name;
    public int Version { get; } = version;
    public string Type { get; init; } = BehaviorType.Action;
    public string? Implementation { get; set; }
    public bool Embedded { get; init; }
    public bool? Stateless { get; set; }
    public List<string> Inputs { get; } = [];
    public List<string> Outputs { get; } = [];
    public HashSet<string> Events { get; } = [];
}
