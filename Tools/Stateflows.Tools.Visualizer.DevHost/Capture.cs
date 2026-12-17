using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.StateMachines;
using Stateflows.Tools.Dashboard.Inspection.Definitions;
using System.Collections;

namespace Stateflows.Tools.Visualizer.DevHost;

public sealed record Observation(
    long Sequence, Guid InvocationId, DateTimeOffset At, string Family, string Name, int Version,
    string Instance, Guid? EventId, string ExecutionMode, string ElementId,
    string Operation, string Stage, string? Status, int? TokenCount, int? RequiredTokens,
    string? ExceptionType, PayloadTokenSnapshot[]? PayloadTokens, int? ActionIndex, string? ActionId);

public sealed record PayloadTokenSnapshot(string Name, IReadOnlyDictionary<string, object?> Fields);

public sealed class Capture(DefinitionCatalog catalog, DebugSession debugger)
{
    private const int Capacity = 4096;
    private readonly object gate = new();
    private readonly Queue<Observation> records = new();
    private long sequence;

    public void Add(IBehaviorActionContext context, string? elementId, string operation, Guid invocation,
        string stage, string? status = null, int? tokens = null, int? required = null, Exception? exception = null,
        PayloadTokenSnapshot[]? payloadTokens = null, int? actionIndex = null, string? actionId = null)
    {
        if (elementId is null)
            throw new InvalidOperationException($"The execution provider did not expose an identity for {operation}.");
        if (context is not IStateflowsContextProvider provider)
            throw new InvalidOperationException("The execution provider did not expose the selected definition version.");
        var id = context.Behavior.Id;
        var version = provider.Context.Version == 0 ? catalog.Version(id.Type, id.Name) : provider.Context.Version;
        lock (gate)
        {
            records.Enqueue(new Observation(++sequence, invocation, DateTimeOffset.UtcNow,
                id.Type == BehaviorType.StateMachine ? "stateMachine" : "activity",
                id.Name, version, id.Instance, context.ExecutionTriggerId, context.ExecutionMode.ToString(),
                elementId, operation, stage, status, tokens, required, exception?.GetType().FullName, payloadTokens,
                actionIndex, actionId));
            if (records.Count > Capacity) records.Dequeue();
        }
    }

    public CaptureBatch Read(long after)
    {
        lock (gate)
            return new CaptureBatch(sequence, records.TryPeek(out var oldest) ? oldest.Sequence : sequence,
                records.Where(record => record.Sequence > after).ToArray());
    }

    public async Task ObserveAsync(IBehaviorActionContext context, string? elementId, string operation,
        Func<Task> next, string? completedStatus = null, int? actionIndex = null, string? actionId = null)
    {
        var invocation = Guid.NewGuid();
        if (elementId is not null) await debugger.BeforeAsync(context, elementId, operation, actionIndex);
        Add(context, elementId, operation, invocation, "started", "running", actionIndex: actionIndex, actionId: actionId);
        try
        {
            await next();
            Add(context, elementId, operation, invocation, "completed", completedStatus ?? "executed",
                actionIndex: actionIndex, actionId: actionId);
        }
        catch (Exception exception)
        {
            Add(context, elementId, operation, invocation, "failed", "failed", exception: exception,
                actionIndex: actionIndex, actionId: actionId);
            throw;
        }
    }

    public Task ObserveStateActionAsync(IStateMachineActionObservationContext context, Func<Task> next)
    {
        if (context.Operation == StateMachineOperation.Effect) return next();
        if (context is not IStateflowsContextProvider provider)
            throw new InvalidOperationException("The execution provider did not expose the selected definition version.");
        var id = context.Behavior.Id;
        var version = provider.Context.Version == 0 ? catalog.Version(id.Type, id.Name) : provider.Context.Version;
        var machine = catalog.Machines.Single(model => model.Name == id.Name && model.Version == version);
        var state = machine.States.SingleOrDefault(item => item.Id == context.OwnerId);
        if (state is null) return next();
        var (operation, actions) = context.Operation switch
        {
            StateMachineOperation.Initialize => ("state.initialize", state.InitializeActionIds),
            StateMachineOperation.Finalize => ("state.finalize", state.FinalizeActionIds),
            StateMachineOperation.Entry => ("state.entry", state.EntryActionIds),
            StateMachineOperation.Exit => ("state.exit", state.ExitActionIds),
            _ => throw new InvalidOperationException($"Unexpected state action kind {context.Operation}.")
        };
        var index = actions.ToList().IndexOf(context.Identifier);
        if (index < 0)
            throw new InvalidOperationException($"Unknown state action '{context.Identifier}' in {id.Name} v{version}.");
        return ObserveAsync(context, context.OwnerId, operation, next, actionIndex: index, actionId: context.Identifier);
    }

    public async Task<T> ObserveAsync<T>(IBehaviorActionContext context, string? elementId, string operation,
        Func<Task<T>> next, Func<T, string> status, Func<T, int?>? tokens = null, int? required = null,
        Func<IReadOnlyList<PayloadTokenSnapshot>>? payloadTokens = null,
        Func<T, IReadOnlyList<PayloadTokenSnapshot>>? completedPayloadTokens = null)
    {
        var invocation = Guid.NewGuid();
        if (elementId is not null) await debugger.BeforeAsync(context, elementId, operation);
        Add(context, elementId, operation, invocation, "started", "running",
            payloadTokens: payloadTokens?.Invoke().ToArray());
        try
        {
            var result = await next();
            var capturedPayloads = (payloadTokens?.Invoke() ?? [])
                .Concat(completedPayloadTokens?.Invoke(result) ?? [])
                .ToArray();
            Add(context, elementId, operation, invocation, "completed", status(result), tokens?.Invoke(result), required,
                payloadTokens: capturedPayloads.Length == 0 ? null : capturedPayloads);
            return result;
        }
        catch (Exception exception)
        {
            Add(context, elementId, operation, invocation, "failed", "failed", exception: exception,
                payloadTokens: payloadTokens?.Invoke().ToArray());
            throw;
        }
    }

    public static IReadOnlyList<PayloadTokenSnapshot> SnapshotPayloadTokens(IEnumerable<object?> values)
        => values.OfType<Payload>().Select(payload => new PayloadTokenSnapshot(payload.Name,
            payload.Fields.ToDictionary(field => field.Key, field => SnapshotValue(field.Value), StringComparer.Ordinal)))
            .ToArray();

    private static object? SnapshotValue(object? value)
        => value switch
        {
            PayloadValue payloadValue => payloadValue.Fields.ToDictionary(
                field => field.Key, field => SnapshotValue(field.Value), StringComparer.Ordinal),
            IDictionary dictionary => dictionary.Keys.Cast<object>().ToDictionary(
                key => key.ToString()!, key => SnapshotValue(dictionary[key]), StringComparer.Ordinal),
            IEnumerable enumerable when value is not string => enumerable.Cast<object?>().Select(SnapshotValue).ToArray(),
            _ => value
        };
}

public sealed record CaptureBatch(long Latest, long Oldest, Observation[] Records);
