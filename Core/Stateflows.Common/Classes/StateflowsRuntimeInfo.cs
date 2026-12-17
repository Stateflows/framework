using System;

namespace Stateflows.Common;

/// <summary>
/// Identifies a configured Stateflows runtime. Runtime registration adds this service automatically.
/// Inspect all registered instances when checking for conflicting runtimes.
/// </summary>
public sealed class StateflowsRuntimeInfo
{
    /// <summary>Creates a descriptor for the specified runtime.</summary>
    public StateflowsRuntimeInfo(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A Stateflows runtime name is required.", nameof(name));
        Name = name;
    }

    /// <summary>Gets the configured runtime name.</summary>
    public string Name { get; }
}
