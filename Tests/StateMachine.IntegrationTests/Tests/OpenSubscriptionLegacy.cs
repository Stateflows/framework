using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Payloads;
using Stateflows.Actions;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class OpenSubscriptionLegacy : StateflowsTestClass
{
    public sealed record Emit(string Topic, string Value, bool Retained, int Ttl = 0, Guid? Id = null);
    [GlobalPublish]
    public sealed record Notice(string Value);
    public sealed record LocalNotice(string Value);
    public sealed record EmitOptionalGlobal(bool Attributed, bool? Flag);
    public sealed record EmitPayloads;
    public sealed record EmitFromEmbeddedAction;

    private readonly ConcurrentQueue<string> received = new();
    private readonly ConcurrentQueue<EventHolder> deliveries = new();
    private int failSubscription;
    private int failReset;

    private sealed class Capture(ConcurrentQueue<EventHolder> deliveries, Func<bool> failSubscription, Func<bool> failReset) : IStateflowsExecutionInterceptor
    {
        public bool BeforeExecute(BehaviorId behaviorId, EventHolder holder)
        {
            if (behaviorId.Name == "open-test-receiver" && holder.BoxedPayload is Notice or LocalNotice)
                deliveries.Enqueue(StateflowsJsonConverter.Clone(holder));
            return true;
        }

        public void AfterExecute(BehaviorId behaviorId, EventHolder holder)
        {
            if (behaviorId.Name == "open-test-publisher" &&
                ((holder.BoxedPayload is Subscribe && failSubscription()) ||
                 (holder.BoxedPayload is Stateflows.Common.Reset && failReset())))
                throw new InvalidOperationException("Test turn failure.");
        }
    }

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
    {
        builder.ServiceCollection.AddSingleton<IStateflowsExecutionInterceptor>(new Capture(deliveries,
            () => Interlocked.Exchange(ref failSubscription, 0) != 0,
            () => Interlocked.Exchange(ref failReset, 0) != 0));
        builder.AddPayloads(payloads => payloads
            .AddPayload("open-first", _ => { })
            .AddPayload("open-second", _ => { }))
          .AddStateMachines(machines => machines
            .AddStateMachine("open-test-publisher", machine => machine
                .AddInitialState("active", state => state
                    .AddInternalTransition<EmitOptionalGlobal>(transition => transition.AddEffect(context =>
                    {
                        var headers = new Dictionary<string, object>
                        {
                            [EventHeaderNames.Topic] = "orders:created",
                            [EventHeaderNames.Retain] = true
                        };
                        if (context.Event.Flag is { } flag)
                            headers[EventHeaderNames.GlobalPublish] = flag;
                        if (context.Event.Attributed)
                            context.Behavior.Publish(new Notice("opt-in"), headers);
                        else
                            context.Behavior.Publish(new LocalNotice("opt-in"), headers);
                        return Task.CompletedTask;
                    }))
                    .AddInternalTransition<Emit>(transition => transition.AddEffect(context =>
                    {
                        var headers = new Dictionary<string, object>
                        {
                            [EventHeaderNames.Topic] = context.Event.Topic,
                            [EventHeaderNames.Retain] = context.Event.Retained,
                            [EventHeaderNames.TimeToLive] = context.Event.Ttl
                        };
                        if (context.Event.Id is { } id)
                            headers[EventHeaderNames.EventId] = id;
                        context.Behavior.Publish(new Notice(context.Event.Value), headers);
                        return Task.CompletedTask;
                    }))
                    .AddInternalTransition<EmitPayloads>(transition => transition.AddEffect(context =>
                    {
                        var factory = ServiceProvider.GetRequiredService<IPayloadFactory>();
                        context.Behavior.PublishRange(new[]
                        {
                            factory.Create("open-first", _ => { }),
                            factory.Create("open-second", _ => { })
                        }, new Dictionary<string, object> { [EventHeaderNames.GlobalPublish] = true });
                        return Task.CompletedTask;
                    }))
                    .AddInternalTransition<EmitFromEmbeddedAction>(transition => transition.AddEffectAction(context =>
                    {
                        if (context.TryGetParentBehaviorContext(out var parent))
                            parent.PublishRetained(new Notice("parent"),
                                new Dictionary<string, object> { [EventHeaderNames.Topic] = "foo:42" });
                        if (context.TryGetOwnerBehaviorContext(out var owner))
                            owner.PublishRetained(new Notice("owner"),
                                new Dictionary<string, object> { [EventHeaderNames.Topic] = "orders:created" });
                        return Task.CompletedTask;
                    }))))
            .AddStateMachine("open-test-receiver", machine => machine
                .AddInitialState("active", state => state
                    .AddInternalTransition<LocalNotice>(transition => transition.AddEffect(context =>
                    {
                        received.Enqueue(context.Event.Value);
                        return Task.CompletedTask;
                    }))
                    .AddInternalTransition<Notice>(transition => transition.AddEffect(context =>
                    {
                        received.Enqueue(context.Event.Value);
                        return Task.CompletedTask;
                    }))
                    .AddInternalPayloadTransition(["open-first", "open-second"], transition => transition.AddEffect(context =>
                    {
                        received.Enqueue($"{context.Behavior.Id.Instance}:{context.Event.Name}");
                        return Task.CompletedTask;
                    })))))
          .AddActions(actions => actions.AddAction("open-test-stateless", context =>
          {
              context.Behavior.PublishRetained(new Notice("stateless"),
                  new Dictionary<string, object> { [EventHeaderNames.Topic] = "actions:run" });
              return Task.CompletedTask;
          }, action => action.SetIsStateless(true)));
    }

    private IStateflowsSubscriber Subscriber()
    {
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        return ServiceProvider.GetRequiredService<IStateflowsSubscriber>();
    }

    private async Task WaitForCount(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (received.Count < count && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.AreEqual(count, received.Count);
    }

    [TestMethod]
    public async Task InvalidGlobalPublishHeaderFailsBeforeDelivery()
    {
        var publisherId = new StateMachineId("open-test-publisher", "invalid-global");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Subscriber().PublishRangeAsync(
            publisherId, [new LocalNotice("invalid")], new StateflowsContext(publisherId),
            new Dictionary<string, object> { [EventHeaderNames.GlobalPublish] = "true" }));
        Assert.AreEqual(0, received.Count);
    }

    [TestMethod]
    [DataRow(false, null, false)]
    [DataRow(false, true, true)]
    [DataRow(true, null, true)]
    [DataRow(true, false, false)]
    public async Task GlobalPublicationIsOptInForDeliveryAndRetention(bool attributed, bool? flag, bool enabled)
    {
        var publisherId = new StateMachineId("open-test-publisher", "opt-in");
        var specificId = new StateMachineId("open-test-receiver", "specific");
        var openId = new StateMachineId("open-test-receiver", "open");
        var lateId = new StateMachineId("open-test-receiver", "late");
        var specificLateId = new StateMachineId("open-test-receiver", "specific-late");
        foreach (var id in new[] { publisherId, specificId, openId, lateId, specificLateId })
        {
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(id, out var behavior));
            using (behavior)
                await behavior.SendAsync(new Initialize());
        }
        var name = attributed ? Event<Notice>.Name : Event<LocalNotice>.Name;
        var subscriber = Subscriber();
        await subscriber.SubscribeAsync(specificId, publisherId, name, "orders:*");
        await subscriber.SubscribeAsync(openId, name, "orders:*");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        using (publisher)
            Assert.AreEqual(EventStatus.Consumed,
                (await publisher.SendAsync(new EmitOptionalGlobal(attributed, flag))).Status);
        var count = enabled ? 2 : 1;
        await WaitForCount(count);
        await Task.Delay(150);
        Assert.AreEqual(count, deliveries.Count);
        Assert.AreEqual(enabled, deliveries.Any(d =>
            EventHeaderValues.IsEnabled(d.Headers, EventHeaderNames.GlobalPublish)));
        await subscriber.SubscribeAsync(lateId, name, "orders:*");
        if (enabled)
            await WaitForCount(count + 1);
        else
            await Task.Delay(150);
        Assert.AreEqual(enabled ? count + 1 : count, received.Count);
        await subscriber.SubscribeAsync(specificLateId, publisherId, name, "orders:*");
        await WaitForCount(count + (enabled ? 2 : 1));
    }

    [TestMethod]
    public void OldWildcardMembershipMigratesAndRemainsIndependent()
    {
        var old = new BehaviorId(BehaviorType.StateMachine, "receiver", "old");
        var narrow = new BehaviorId(BehaviorType.StateMachine, "receiver", "narrow");
        var context = new StateflowsContext
        {
            Subscribers = new Dictionary<string, List<BehaviorId>> { ["notice"] = [old] }
        };
        context.AddSubscribers(narrow, ["notice"], "orders:*");
        context = StateflowsJsonConverter.Clone(context);
        CollectionAssert.AreEquivalent(new[] { old, narrow }, context.GetSubscribers("notice", "orders:new"));
        context.RemoveSubscribers(old, ["notice"]);
        CollectionAssert.AreEquivalent(new[] { narrow }, context.GetSubscribers("notice", "orders:new"));
        Assert.AreEqual(0, context.GetSubscribers("notice", "other").Length);
    }

    [TestMethod]
    public async Task PatternsAreIndependentAndDeduplicateOverlappingRoutes()
    {
        var publisherId = new StateMachineId("open-test-publisher", "p");
        var receiverId = new StateMachineId("open-test-receiver", "r");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(receiverId, out var receiver));
        using (publisher)
        using (receiver)
        {
            await publisher.SendAsync(new Initialize());
            await receiver.SendAsync(new Initialize());
            var subscriber = Subscriber();
            await subscriber.SubscribeAsync<Notice>(receiverId, "orders:*");
            await subscriber.SubscribeAsync<Notice>(receiverId, publisherId, "orders:+");
            await publisher.SendAsync(new Emit("orders:created", "first", false));
            await WaitForCount(1);
            await Task.Delay(150);
            Assert.AreEqual(1, received.Count);
            await subscriber.UnsubscribeAsync<Notice>(receiverId, "orders:*");
            await publisher.SendAsync(new Emit("orders:paid", "second", false));
            await WaitForCount(2);
            await subscriber.UnsubscribeAsync<Notice>(receiverId, publisherId, "orders:+");
            await publisher.SendAsync(new Emit("orders:done", "third", false));
            await Task.Delay(150);
            Assert.AreEqual(2, received.Count);
        }
    }

    [TestMethod]
    public async Task RetainedReplayFindsLatestMatchingTopicInBothDomains()
    {
        var publisherId = new StateMachineId("open-test-publisher", "retained");
        var openReceiver = new StateMachineId("open-test-receiver", "open");
        var specificReceiver = new StateMachineId("open-test-receiver", "specific");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(openReceiver, out var first));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(specificReceiver, out var second));
        using (publisher)
        using (first)
        using (second)
        {
            await publisher.SendAsync(new Initialize());
            await first.SendAsync(new Initialize());
            await second.SendAsync(new Initialize());
            await publisher.SendAsync(new Emit("foo:42", "foo", true));
            await publisher.SendAsync(new Emit("orders:created", "orders", true));
            var subscriber = Subscriber();
            await subscriber.SubscribeAsync<Notice>(openReceiver, "foo:+");
            await subscriber.SubscribeAsync<Notice>(specificReceiver, publisherId, "foo:+");
            await WaitForCount(2);
            CollectionAssert.AreEquivalent(new[] { "foo", "foo" }, received.ToArray());
            await subscriber.SubscribeAsync<Notice>(openReceiver, "foo:+");
            await subscriber.SubscribeAsync<Notice>(specificReceiver, publisherId, "foo:+");
            await Task.Delay(150);
            Assert.AreEqual(2, deliveries.Count);
        }
    }

    [TestMethod]
    public async Task MixedPayloadBatchRoutesEachNameToItsOwnRelay()
    {
        var publisherId = new StateMachineId("open-test-publisher", "payloads");
        var firstId = new StateMachineId("open-test-receiver", "first-payload");
        var secondId = new StateMachineId("open-test-receiver", "second-payload");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(firstId, out var first));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(secondId, out var second));
        using (publisher)
        using (first)
        using (second)
        {
            await publisher.SendAsync(new Initialize());
            await first.SendAsync(new Initialize());
            await second.SendAsync(new Initialize());
            var subscriber = Subscriber();
            await subscriber.SubscribeAsync(firstId, "open-first");
            await subscriber.SubscribeAsync(secondId, "open-second");
            await publisher.SendAsync(new EmitPayloads());
            await WaitForCount(2);
            CollectionAssert.AreEquivalent(new[] { "first-payload:open-first", "second-payload:open-second" }, received.ToArray());
        }
    }

    [TestMethod]
    public async Task OpenDeliveryPreservesOriginalEnvelope()
    {
        var publisherId = new StateMachineId("open-test-publisher", "envelope");
        var receiverId = new StateMachineId("open-test-receiver", "envelope");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(receiverId, out var receiver));
        using (publisher)
        using (receiver)
        {
            await publisher.SendAsync(new Initialize());
            await receiver.SendAsync(new Initialize());
            await Subscriber().SubscribeAsync<Notice>(receiverId, "orders:*");
            var id = Guid.NewGuid();
            await publisher.SendAsync(new Emit("orders:new", "metadata", false, 60, id));
            await WaitForCount(1);
            Assert.IsTrue(deliveries.TryDequeue(out var envelope));
            Assert.AreEqual(id, envelope.Id);
            Assert.AreEqual(publisherId.BehaviorId, envelope.SenderId!.Value);
            Assert.AreEqual(60, envelope.TimeToLive);
            Assert.AreNotEqual(default, envelope.SentAt);
            Assert.AreEqual("orders:new", envelope.Headers[EventHeaderNames.Topic]);
        }
    }

    [TestMethod]
    public async Task InvalidPatternsAndTopicsAreRejectedAtBothBoundaries()
    {
        var publisherId = new StateMachineId("open-test-publisher", "invalid-topic");
        var receiverId = new StateMachineId("open-test-receiver", "invalid-topic");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        using (publisher)
        {
            Assert.AreEqual(EventStatus.Initialized, (await publisher.SendAsync(new Initialize())).Status);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                Subscriber().SubscribeAsync<Notice>(receiverId, publisherId.BehaviorId, "orders:**"));
            Assert.AreEqual(EventStatus.Failed, (await publisher.SendAsync(new Subscribe
            {
                BehaviorId = receiverId,
                NotificationNames = [Event<Notice>.Name],
                TopicPattern = "orders:**"
            })).Status);
            Assert.AreEqual(EventStatus.Failed, (await publisher.SendAsync(new Emit("bad:*", "bad", false))).Status);
            Assert.AreEqual(EventStatus.Failed, (await publisher.SendAsync(new Emit(null!, "bad", false))).Status);
        }
    }

    [TestMethod]
        public async Task StatelessActionDirectSubscriptionsAndReplayAreDurable()
        {
            var actionId = new ActionId("open-test-stateless", "publisher");
            var firstId = new StateMachineId("open-test-receiver", "stateless-first");
            var secondId = new StateMachineId("open-test-receiver", "stateless-second");
            Assert.IsTrue(ActionLocator.TryLocateAction(actionId, out var action));
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(firstId, out var first));
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(secondId, out var second));
            using (action)
            using (first)
            using (second)
            {
                await first.SendAsync(new Initialize());
                await second.SendAsync(new Initialize());
                var name = Event<Notice>.Name;
                Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(new Subscribe
                {
                    BehaviorId = firstId,
                    NotificationNames = [name],
                    TopicPattern = "actions:*"
                })).Status);
                Assert.AreEqual(EventStatus.Consumed, (await action.ExecuteAsync()).Status);
                await WaitForCount(1);
                await Subscriber().SubscribeAsync<Notice>(secondId, actionId, "actions:*");
                await WaitForCount(2);
                Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(new Unsubscribe
                {
                    BehaviorId = firstId,
                    NotificationNames = [name],
                    TopicPattern = "actions:*"
                })).Status);
                Assert.AreEqual(EventStatus.Consumed, (await action.ExecuteAsync()).Status);
                await WaitForCount(3);
                await Task.Delay(150);
                Assert.AreEqual(3, received.Count);
                Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(new Stateflows.Common.Reset { Mode = ResetMode.KeepSubscriptions })).Status);
                await action.ExecuteAsync();
                await WaitForCount(4);
                Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(new Stateflows.Common.Reset { Mode = ResetMode.Full })).Status);
                await action.ExecuteAsync();
                await Task.Delay(150);
                Assert.AreEqual(4, received.Count);
            }
        }

        [TestMethod]
        public async Task EmbeddedActionPublishesUnderParentAndOwnerIdentity()
        {
            var parentId = new StateMachineId("open-test-publisher", "parent-owner");
            var receiverId = new StateMachineId("open-test-receiver", "parent-owner");
            var lateId = new StateMachineId("open-test-receiver", "parent-owner-late");
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(parentId, out var parent));
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(receiverId, out var receiver));
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(lateId, out var late));
            using (parent)
            using (receiver)
            using (late)
            {
                await parent.SendAsync(new Initialize());
                await receiver.SendAsync(new Initialize());
                await late.SendAsync(new Initialize());
                await Subscriber().SubscribeAsync<Notice>(receiverId, parentId.BehaviorId);
                await parent.SendAsync(new EmitFromEmbeddedAction());
                await WaitForCount(2);
                CollectionAssert.AreEquivalent(new[] { "parent", "owner" }, received.ToArray());
                Assert.IsTrue(deliveries.All(holder => holder.SenderId == parentId.BehaviorId));
                await Subscriber().SubscribeAsync<Notice>(lateId, parentId.BehaviorId, "foo:+");
                await WaitForCount(3);
                Assert.AreEqual(2, received.Count(value => value == "parent"));
            }
        }

        [TestMethod]
        public async Task FullResetRemovesPublisherMembershipWhilePartialResetKeepsIt()
        {
            var publisherId = new StateMachineId("open-test-publisher", "reset");
            var receiverId = new StateMachineId("open-test-receiver", "reset");
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(receiverId, out var receiver));
            using (publisher)
            using (receiver)
            {
                await publisher.SendAsync(new Initialize());
                await receiver.SendAsync(new Initialize());
                await Subscriber().SubscribeAsync<Notice>(receiverId, publisherId.BehaviorId);
                Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new Stateflows.Common.Reset { Mode = ResetMode.KeepSubscriptions })).Status);
                await publisher.SendAsync(new Initialize());
                await publisher.SendAsync(new Emit("orders:new", "kept", false));
                await WaitForCount(1);
                Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new Stateflows.Common.Reset { Mode = ResetMode.Full })).Status);
                await publisher.SendAsync(new Initialize());
                await publisher.SendAsync(new Emit("orders:new", "removed", false));
                await Task.Delay(150);
                Assert.AreEqual(1, received.Count);
                await Subscriber().SubscribeAsync<Notice>(receiverId, publisherId.BehaviorId);
                await publisher.SendAsync(new Emit("orders:new", "forced", false),
                    new Dictionary<string, object> { [EventHeaderNames.ForcedReset] = true });
                await Task.Delay(150);
                Assert.AreEqual(1, received.Count);
            }
        }

        [TestMethod]
        public async Task EmptyNotificationNamesAreRejectedInBothDomains()
        {
            var subscriber = Subscriber();
            var receiver = new StateMachineId("open-test-receiver", "invalid");
            var publisher = new StateMachineId("open-test-publisher", "invalid");
            await Assert.ThrowsAsync<ArgumentException>(() => subscriber.SubscribeAsync(receiver, "  "));
            await Assert.ThrowsAsync<ArgumentException>(() => subscriber.SubscribeAsync(receiver.BehaviorId, publisher.BehaviorId, "  "));
        }

        [TestMethod]
        public async Task FailedStatefulSubscriptionAndResetDoNotCommitMembershipChanges()
        {
            var publisherId = new StateMachineId("open-test-publisher", "failed-turns");
            var receiverId = new StateMachineId("open-test-receiver", "failed-turns");
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
            Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(receiverId, out var receiver));
            using (publisher)
            using (receiver)
            {
                await publisher.SendAsync(new Initialize());
                await receiver.SendAsync(new Initialize());
                var subscriber = Subscriber();
                failSubscription = 1;
                await Assert.ThrowsAsync<InvalidOperationException>(() => subscriber.SubscribeAsync<Notice>(receiverId, publisherId.BehaviorId));
                await publisher.SendAsync(new Emit("orders:new", "not-subscribed", false));
                await Task.Delay(150);
                Assert.AreEqual(0, received.Count);
                await subscriber.SubscribeAsync<Notice>(receiverId, publisherId.BehaviorId);
                failReset = 1;
                Assert.AreEqual(EventStatus.Failed, (await publisher.SendAsync(new Stateflows.Common.Reset())).Status);
                await publisher.SendAsync(new Emit("orders:new", "still-subscribed", false));
                await WaitForCount(1);
            }
        }

    [TestMethod]
    public async Task FailedStatefulResetKeepsPerTopicRetention()
    {
        var publisherId = new StateMachineId("open-test-publisher", "failed-reset-retention");
        var receiverId = new StateMachineId("open-test-receiver", "failed-reset-retention");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(receiverId, out var receiver));
        using (publisher)
        using (receiver)
        {
            await publisher.SendAsync(new Initialize());
            await receiver.SendAsync(new Initialize());
            await publisher.SendAsync(new Emit("foo:42", "foo", true));
            await publisher.SendAsync(new Emit("orders:new", "orders", true));
            failReset = 1;
            Assert.AreEqual(EventStatus.Failed, (await publisher.SendAsync(new Stateflows.Common.Reset())).Status);
            await Subscriber().SubscribeAsync<Notice>(receiverId, publisherId.BehaviorId, "foo:+");
            await WaitForCount(1);
            Assert.AreEqual("foo", received.Single());
        }
    }
}
