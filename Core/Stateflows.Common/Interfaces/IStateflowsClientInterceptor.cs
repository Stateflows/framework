using System;
using System.Collections.Generic;
using System.Threading.Tasks;

#nullable enable

namespace Stateflows.Common
{
    /// <summary>Intercepts a Stateflows client's outbound dispatch and notification watches.</summary>
    /// <remarks>Client interception applies to behaviors obtained through the Stateflows behavior locator.</remarks>
    public interface IStateflowsClientInterceptor
    {
        /// <summary>Wraps dispatch of an event to its target behavior.</summary>
        /// <typeparam name="TEvent">The event payload type.</typeparam>
        /// <param name="targetBehaviorId">The intended recipient behavior.</param>
        /// <param name="event">The event payload.</param>
        /// <param name="headers">The event's mutable delivery headers.</param>
        /// <param name="next">Starts the remaining interceptors and dispatch, then completes without waiting for processing to finish; await it at most once to continue.</param>
        Task DispatchEventAsync<TEvent>(BehaviorId targetBehaviorId, TEvent @event,
            IDictionary<string, object> headers, Func<Task> next);

        /// <summary>Notifies the interceptor before a watch can deliver live or replayed notifications.</summary>
        /// <remarks>The same registration context is used for every delivery. A scoped interceptor can observe multiple watches.</remarks>
        void OnWatchRegistered(WatchRegistrationContext context) { }

        /// <summary>Wraps one matched notification callback. Call and await <paramref name="next"/> exactly once.</summary>
        /// <remarks>Callback completion is not a remote acknowledgement.</remarks>
        Task DeliverNotificationAsync<TNotification>(WatchRegistrationContext context, TNotification notification,
            IDictionary<string, object> headers, Func<Task> next) => next();
    }
}
