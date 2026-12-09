using System.Threading.Tasks;

namespace Stateflows.Common
{
    /// <summary>Creates and removes durable notification subscriptions on behalf of a behavior context.</summary>
    /// <typeparam name="TReturn">The context type returned by related messaging operations.</typeparam>
    public interface ISubscriptions<TReturn>
    {
        /// <summary>
        /// Subscribes for notifications from given behavior (by sending <see cref="Subscribe"/> to it).<br/>
        /// Subscription is durable over time and can be removed with the matching unsubscribe operation.
        /// </summary>
        /// <typeparam name="TNotification">Subscribed notification type</typeparam>
        /// <param name="behaviorId">Identifier of a behavior being subscribed to</param>
        /// <param name="topicPattern">Topic pattern to match.</param>
        /// <returns>A task that completes when the durable subscription request has been sent.</returns>
        Task SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern = "*");

        /// <summary>
        /// Unsubscribes for notifications from given behavior (by sending <see cref="Unsubscribe"/> to it).
        /// </summary>
        /// <typeparam name="TNotification">Unsubscribed notification type</typeparam>
        /// <param name="behaviorId">Identifier of a behavior being unsubscribed to</param>
        /// <param name="topicPattern">Topic pattern to remove.</param>
        /// <returns>A task that completes when the unsubscribe request has been sent.</returns>
        Task UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern = "*");

        /// <summary>Subscribes to a notification type from any publisher in the current tenant.</summary>
        Task SubscribeAsync<TNotification>(string topicPattern = "*");

        /// <summary>Removes an open subscription to a notification type.</summary>
        Task UnsubscribeAsync<TNotification>(string topicPattern = "*");

        /// <summary>Subscribes to a named payload notification from a specific publisher.</summary>
        Task SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern = "*");

        /// <summary>Removes a named payload subscription from a specific publisher.</summary>
        Task UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern = "*");

        /// <summary>Subscribes to a named payload notification from any publisher in the current tenant.</summary>
        Task SubscribeAsync(string notificationName, string topicPattern = "*");

        /// <summary>Removes an open named payload subscription.</summary>
        Task UnsubscribeAsync(string notificationName, string topicPattern = "*");
    }
}