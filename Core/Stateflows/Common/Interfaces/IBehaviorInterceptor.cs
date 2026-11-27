using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Stateflows.Common.Context.Interfaces;

namespace Stateflows.Common
{
    /// <summary>Observes and controls behavior event processing, token output, notification publication, and request responses.</summary>
    public interface IBehaviorInterceptor
    {
        /// <summary>
        /// Wraps event processing for any behavior type.
        /// </summary>
        /// <remarks>
        /// Framework-wide registrations wrap behavior-type-wide registrations, which wrap local registrations.
        /// Each group runs in registration order. All callbacks use the same registration scopes.
        /// Call and await <paramref name="next"/> at most once,
        /// or return a status without calling it. Status replacement and explicit exception handling
        /// are allowed. Repeated or unfinished continuation calls are rejected.
        /// </remarks>
        /// <typeparam name="TEvent">The event payload type being processed.</typeparam>
        /// <param name="eventContext">The event and behavior execution context.</param>
        /// <param name="next">The continuation that processes the event.</param>
        /// <returns>The resulting event status.</returns>
        Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> eventContext, Func<Task<EventStatus>> next);

        /// <summary>Observes one token emitted by an action or reaching an activity's root output pin.</summary>
        /// <remarks>
        /// Called after an action completes or when an activity root output pin executes, before notifications are
        /// published. Activity pins may execute concurrently; callbacks can be repeated if execution is retried.
        /// Triggering event metadata is available on <paramref name="actionContext"/> when present.
        /// Exceptions enter normal execution error handling.
        /// </remarks>
        /// <typeparam name="TToken">The action token's declared type or the activity output pin's declared type.</typeparam>
        /// <param name="actionContext">The executing behavior's action context.</param>
        /// <param name="token">The output token.</param>
        /// <returns>A task that completes when observation has finished.</returns>
        Task TokenOutputAsync<TToken>(IBehaviorActionContext actionContext, TToken token);

        /// <summary>Observes publication of a notification by a behavior.</summary>
        /// <typeparam name="TNotification">The notification payload type.</typeparam>
        /// <param name="actionContext">The behavior action context for the publication.</param>
        /// <param name="notification">The published payload.</param>
        /// <param name="headers">The event headers applied to the notification.</param>
        /// <returns>A task that completes when observation has finished.</returns>
        Task NotificationPublishedAsync<TNotification>(IBehaviorActionContext actionContext, TNotification notification, IDictionary<string, object> headers);
        /// <summary>Observes completion of a request-response exchange.</summary>
        /// <typeparam name="TRequest">The request payload type.</typeparam>
        /// <typeparam name="TResponse">The response payload type.</typeparam>
        /// <param name="actionContext">The behavior action context for the response.</param>
        /// <param name="request">The original request payload.</param>
        /// <param name="response">The response payload.</param>
        /// <returns>A task that completes when observation has finished.</returns>
        Task RequestRespondedAsync<TRequest, TResponse>(IBehaviorActionContext actionContext, TRequest request, TResponse response)
            where TRequest : IRequest<TResponse>;
    }
}
