using System.Reflection;

#nullable enable

namespace Stateflows.Common;

/// <summary>Leaves serialized values unchanged. Register a custom obfuscator to apply a data policy.</summary>
public sealed class NoOpStateflowsObfuscator : IStateflowsObfuscator
{
    /// <inheritdoc />
    public object? Obfuscate(object? value, MemberInfo? member) => value;
}
