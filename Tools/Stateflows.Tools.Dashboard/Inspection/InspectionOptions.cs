using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Entities;
using System.Security.Claims;

namespace Stateflows.Tools.Dashboard.Inspection;

/// <summary>Host policy for the optional inspection dashboard.</summary>
public sealed class InspectionOptions
{
    internal const string DefaultReadPolicy = "Stateflows.Inspection.Read";
    internal const string DefaultLivePolicy = "Stateflows.Inspection.Live";
    public string ReadPolicy { get; init; } = DefaultReadPolicy;
    public string LivePolicy { get; init; } = DefaultLivePolicy;
    public bool EnableLiveDebugging { get; init; }
    /// <summary>Propagates dashboard trace headers without recording executions or payloads.</summary>
    public bool EnableTraceHeaders { get; init; }
    /// <summary>Enables trace collection including obfuscated event data; collection starts paused.</summary>
    public bool EnableTraceCollection { get; init; }
    /// <summary>Maximum number of entries retained by the default in-memory store.</summary>
    public int TraceEntryLimit { get; init; } = 50000;
    public Func<ClaimsPrincipal, string, BehaviorId, bool> CanInspect { get; init; } = (_, _, _) => false;
    public Func<ClaimsPrincipal, string, BehaviorId, bool> CanReadValues { get; init; } = (_, _, _) => false;
    public IReadOnlyList<InspectionValueRule> Values { get; init; } = [];
}

/// <summary>Opts one registered behavior and typed scalar key or field into pause snapshots.</summary>
public sealed class InspectionValueRule
{
    private InspectionValueRule(BehaviorClass behavior, string name, Type type, Func<IContextValues, Task<ValueSnapshot>>? read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 120 || (type != typeof(string) && type != typeof(bool) && type != typeof(int)
            && type != typeof(long) && type != typeof(decimal) && type != typeof(Guid)))
            throw new ArgumentException("Use a short value name and a supported scalar type.");
        Behavior = behavior;
        Name = name;
        Type = type;
        Read = read;
    }

    internal BehaviorClass Behavior { get; }
    internal string Name { get; }
    internal Type Type { get; }
    internal Func<IContextValues, Task<ValueSnapshot>>? Read { get; }
    internal Func<IBehavior, IDictionary<string, object>, Task<ValueSnapshot>>? ReadField { get; private init; }

    public static InspectionValueRule Context<T>(BehaviorClass behavior, string key) =>
        new(behavior, key, typeof(T), async values =>
        {
            var (found, value) = await values.TryGetAsync<T>(key);
            return found ? Snapshot(key, "context", value) : new(key, "context", "unavailable", null);
        });

    public static InspectionValueRule RequestedField<T>(BehaviorClass behavior, string field)
        => new(behavior, field, typeof(T), null);

    /// <summary>Opts a persisted scalar into authorized current-state reads and requested-write snapshots.</summary>
    public static InspectionValueRule EntityField<T>(BehaviorClass behavior, string field)
        => new(behavior, field, typeof(T), null)
        {
            ReadField = async (entity, headers) =>
            {
                var result = await entity.RequestAsync(new FieldStateRequest<T> { Name = field }, headers);
                return result.Response is { } response ? Snapshot(field, "entity field read", response.Value)
                    : new(field, "entity field read", "unavailable", null);
            }
        };

    internal static ValueSnapshot Snapshot(string name, string source, object? value)
        => value is string text && text.Length > 256
            ? new(name, source, "truncated", text[..256]) : new(name, source, "available", value);
}

internal sealed record InspectionScope(string Type, string Name, string Instance, int Version)
{
    public BehaviorId ToId() => new(Type, Name, Instance);
}

internal sealed record Target(string Operation, string? ElementId);
internal sealed record Breakpoint(InspectionScope Scope, string Operation, string? ElementId);
internal sealed record BreakpointChange(string Operation, string? ElementId, bool Enabled);
internal sealed record ValueSnapshot(string Name, string Source, string Status, object? Value);
internal sealed record DebugOperation(Guid AttemptId, Guid? EventId, string? EventName, string Name, string? ElementId,
    string? TraceId, string? SpanId);
internal sealed record Pause(Guid Id, DateTimeOffset ExpiresAt, DebugOperation Operation, ValueSnapshot[] Values);
internal sealed record LiveView(Guid Id, Pause? Pause, DateTimeOffset ExpiresAt, string Status, string? Reason, Target[] Breakpoints);
