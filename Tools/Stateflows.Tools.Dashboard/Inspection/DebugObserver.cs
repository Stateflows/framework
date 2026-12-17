using Microsoft.Extensions.Logging;
using Stateflows.Actions;
using Stateflows.Actions.Context.Interfaces;
using Stateflows.Activities;
using Stateflows.Activities.Context.Interfaces;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Context.Interfaces;
using Stateflows.Common.Interfaces;
using Stateflows.Entities;
using Stateflows.StateMachines;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.Tools.Dashboard.Inspection.Definitions;
using System.Diagnostics;

namespace Stateflows.Tools.Dashboard.Inspection;

internal sealed class DebugObserver(LiveDebugger debugger, DefinitionCatalog catalog, ITenantAccessor tenant,
    InspectionOptions options, TraceCollection collection, TraceEventCapture capture, ILogger<DebugObserver> logger) : BehaviorInterceptor
{
    private sealed record Attempt(string Tenant, InspectionScope Scope, Guid Id, Guid? EventId, string EventName,
        Guid? DashboardTraceId, long CollectionEpoch, BehaviorId? OwnerId, BehaviorId? ParentId)
    {
        internal volatile bool Active = true;
    }

    private static readonly AsyncLocal<Attempt?> current = new();
    private sealed class SpanFrame(Guid traceId, Guid spanId)
    {
        internal Guid TraceId { get; } = traceId;
        internal Guid SpanId { get; } = spanId;
        internal volatile bool Active = true;
    }

    private static readonly AsyncLocal<SpanFrame?> currentSpan = new();

    internal static Guid? SpanFor(Guid? traceId)
        => currentSpan.Value is { Active: true } span && span.TraceId == traceId ? span.SpanId : null;

    public override async Task<EventStatus> ProcessEventAsync<TEvent>(Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context,
        Func<Task<EventStatus>> next)
    {
        var previous = current.Value;
        var previousSpan = currentSpan.Value;
        current.Value = null;
        currentSpan.Value = null;
        Attempt? attempt = null;
        SpanFrame? executionSpan = null;
        try
        {
            var id = context.Behavior.Id;
            var collectionState = collection.State;
            if (context.Event is BehaviorInfoRequest or StateMachineInfoRequest or ActivityInfoRequest ||
                IsFieldRead(context.Event) || id.Type == BehaviorType.System
                || tenant.CurrentTenantId is not { Length: > 0 } tenantId ||
                (!collectionState.Enabled && !debugger.Interested(tenantId, id)))
                return await next();
            var persisted = context switch
            {
                IStateflowsContextProvider provider => provider.Context.Version,
                Stateflows.Common.Context.Classes.BaseContext common => common.Context.Version,
                _ => 0
            };
            if (!BehaviorVersionSelection.TrySelect(context.Headers, persisted, out var version)) return await next();
            if (version == 0)
            {
                version = catalog.Versions(id.Type, id.Name).DefaultIfEmpty().Max();
                if (version == 0) return await next();
            }
            var name = context.Event is null ? Event<TEvent>.Name : Event.GetName(context.Event);
            var traceId = TraceHeaderInterceptor.Read(context.Headers);
            BehaviorId? ownerId = context.TryGetOwnerBehaviorContext(out var owner) ? owner.Id : null;
            BehaviorId? parentId = context.TryGetParentBehaviorContext(out var parent) ? parent.Id : null;
            current.Value = attempt = new(tenantId, new(id.Type, id.Name, id.Instance, version), Guid.NewGuid(),
                context.EventId, name.Length <= 180 ? name : name[..180], traceId, collectionState.Epoch, ownerId, parentId);
            if (traceId is { } trace)
            {
                currentSpan.Value = executionSpan = new(trace, attempt.Id);
                collection.Append(new(trace, tenantId, DateTimeOffset.UtcNow, "execution.start", attempt.Id, id, version,
                    attempt.EventName, DeliveryId: TraceMetadata.GuidHeader(context.Headers, EventHeaderNames.DeliveryId),
                    Sender: TraceMetadata.BehaviorHeader(context.Headers, EventHeaderNames.SenderId),
                    Actor: TraceMetadata.StringHeader(context.Headers, TraceHeaders.ExternalActorId),
                    SpanId: attempt.Id, ParentSpanId: TraceHeaderInterceptor.ReadParent(context.Headers),
                    Data: collectionState.Enabled ? capture.Capture(context.Event, context.Headers) : null,
                    OwnerId: ownerId, ParentId: parentId), attempt.CollectionEpoch);
            }
            var action = catalog.Actions.Any(x => x.Type == id.Type && x.Name == id.Name && x.Version == version);
            var result = !action || context.Event is not (Initialize or Reset or Stateflows.Common.Finalize or Subscribe or Unsubscribe)
                ? await ObserveAsync(context.Behavior, action ? "action.invoke" : "event", null, next,
                    status => status == EventStatus.Failed ? "Failed" : "Succeeded")
                : await next();
            if (traceId is { } completedTrace)
                collection.Append(new(completedTrace, tenantId, DateTimeOffset.UtcNow, "execution.end", attempt.Id, id, version,
                    Outcome: result.ToString(), SpanId: attempt.Id, OwnerId: ownerId, ParentId: parentId), attempt.CollectionEpoch);
            if (result == EventStatus.Failed) debugger.EndAttempt(attempt.Tenant, attempt.Scope, attempt.Id, "execution failed");
            return result;
        }
        catch
        {
            if (attempt is not null)
            {
                if (attempt.DashboardTraceId is { } failedTrace)
                    collection.Append(new(failedTrace, attempt.Tenant, DateTimeOffset.UtcNow, "execution.end",
                        attempt.Id, attempt.Scope.ToId(), attempt.Scope.Version, Outcome: "Failed", SpanId: attempt.Id,
                        OwnerId: attempt.OwnerId, ParentId: attempt.ParentId), attempt.CollectionEpoch);
                debugger.EndAttempt(attempt.Tenant, attempt.Scope, attempt.Id, "execution failed");
            }
            throw;
        }
        finally
        {
            if (attempt is not null)
            {
                attempt.Active = false;
                debugger.EndAttempt(attempt.Tenant, attempt.Scope, attempt.Id);
            }
            if (executionSpan is not null) executionSpan.Active = false;
            currentSpan.Value = previousSpan;
            current.Value = previous;
        }
    }

    internal Task ObserveAsync(IBehaviorActionContext context, string name, string? element, Func<Task> next,
        (string Name, Type Type, object? Value)? field = null)
        => ObserveAsync(context.Behavior, name, element, next, field);

    internal Task<T> ObserveAsync<T>(IBehaviorActionContext context, string name, string? element, Func<Task<T>> next,
        Func<T, string>? outcome = null)
        => ObserveAsync(context.Behavior, name, element, next, outcome);

    internal async Task ObserveAsync(IBehaviorContext behavior, string name, string? element, Func<Task> next,
        (string Name, Type Type, object? Value)? field = null)
        => await ObserveAsync(behavior, name, element, async () => { await next(); return true; }, field: field);

    private async Task<T> ObserveAsync<T>(IBehaviorContext behavior, string name, string? element, Func<Task<T>> next,
        Func<T, string>? outcome = null, (string Name, Type Type, object? Value)? field = null)
    {
        if (current.Value is not { Active: true } attempt || attempt.Scope.ToId() != behavior.Id)
            return await next();

        var previousSpan = currentSpan.Value;
        SpanFrame? operationSpan = null;
        var started = Stopwatch.GetTimestamp();
        if (attempt.DashboardTraceId is { } traceId)
        {
            operationSpan = new(traceId, Guid.NewGuid());
            currentSpan.Value = operationSpan;
            collection.Append(new(traceId, attempt.Tenant, DateTimeOffset.UtcNow, "operation", attempt.Id,
                attempt.Scope.ToId(), attempt.Scope.Version, name, element, SpanId: operationSpan.SpanId,
                ParentSpanId: previousSpan is { Active: true } && previousSpan.TraceId == traceId
                    ? previousSpan.SpanId : attempt.Id, OwnerId: attempt.OwnerId, ParentId: attempt.ParentId), attempt.CollectionEpoch);
        }
        try
        {
            var trace = Activity.Current;
            await debugger.BoundaryAsync(attempt.Tenant, attempt.Scope,
                new(attempt.Id, attempt.EventId, attempt.EventName, name, element, trace?.TraceId.ToString(), trace?.SpanId.ToString()),
                () => SnapshotAsync(behavior, field));
            var result = await next();
            CompleteOperation(attempt, operationSpan, outcome?.Invoke(result) ?? "Succeeded", started);
            return result;
        }
        catch
        {
            CompleteOperation(attempt, operationSpan, "Failed", started);
            throw;
        }
        finally
        {
            if (operationSpan is not null) operationSpan.Active = false;
            currentSpan.Value = previousSpan;
        }
    }

    private void CompleteOperation(Attempt attempt, SpanFrame? operation, string outcome, long started)
    {
        if (operation is null) return;
        collection.Append(new(operation.TraceId, attempt.Tenant, DateTimeOffset.UtcNow, "operation.end", attempt.Id,
            attempt.Scope.ToId(), attempt.Scope.Version, Outcome: outcome, SpanId: operation.SpanId,
            DurationMilliseconds: Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            OwnerId: attempt.OwnerId, ParentId: attempt.ParentId), attempt.CollectionEpoch);
    }

    private static bool IsFieldRead<TEvent>(TEvent payload)
    {
        var type = payload?.GetType();
        return type?.IsGenericType == true && type.GetGenericTypeDefinition() == typeof(FieldStateRequest<>);
    }

    internal string? EntityMember(IBehaviorActionContext context, string kind, Func<EntityMember, bool> matches)
    {
        if (current.Value is not { Active: true } attempt || attempt.Scope.ToId() != context.Behavior.Id) return null;
        var members = catalog.Entities.Where(x => x.Name == attempt.Scope.Name && x.Version == attempt.Scope.Version)
            .SelectMany(x => x.Members).Where(x => x.Kind == kind && matches(x)).Take(2).ToArray();
        return members.Length == 1 ? members[0].Id : null;
    }

    private async Task<ValueSnapshot[]> SnapshotAsync(IBehaviorContext behavior, (string Name, Type Type, object? Value)? field)
    {
        var values = new List<ValueSnapshot>();
        foreach (var rule in options.Values.Where(rule => rule.Behavior == behavior.Id.BehaviorClass).Take(8))
        {
            if (rule.Read is { } read)
            {
                try { values.Add(await read(behavior.Values)); }
                catch (Exception error)
                {
                    logger.LogWarning("Inspection context snapshot unavailable ({ErrorType})", error.GetType().Name);
                    values.Add(new(rule.Name, "context", "unavailable", null));
                }
            }
            else if (field is { } request && request.Name == rule.Name && request.Type == rule.Type)
                values.Add(InspectionValueRule.Snapshot(rule.Name, "requested field write", request.Value));
        }
        return values.ToArray();
    }
}

