using System;
using System.Threading;

namespace Stateflows.Common.Engine;

/// <summary>Infrastructure for associating framework handles with the current source execution.</summary>
internal static class BehaviorDispatchAmbient
{
    private sealed class Suppression { public volatile bool Active = true; }
    private static readonly AsyncLocal<IBehaviorDispatchObserver> observer = new();
    private static readonly AsyncLocal<Suppression> suppression = new();
    private sealed class SourceFrame(BehaviorId? id)
    {
        internal readonly BehaviorId? Id = id;
        internal volatile bool Active = true;
    }
    private static readonly AsyncLocal<SourceFrame> source = new();
    private sealed class ObservedDispatch(EventHolder envelope, Guid deliveryId)
    {
        internal readonly EventHolder Envelope = envelope;
        internal readonly Guid DeliveryId = deliveryId;
        internal volatile bool Active = true;
    }
    private static readonly AsyncLocal<ObservedDispatch> observedDispatch = new();

    /// <summary>Gets the active execution's dispatch bridge, unless an enclosing handle already observes this call.</summary>
    internal static IBehaviorDispatchObserver Current => suppression.Value is { Active: true } ? null : observer.Value;
    internal static BehaviorId? Sender => source.Value is { Active: true } frame ? frame.Id : null;
    internal static Guid? GetObservedDeliveryId(EventHolder envelope)
        => observedDispatch.Value is { Active: true } dispatch && ReferenceEquals(dispatch.Envelope, envelope) ? dispatch.DeliveryId : null;

    internal static IDisposable ObserveDispatch(EventHolder envelope, Guid deliveryId)
    {
        var previous = observedDispatch.Value;
        var dispatch = new ObservedDispatch(envelope, deliveryId);
        observedDispatch.Value = dispatch;
        return new Scope(() => { dispatch.Active = false; observedDispatch.Value = previous; });
    }

    /// <summary>Enters a source execution, restoring the preceding execution on disposal.</summary>
    internal static IDisposable Enter(IBehaviorDispatchObserver value, BehaviorId? id)
    {
        var old = observer.Value;
        var oldSuppression = suppression.Value;
        var oldSource = source.Value;
        var frame = new SourceFrame(id);
        source.Value = frame;
        observer.Value = value;
        suppression.Value = null;
        return new Scope(() =>
        {
            frame.Active = false;
            source.Value = oldSource;
            observer.Value = old;
            suppression.Value = oldSuppression;
        });
    }

    /// <summary>Suppresses duplicate instrumentation while an outer handle starts the same dispatch.</summary>
    internal static IDisposable Suppress()
    {
        var old = suppression.Value;
        var marker = new Suppression();
        suppression.Value = marker;
        return new Scope(() => { marker.Active = false; suppression.Value = old; });
    }

    private sealed class Scope(System.Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
