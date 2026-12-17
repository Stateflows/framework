using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common.Context;

namespace Stateflows.Common.Engine;

internal sealed class BehaviorObservation : IBehaviorDispatchObserver
{
    private sealed class Frame(BehaviorId source, IBehaviorObserver[] observers, StateflowsContext? state)
    {
        public readonly BehaviorId Source = source;
        public readonly IBehaviorObserver[] Observers = observers;
        public readonly StateflowsContext? State = state;
        public volatile bool Active = true;
    }

    private sealed class Operation(Guid id)
    {
        public readonly Guid Id = id;
        public volatile bool Active = true;
    }

    private sealed class DispatchMarker
    {
        public volatile bool Active = true;
    }

    private static readonly AsyncLocal<Frame?> Current = new();
    private static readonly AsyncLocal<Operation?> ParentOperation = new();
    private static readonly AsyncLocal<DispatchMarker?> SynchronousDispatch = new();

    public static IDisposable Enter(BehaviorId id, IServiceProvider services, StateflowsContext? state = null)
    {
        var previous = Current.Value;
        var previousOperation = ParentOperation.Value;
        var previousDispatch = SynchronousDispatch.Value;
        var frame = new Frame(id, id.Type == BehaviorType.System ? [] : services.GetServices<IBehaviorObserver>().ToArray(), state);
        Current.Value = frame;
        ParentOperation.Value = null;
        SynchronousDispatch.Value = null;
        var ambient = BehaviorDispatchAmbient.Enter(services.GetRequiredService<IBehaviorDispatchObserver>(), id);
        return new Scope(() =>
        {
            frame.Active = false;
            ambient.Dispose();
            Current.Value = previous;
            ParentOperation.Value = previousOperation;
            SynchronousDispatch.Value = previousDispatch;
        });
    }

    private static Frame? Active => Current.Value is { Active: true } frame ? frame : null;

    public Task<SendResult> SendAsync(BehaviorId target, EventHolder envelope, Func<Task<SendResult>> next)
    {
        var frame = Active;
        TrackEmbedded(frame, target, envelope);
        if (target.Type == BehaviorType.System || frame == null || SynchronousDispatch.Value is { Active: true }) return next();
        var context = new BehaviorCallContext(frame.Source, target, envelope, CurrentOperationId);
        return ObserverPipeline.RunAsync(frame.Observers, next, (observer, inner) => observer.OnSendAsync(context, inner));
    }

    public Task<RequestResult<TResponse>> RequestAsync<TResponse>(BehaviorId target, EventHolder envelope, Func<Task<RequestResult<TResponse>>> next)
    {
        var frame = Active;
        TrackEmbedded(frame, target, envelope);
        if (target.Type == BehaviorType.System || frame == null) return next();
        var context = new BehaviorCallContext(frame.Source, target, envelope, CurrentOperationId);
        return ObserverPipeline.RunAsync(frame.Observers, next, (observer, inner) => observer.OnRequestAsync(context, inner));
    }

    public static async Task<TResult> EntityAsync<TResult>(BehaviorId? owner, BehaviorId? target,
        string entityName, EntityOperationKind kind, object? request,
        string? definitionElementId, Func<Task<TResult>> next)
    {
        var frame = Active;
        if (frame == null) return await next();
        var context = new EntityOperationContext(Guid.NewGuid(), frame.Source, owner, target, entityName, kind, request, definitionElementId);
        return await ObserverPipeline.RunAsync(frame.Observers, async () =>
        {
            var previous = ParentOperation.Value;
            var operation = new Operation(context.OperationId);
            ParentOperation.Value = operation;
            try { return await next(); }
            finally { operation.Active = false; ParentOperation.Value = previous; }
        }, (observer, inner) => observer.OnEntityOperationAsync(context, inner));
    }

    public static void Dispatch(BehaviorId target, EventHolder envelope, System.Action next)
        => Dispatch(target, envelope, context => { next(); context.Dispatched = true; });

    public static void Dispatch(BehaviorId target, EventHolder envelope, System.Action<BehaviorCallContext> next)
    {
        var frame = Active;
        TrackEmbedded(frame, target, envelope);
        if (target.Type == BehaviorType.System || frame == null)
        {
            next(new BehaviorCallContext(default, target, envelope, null));
            return;
        }

        var deliveryId = Guid.NewGuid();
        var observedEnvelope = envelope.CopyForDispatch();
        observedEnvelope.Headers[EventHeaderNames.DeliveryId] = deliveryId;
        observedEnvelope.Headers[EventHeaderNames.SenderId] = frame.Source;
        var context = new BehaviorCallContext(frame.Source, target, observedEnvelope, CurrentOperationId);
        RunSync(frame.Observers, () =>
        {
            var previous = SynchronousDispatch.Value;
            var marker = new DispatchMarker();
            SynchronousDispatch.Value = marker;
            try
            {
                using var dispatch = BehaviorDispatchAmbient.ObserveDispatch(envelope, deliveryId);
                next(context);
            }
            finally { marker.Active = false; SynchronousDispatch.Value = previous; }
        }, (observer, inner) => observer.OnDispatch(context, inner));
    }

    private static void TrackEmbedded(Frame? frame, BehaviorId target, EventHolder envelope)
    {
        if (frame?.State == null || target == frame.Source)
            return;
        var embedding = EventHeaderValues.Get<BehaviorEmbedding>(envelope.Headers, EventHeaderNames.BehaviorEmbedding);
        if (embedding?.ParentId != frame.Source)
            return;
        lock (frame.State.OwnedBehaviors)
            if (!frame.State.OwnedBehaviors.Contains(target))
                frame.State.OwnedBehaviors.Add(target);
    }

    private static Guid? CurrentOperationId
        => ParentOperation.Value is { Active: true } operation ? operation.Id : null;

    private static void RunSync(IReadOnlyList<IBehaviorObserver> observers, System.Action next, System.Action<IBehaviorObserver, System.Action> observe)
    {
        for (var i = observers.Count - 1; i >= 0; i--)
        {
            var observer = observers[i];
            var inner = next;
            next = () =>
            {
                var count = 0;
                ExceptionDispatchInfo? failure = null;
                observe(observer, () =>
                {
                    if (Interlocked.Increment(ref count) != 1)
                        throw new InvalidOperationException("Observer invoked its continuation more than once.");
                    try { inner(); }
                    catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); throw; }
                });
                if (count != 1) throw new InvalidOperationException("Observer did not invoke its continuation exactly once.");
                failure?.Throw();
            };
        }
        next();
    }

    private sealed class Scope(System.Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