internal sealed class ActionDebugObserver(DebugObserver observer) : ActionObserver
{
    public override Task OnActionInitializeAsync(IActionDelegateContext context, Func<Task> next)
        => observer.ObserveAsync(context.Behavior, "action.initialize", null, next);

    public override Task OnActionFinalizeAsync(IActionDelegateContext context, Func<Task> next)
        => observer.ObserveAsync(context.Behavior, "action.finalize", null, next);
}

internal sealed class MachineDebugObserver(DebugObserver observer) : StateMachineObserver
{
    public override Task<bool> OnTransitionGuardAsync<TEvent>(
        Stateflows.StateMachines.Context.Interfaces.ITransitionContext<TEvent> context, Func<Task<bool>> next)
        => observer.ObserveAsync(context, "transition.guard", context.Identifier, next, passed => passed ? "Passed" : "Rejected");

    public override Task OnTransitionEffectAsync<TEvent>(
        Stateflows.StateMachines.Context.Interfaces.ITransitionContext<TEvent> context, Func<Task> next)
        => observer.ObserveAsync(context, "transition.effect", context.Identifier, next);

    public override Task OnStateEntryAsync(IStateActionContext context, Func<Task> next)
        => ObserveAsync(context, "state.entry", next);
    public override Task OnStateExitAsync(IStateActionContext context, Func<Task> next)
        => ObserveAsync(context, "state.exit", next);

