using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Engine;
using Stateflows.Common.Utilities;
using Stateflows.Interfaces;

namespace Stateflows;

public class GrainSubscriber(
    IClusterClient client,
    IStateflowsTenantProvider tenantProvider,
    IStateflowsInterceptor stateflowsInterceptor,
    IServiceProvider serviceProvider
) : IStateflowsSubscriber
{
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
        
        var orleansEventHolders = await Task.WhenAll(events
            .Select(async n =>
            {
                var notificationHeaders = headers?.ToDictionary() ?? new Dictionary<string, object>();
                var notification = n.ToEventHolder(notificationHeaders, publisherBehaviorId);

                ValidateTopic(notification.Headers);
                using var context = new BehaviorActionContext(senderContext, serviceProvider);

                await stateflowsInterceptor.NotificationPublishedAsync(context, n, notification.Headers);

                ValidateTopic(notification.Headers);
                notification.SentAt = DateTime.Now;
                notification.Retained = EventHeaderValues.IsEnabled(notification.Headers, EventHeaderNames.Retain);
                notification.TimeToLive = EventHeaderValues.GetInt32(notification.Headers, EventHeaderNames.TimeToLive);

                return (OrleansEventHolder)notification;
            })
            .ToArray()
        );
        
        var notificationsGrain = GetSubscriptionsGrain(publisherBehaviorId);
        var openGroups = orleansEventHolders.GroupBy(n => n.Name)
            .Select(g => (Grain: GetSubscriptionsGrain(OpenNotificationRelay.GetId(g.Key)), Events: g.ToArray()))
            .ToArray();
        async Task PublishAsync()
        {
            try
            {
                var branches = new List<Task> { notificationsGrain.PublishAsync(orleansEventHolders) };
                branches.AddRange(openGroups.Select(g => g.Grain.PublishAsync(g.Events)));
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
        => SubscribeAsync(subscriberBehaviorId, OpenNotificationRelay.GetId(notificationName), notificationName, topicPattern);

    public Task UnsubscribeAsync(BehaviorId subscriberBehaviorId, string notificationName, string topicPattern = "*")
        => UnsubscribeAsync(subscriberBehaviorId, OpenNotificationRelay.GetId(notificationName), notificationName, topicPattern);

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