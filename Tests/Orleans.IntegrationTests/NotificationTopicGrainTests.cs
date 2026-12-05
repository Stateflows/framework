using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Orleans.Runtime;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Utilities;

namespace Orleans.IntegrationTests;

public sealed partial class BehaviorNotificationTests
{
    private static OrleansEventHolder WithTopic(OrleansEventHolder notification, string topic)
    {
        notification.Headers["x-stateflows-topic"] = StateflowsJsonConverter.SerializePolymorphicObject(topic);
        return notification;
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task TopicSubscriptionsReplayAndOverlapSurviveReactivation()
    {
        var calls = new NotificationDeliveryCallFilter();
        calls.ReturnStatuses[Event<CustomNotification>.Name] = EventStatus.Failed;
        var storage = new FaultingNotificationsStorage();
        using var host = CreateDeliveryScenarioHost(GetFreeTcpPorts(2), calls, Channel.CreateUnbounded<int>().Writer, storage);
        await host.StartAsync();
        try
        {
            var publisher = new BehaviorId(BehaviorType.StateMachine, "self-subscribing-machine", "topic-retention-publisher");
            var subscriber = new BehaviorId(BehaviorType.StateMachine, "self-subscribing-machine", "topic-retention-subscriber");
            var key = GetBehaviorGrainKey(subscriber);
            var grain = GetSubscriptions(host.Services, publisher);
            string[] names = [Event<CustomNotification>.Name];
            var foo = WithTopic(CreateNotification(new CustomNotification { Text = "foo" }, publisher, true, 0), "foo:42");
            var orders = WithTopic(CreateNotification(new CustomNotification { Text = "orders" }, publisher, true, 0), "orders:created");
            await grain.PublishAsync([foo, orders]);
            Assert.AreEqual(orders.Id, (await grain.GetNotificationsAsync(null, names)).Single().Id);

            await grain.AddTopicSubscriptionAsync(subscriber, names, "foo:*");
            await calls.ReadAttemptAsync(names[0], failed: false);
            Assert.AreEqual(foo.Id, (await grain.GetPendingDeliveriesAsync(key, 10)).Single().Notification.Id);
            await grain.AddTopicSubscriptionAsync(subscriber, names, "*");
            await grain.AddTopicSubscriptionAsync(subscriber, names, "foo:+");
            var pending = await grain.GetPendingDeliveriesAsync(key, 10);
            CollectionAssert.AreEquivalent(new[] { foo.Id, orders.Id }, pending.Select(p => p.Notification.Id).ToArray());
            await grain.RemoveSubscriptionAsync(subscriber, names);
            await grain.RemoveTopicSubscriptionAsync(subscriber, names, "foo:+");
            pending = await grain.GetPendingDeliveriesAsync(key, 10);
            Assert.AreEqual(foo.Id, pending.Single().Notification.Id);
            Assert.IsTrue(await grain.IsDeliveryPendingAsync(key, pending.Single().DeliveryId));

            var expiredOrders = WithTopic(CreateNotification(new CustomNotification { Text = "expired" }, publisher,
                true, 1, DateTime.UtcNow.AddSeconds(-2)), "orders:created");
            await grain.PublishAsync([expiredOrders]);
            Assert.AreEqual(foo.Id, (await grain.GetNotificationsAsync(null, names)).Single().Id,
                "Expired latest values must not resurrect older values for the same topic.");

            var management = host.Services.GetRequiredService<IGrainFactory>().GetGrain<IManagementGrain>(0);
            await management.ForceActivationCollection(TimeSpan.Zero);
            var replacement = WithTopic(CreateNotification(new CustomNotification { Text = "replacement" }, publisher, true, 0), "foo:42");
            await grain.PublishAsync([replacement]);
            pending = await grain.GetPendingDeliveriesAsync(key, 10);
            Assert.AreEqual(replacement.Id, pending.Single().Notification.Id);
            await grain.RemoveTopicSubscriptionAsync(subscriber, names, "foo:*");
            Assert.AreEqual(0, (await grain.GetPendingDeliveriesAsync(key, 10)).Length);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task TopicValidationIsAtomicAndLegacyStateMigrates()
    {
        var calls = new NotificationDeliveryCallFilter();
        calls.ReturnStatuses[Event<CustomNotification>.Name] = EventStatus.Failed;
        var storage = new FaultingNotificationsStorage();
        using var host = CreateDeliveryScenarioHost(GetFreeTcpPorts(2), calls, Channel.CreateUnbounded<int>().Writer, storage);
        await host.StartAsync();
        try
        {
            var publisher = new BehaviorId(BehaviorType.StateMachine, "self-subscribing-machine", "topic-migration-publisher");
            var subscriber = new BehaviorId(BehaviorType.StateMachine, "self-subscribing-machine", "topic-migration-subscriber");
            var grain = GetSubscriptions(host.Services, publisher);
            var key = GetBehaviorGrainKey(subscriber);
            string[] names = [Event<CustomNotification>.Name];
            await grain.AddSubscriptionAsync(subscriber, names);
            var old = WithTopic(CreateNotification(new CustomNotification { Text = "old" }, publisher, true, 0), "foo:42");
            await grain.PublishAsync([old]);
            await calls.ReadAttemptAsync(names[0], failed: false);

            var management = host.Services.GetRequiredService<IGrainFactory>().GetGrain<IManagementGrain>(0);
            await management.ForceActivationCollection(TimeSpan.Zero);
            storage.UpdateNotificationsState(publisher, state =>
            {
                state.Version = 1;
                state.Subscriptions[key] = [names[0]];
                state.PatternSubscriptions.Clear();
                state.LatestRetainedByTopic.Clear();
            });
            Assert.AreEqual(old.Id, (await grain.GetNotificationsAsync(null, names)).Single().Id);
            var migrated = storage.GetNotificationsState(publisher);
            Assert.AreEqual(NotificationsState.CurrentVersion, migrated.Version);
            Assert.AreEqual(0, migrated.Subscriptions.Count);
            Assert.IsTrue(migrated.PatternSubscriptions[names[0]]["*"].Contains(key));
            await grain.RemoveSubscriptionAsync(subscriber, names);
            await grain.AddTopicSubscriptionAsync(subscriber, names, "foo:*");
            Assert.AreEqual(old.Id, (await grain.GetPendingDeliveriesAsync(key, 10)).Single().Notification.Id);

            var valid = WithTopic(CreateNotification(new CustomNotification(), publisher, true, 0), "foo:new");
            var invalid = WithTopic(CreateNotification(new CustomNotification(), publisher, true, 0), "bad:*");
            await Assert.ThrowsAsync<ArgumentException>(() => grain.PublishAsync([valid, invalid]));
            await Assert.ThrowsAsync<ArgumentException>(() => grain.AddTopicSubscriptionAsync(subscriber, names, "foo:**"));
            Assert.AreEqual(old.Id, (await grain.GetNotificationsAsync(null, names)).Single().Id);
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