    public override Task OnActionAsync(IStateMachineActionObservationContext context, Func<Task> next)
    {
        var operation = context.Operation switch
        {
            StateMachineOperation.Entry => "state.entry.action",
            StateMachineOperation.Exit => "state.exit.action",
            _ => null
        };
        return operation is not null ? observer.ObserveAsync(context, operation, context.Identifier, next) : next();
    }

    public override Task OnHostedBehaviorInitializeAsync(IHostedBehaviorObservationContext context, Func<Task> next)
        => ObserveHostedBehaviorAsync(context, next);

    public override Task OnHostedBehaviorFinalizeAsync(IHostedBehaviorObservationContext context, Func<Task> next)
        => ObserveHostedBehaviorAsync(context, next);

    private Task ObserveHostedBehaviorAsync(IHostedBehaviorObservationContext context, Func<Task> next)
        => observer.ObserveAsync(context, "state.do", context.State.Identifier, next);

    private Task ObserveAsync(IStateActionContext context, string name, Func<Task> next)
        => observer.ObserveAsync(context, name, context.State.Identifier, next);
}

internal sealed class ActivityDebugObserver(DebugObserver observer) : ActivityObserver
{
    public override Task OnNodeExecuteAsync(IActivityNodeContext context, Func<Task> next)
        => observer.ObserveAsync(context, "node.execute", context.Node.Identifier, next);

