using System.Reflection;

#nullable enable

namespace Stateflows.Common;

/// <summary>Replaces values in obfuscated JSON output without modifying their source objects.</summary>
public interface IStateflowsObfuscator
{
    /// <summary>Returns the value to serialize; member metadata is absent for roots and collection entries.</summary>
    object? Obfuscate(object? value, MemberInfo? member);
}
