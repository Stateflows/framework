using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Engine;
using Stateflows.Common.Utilities;
using Stateflows.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Systems.Events;

namespace Stateflows;

public class GrainSubscriber(
    IClusterClient client,
    IStateflowsTenantProvider tenantProvider,
    IStateflowsInterceptor stateflowsInterceptor,
    IServiceProvider serviceProvider
) : IStateflowsSubscriber
{
    private readonly IServiceScopeFactory scopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();
    private ISubscriptionsGrain GetSubscriptionsGrain(BehaviorId behaviorId)
    {
        var id = StateflowsGrainKeys.ForBehavior(tenantProvider.GetCurrentTenantId(), behaviorId);
        return client.GetGrain<ISubscriptionsGrain>(id);
    }

    public async Task PublishRangeAsync<TNotification>(BehaviorId publisherBehaviorId, IEnumerable<TNotification> notificationEvents,
        StateflowsContext senderContext, IDictionary<string, object>? headers = null)
    {
        var events = notificationEvents.ToArray();
        if (events.Length == 0)
        {
            return;
        }
        
        var preparedNotifications = await Task.WhenAll(events
            .Select(async n =>
            {
                var notificationHeaders = headers?.ToDictionary() ?? new Dictionary<string, object>();
                var notification = n.ToEventHolder(notificationHeaders, publisherBehaviorId);

                ValidateTopic(notification.Headers);
                using var context = new BehaviorActionContext(senderContext, serviceProvider);

                await stateflowsInterceptor.NotificationPublishedAsync(context, n, notification.Headers);

                ValidateTopic(notification.Headers);
                notification.SentAt = DateTime.Now;
                var globalPublish = EventHeaderValues.IsEnabled(notification.Headers, EventHeaderNames.GlobalPublish);
                notification.Retained = EventHeaderValues.IsEnabled(notification.Headers, EventHeaderNames.Retain);
                notification.TimeToLive = EventHeaderValues.GetInt32(notification.Headers, EventHeaderNames.TimeToLive);

                return (Notification: (OrleansEventHolder)notification, GlobalPublish: globalPublish);
            })
            .ToArray()
        );
        var orleansEventHolders = preparedNotifications.Select(n => n.Notification).ToArray();
        
        var notificationsGrain = GetSubscriptionsGrain(publisherBehaviorId);
        var openGroups = preparedNotifications
            .Where(n => n.GlobalPublish)
            .GroupBy(n => n.Notification.Name)
            .Select(g => (Id: OpenNotificationRelay.GetId(g.Key), Events: g.Select(n => (EventHolder)n.Notification).ToArray()))
            .ToArray();
        async Task PublishAsync()
        {
            try
            {
                var branches = new List<Task> { notificationsGrain.PublishAsync(orleansEventHolders) };
                branches.AddRange(openGroups.Select(g => SendOpenAsync(g.Id,
                    new DispatchNotifications { Notifications = g.Events })));
                await Task.WhenAll(branches);
            }
            catch
            {
                StateflowsOrleansDiagnostics.PublicationFailed("publish");
                throw;
            }
        }
        if (!PublicationScope.TryDispatch(PublishAsync))
            await PublishAsync();
    }

    private static void ValidateTopic(IDictionary<string, object> headers)
    {
        if (!headers.TryGetValue(EventHeaderNames.Topic, out var value))
            return;
        if (value is not string topic)
            throw new ArgumentException("The notification topic header must be a string.", nameof(headers));
        NotificationTopics.ValidateTopic(topic);
    }

    public Task SubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, string topicPattern = "*")
        => SubscribeAsync(subscriberBehaviorId, Event<TNotification>.Name, topicPattern);

    public Task UnsubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, string topicPattern = "*")
        => UnsubscribeAsync(subscriberBehaviorId, Event<TNotification>.Name, topicPattern);

    public Task SubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string topicPattern = "*")
        => SubscribeAsync(subscriberBehaviorId, subscribedBehaviorId, Event<TNotification>.Name, topicPattern);

    public Task UnsubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string topicPattern = "*")
        => UnsubscribeAsync(subscriberBehaviorId, subscribedBehaviorId, Event<TNotification>.Name, topicPattern);

    public Task SubscribeAsync(BehaviorId subscriberBehaviorId, string notificationName, string topicPattern = "*")
        => SendOpenAsync(OpenNotificationRelay.GetId(notificationName), new Subscribe
        {
            BehaviorId = subscriberBehaviorId,
            NotificationNames = [notificationName],
            TopicPattern = topicPattern
        });

    public Task UnsubscribeAsync(BehaviorId subscriberBehaviorId, string notificationName, string topicPattern = "*")
        => SendOpenAsync(OpenNotificationRelay.GetId(notificationName), new Unsubscribe
        {
            BehaviorId = subscriberBehaviorId,
            NotificationNames = [notificationName],
            TopicPattern = topicPattern
        });

    private async Task SendOpenAsync(BehaviorId id, object request)
    {
        if (request is Subscribe subscribe)
            NotificationTopics.ValidatePattern(subscribe.TopicPattern);
        else if (request is Unsubscribe unsubscribe)
            NotificationTopics.ValidatePattern(unsubscribe.TopicPattern);
        await using var scope = scopeFactory.CreateAsyncScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        if (!locator.TryLocateBehavior(id, out var behavior))
            throw new InvalidOperationException($"Cannot locate open notification dispatcher {id}.");
        using (behavior)
        {
            var result = await behavior.SendAsync(request);
            if (result.Status != EventStatus.Consumed)
                throw new InvalidOperationException($"Request to open notification dispatcher {id} returned {result.Status}.");
        }
    }

    public Task SubscribeAsync(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string notificationName, string topicPattern = "*")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(notificationName);
        NotificationTopics.ValidatePattern(topicPattern);
        return GetSubscriptionsGrain(subscribedBehaviorId)
            .AddTopicSubscriptionAsync(subscriberBehaviorId, [notificationName], topicPattern);
    }

    public Task UnsubscribeAsync(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string notificationName, string topicPattern = "*")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(notificationName);
        NotificationTopics.ValidatePattern(topicPattern);
        return GetSubscriptionsGrain(subscribedBehaviorId)
            .RemoveTopicSubscriptionAsync(subscriberBehaviorId, [notificationName], topicPattern);
    }
}