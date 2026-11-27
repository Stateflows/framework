using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Subscription
{
    internal class StateflowsSubscriber(
        IBehaviorLocator behaviorLocator,
        INotificationsHub notificationsHub,
        CommonInterceptor commonInterceptor,
        IServiceProvider serviceProvider,
        IServiceScopeFactory scopeFactory,
        ILogger<StateflowsSubscriber> logger
    ) : IStateflowsSubscriber
    {
        public async Task PublishRangeAsync<TNotification>(BehaviorId publisherBehaviorId, IEnumerable<TNotification> notificationEvents, StateflowsContext senderContext,
            IDictionary<string, object>? headers = null)
        {
            foreach (var notificationEvent in notificationEvents)
            {
                var notificationHeaders = headers?.ToDictionary() ?? [];
                var eventHolder = notificationEvent.ToEventHolder(notificationHeaders, publisherBehaviorId);
                notificationHeaders = eventHolder.Headers;

                eventHolder.SentAt = DateTime.Now;
                eventHolder.TimeToLive = EventHeaderValues.GetInt32(notificationHeaders, EventHeaderNames.TimeToLive);
                eventHolder.Retained = EventHeaderValues.IsEnabled(notificationHeaders, EventHeaderNames.Retain);

                using var context = new BehaviorActionContext(senderContext, serviceProvider);

                await commonInterceptor.NotificationPublishedAsync(senderContext, context, notificationEvent, notificationHeaders);

                var snapshot = StateflowsJsonConverter.Clone(eventHolder);
                var subscribers = senderContext.Subscribers.TryGetValue(Event<TNotification>.Name, out var behaviorIds)
                    ? behaviorIds.ToArray()
                    : [];
                async Task DispatchAsync()
                {
                    // Delivery is queued, not awaited: a subscriber may send an event back to its publisher.
                    foreach (var id in subscribers)
                    {
                        _ = DeliverAsync(id, snapshot);
                    }
                    await notificationsHub.PublishAsync(snapshot);
                }

                if (!PublicationScope.TryDispatch(DispatchAsync))
                    await DispatchAsync();
            }
        }

        private async Task DeliverAsync<TNotification>(BehaviorId id, EventHolder<TNotification> notification)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
                if (locator.TryLocateBehavior(id, out var behavior))
                {
                    using (behavior)
                        await behavior.SendAsync(notification.Payload, notification.Headers);
                }
                else
                {
                    logger.LogWarning("Cannot deliver notification {NotificationName} to behavior {BehaviorId}.", notification.Name, id);
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to deliver notification {NotificationName} to behavior {BehaviorId}.", notification.Name, id);
            }
        }

        public Task SubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId)
        {
            var request = new Subscribe() { BehaviorId = subscriberBehaviorId };

            request.NotificationNames.Add(typeof(TNotification).GetEventName());

            return behaviorLocator.TryLocateBehavior(
                subscribedBehaviorId,
                out var behavior
            )
                ? behavior.SendAsync(request)
                : Task.FromResult(
                    new SendResult(EventStatus.Undelivered, new EventValidation(true))
                );
        }

        public Task UnsubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId)
        {
            var request = new Unsubscribe() { BehaviorId = subscriberBehaviorId };

            request.NotificationNames.Add(typeof(TNotification).GetEventName());

            return behaviorLocator.TryLocateBehavior(
                subscribedBehaviorId,
                out var behavior
            )
                ? behavior.SendAsync(request)
                : Task.FromResult(
                    new SendResult(EventStatus.Undelivered, new EventValidation(true))
                );
        }
    }
}
