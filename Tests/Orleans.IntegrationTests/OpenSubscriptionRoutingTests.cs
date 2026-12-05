using Microsoft.Extensions.DependencyInjection;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Interfaces;

namespace Orleans.IntegrationTests;

public sealed partial class BehaviorNotificationTests
{
    [TestMethod]
    public async Task OpenAndPublisherSubscriptionsPreserveOneNotificationIdentity()
    {
        var calls = new NotificationDeliveryCallFilter();
        using var host = CreateHost(GetFreeTcpPorts(2), calls);
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var subscriber = scope.ServiceProvider.GetRequiredService<IStateflowsSubscriber>();
            var publisher = CreatePublisherId("open-overlap-publisher");
            var target = CreateSubscriberId("open-overlap-target");
            await subscriber.SubscribeAsync<CustomNotification>(target, publisher, "orders:*");
            await subscriber.SubscribeAsync<CustomNotification>(target, "orders:*");

            var headers = new Dictionary<string, object>
            {
                [EventHeaderNames.Topic] = "orders:created",
                [EventHeaderNames.TimeToLive] = 60
            };
            await subscriber.PublishRangeAsync(publisher,
                [new CustomNotification { Text = "created" }],
                new StateflowsContext(publisher), headers);

            var first = await calls.ReadAttemptAsync(Event<CustomNotification>.Name, failed: false);
            var second = await calls.ReadAttemptAsync(Event<CustomNotification>.Name, failed: false);
            Assert.AreEqual(first.NotificationId, second.NotificationId);
            Assert.AreEqual(1, new[] { first.Status, second.Status }.Count(s => s == EventStatus.Duplicated));
            await calls.ReadConfirmationAsync(GetBehaviorGrainKey(target));
            await calls.ReadConfirmationAsync(GetBehaviorGrainKey(target));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task OpenRetainedReplaySelectsLatestMatchingTopicAcrossPublishers()
    {
        var calls = new NotificationDeliveryCallFilter();
        using var host = CreateHost(GetFreeTcpPorts(2), calls);
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var subscriber = scope.ServiceProvider.GetRequiredService<IStateflowsSubscriber>();
            var publisherA = CreatePublisherId("open-retained-a");
            var publisherB = CreatePublisherId("open-retained-b");

            await subscriber.PublishRangeAsync(publisherA,
                [new CustomNotification { Text = "foo" }],
                new StateflowsContext(publisherA), new Dictionary<string, object>
                {
                    [EventHeaderNames.Topic] = "foo:42",
                    [EventHeaderNames.Retain] = true
                });
            await subscriber.PublishRangeAsync(publisherB,
                [new CustomNotification { Text = "orders" }],
                new StateflowsContext(publisherB), new Dictionary<string, object>
                {
                    [EventHeaderNames.Topic] = "orders:created",
                    [EventHeaderNames.Retain] = true
                });

            var relay = GetSubscriptions(host.Services, OpenNotificationRelay.GetId(Event<CustomNotification>.Name));
            var latest = await relay.GetNotificationsAsync(null, [Event<CustomNotification>.Name]);
            Assert.AreEqual(1, latest.Length);

            var target = CreateSubscriberId("open-retained-target");
            await subscriber.SubscribeAsync<CustomNotification>(target, "foo:+");
            var replay = await calls.ReadAttemptAsync(Event<CustomNotification>.Name, failed: false);
            Assert.AreNotEqual(latest[0].Id, replay.NotificationId);
            await calls.ReadConfirmationAsync(GetBehaviorGrainKey(target));
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