    public override Task<IActivityAfterFlowContext> OnFlowActivateAsync(
        IActivityBeforeFlowContext context, Func<Task<IActivityAfterFlowContext>> next)
        => observer.ObserveAsync(context, "flow.activate", context.Identifier, next);

    public override Task<TOutput> OnFlowTransformAsync<TInput, TOutput>(
        ITransformationContext<TInput> context, Func<Task<TOutput>> next)
        => observer.ObserveAsync(context, "flow.transform", context.Identifier, next);

    public override Task<bool> OnFlowGuardAsync<TToken>(IGuardContext<TToken> context, Func<Task<bool>> next)
        => observer.ObserveAsync(context, "flow.guard", context.Identifier, next, passed => passed ? "Passed" : "Rejected");
}

internal sealed class EntityDebugObserver(DebugObserver observer) : IEntityObserver
{
    public Task OnMutationAsync<TTemplate, TMutation>(IMutationObservationContext<TTemplate, TMutation> context,
        Func<Task> next)
    {
        var name = context.MutationEvent is null ? Event<TMutation>.Name : Event.GetName(context.MutationEvent);
        return observer.ObserveAsync(context, "entity.mutation",
            observer.EntityMember(context, "mutation", member => member.EventNames?.Contains(name) == true), next);
    }

    public Task OnFieldSetAsync<TTemplate, TField>(IFieldSetObservationContext<TTemplate, TField> context, Func<Task> next)
        => observer.ObserveAsync(context, "entity.field",
            observer.EntityMember(context, "field", member => member.Name == context.FieldName),
            next, (context.FieldName, typeof(TField), context.Value));

    public Task OnComputedFieldAsync<TTemplate, TField>(IComputedFieldObservationContext<TTemplate> context,
        Func<Task<TField>> next) => next();

    public Task OnProjectionAsync<TTemplate, TProjection>(IProjectionObservationContext<TTemplate> context,
        Func<Task<TProjection>> next) => next();
}
