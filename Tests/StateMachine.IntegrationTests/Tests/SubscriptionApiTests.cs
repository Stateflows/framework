using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Interfaces;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public class SubscriptionApiTests
{
    [TestMethod]
    public void PublishBuilderCreatesExpectedHeadersAndHonorsOverrides()
    {
        var id = Guid.NewGuid();
        var headers = PublishBuilder.BuildHeaders(builder =>
            builder.WithEventId(id).WithTimeToLive().Retain().PublishGlobally().WithTopic("orders"), null);
        Assert.AreEqual(id, headers[EventHeaderNames.EventId]);
        Assert.AreEqual(60, headers[EventHeaderNames.TimeToLive]);
        Assert.AreEqual(true, headers[EventHeaderNames.Retain]);
        Assert.AreEqual(true, headers[EventHeaderNames.GlobalPublish]);
        Assert.AreEqual("orders", headers[EventHeaderNames.Topic]);

        var overrides = new Dictionary<string, object> { [EventHeaderNames.TimeToLive] = 7 };
        var overridden = PublishBuilder.BuildHeaders(builder => builder.WithTimeToLive(20), overrides);
        Assert.AreEqual(7, overridden[EventHeaderNames.TimeToLive]);
        Assert.AreEqual(1, overrides.Count);
        Assert.AreEqual(7, overrides[EventHeaderNames.TimeToLive]);
        Assert.ThrowsExactly<ArgumentNullException>(() => PublishBuilder.BuildHeaders(null!, null));
    }

    [TestMethod]
    public void ChangesToCapturedBuilderDoNotChangeBuiltHeaders()
    {
        IPublishBuilder? captured = null;
        var headers = PublishBuilder.BuildHeaders(builder =>
        {
            captured = builder;
            builder.WithTopic("original");
        }, null);
        captured!.WithTopic("changed");
        Assert.AreEqual("original", headers[EventHeaderNames.Topic]);
    }

    [TestMethod]
    public async Task OverloadsSelectSpecificPublisherForEveryBehaviorIdType()
    {
        var recorder = new SubscriptionRecorder();
        ISubscriptions<object> subscriptions = recorder;
        var stateMachine = new StateMachineId("machine", "instance");
        var activity = new ActivityId("activity", "instance");
        var action = new ActionId("action", "instance");
        var entity = new EntityId("entity", "instance");
        BehaviorId behavior = stateMachine;

        await subscriptions.SubscribeAsync<int>(behavior);
        await subscriptions.SubscribeAsync<int>(stateMachine);
        await subscriptions.SubscribeAsync<int>(activity);
        await subscriptions.SubscribeAsync<int>(action);
        await subscriptions.SubscribeAsync<int>(entity);
        await subscriptions.UnsubscribeAsync<int>(behavior);
        await subscriptions.UnsubscribeAsync<int>(stateMachine);
        await subscriptions.UnsubscribeAsync<int>(activity);
        await subscriptions.UnsubscribeAsync<int>(action);
        await subscriptions.UnsubscribeAsync<int>(entity);
        await subscriptions.SubscribeAsync(behavior, "payload");
        await subscriptions.SubscribeAsync(stateMachine, "payload");
        await subscriptions.SubscribeAsync(activity, "payload");
        await subscriptions.SubscribeAsync(action, "payload");
        await subscriptions.SubscribeAsync(entity, "payload");
        await subscriptions.UnsubscribeAsync(behavior, "payload");
        await subscriptions.UnsubscribeAsync(stateMachine, "payload");
        await subscriptions.UnsubscribeAsync(activity, "payload");
        await subscriptions.UnsubscribeAsync(action, "payload");
        await subscriptions.UnsubscribeAsync(entity, "payload");

        Assert.AreEqual(20, recorder.Calls.Count);
        BehaviorId[] publishers = [behavior, stateMachine, activity, action, entity];
        for (var i = 0; i < recorder.Calls.Count; i++)
        {
            Assert.AreEqual((BehaviorId?)publishers[i % publishers.Length], recorder.Calls[i].Publisher);
            Assert.AreEqual("*", recorder.Calls[i].Pattern);
        }
    }

    [TestMethod]
    public async Task InternalOverloadsSelectSpecificPublisherForTypedIds()
    {
        var recorder = new SubscriberRecorder();
        IStateflowsSubscriber subscriber = recorder;
        BehaviorId receiver = new StateMachineId("receiver", "instance");
        var publisher = new ActivityId("activity", "instance");

        await subscriber.SubscribeAsync<int>(receiver, publisher);
        await subscriber.UnsubscribeAsync<int>(receiver, publisher);
        await subscriber.SubscribeAsync(receiver, publisher, "payload");
        await subscriber.UnsubscribeAsync(receiver, publisher, "payload");
        await subscriber.SubscribeAsync<int>(receiver);
        await subscriber.UnsubscribeAsync<int>(receiver, topicPattern: "orders:*");
        await subscriber.SubscribeAsync(receiver, notificationName: "payload");
        await subscriber.UnsubscribeAsync(receiver, notificationName: "payload", topicPattern: "orders:*");

        Assert.AreEqual(8, recorder.Publishers.Count);
        for (var i = 0; i < 4; i++)
            Assert.AreEqual((BehaviorId?)(BehaviorId)publisher, recorder.Publishers[i]);
        for (var i = 4; i < 8; i++)
            Assert.IsNull(recorder.Publishers[i]);
    }

    [TestMethod]
    public async Task OpenAndNamedArgumentsSelectMatchingOverloads()
    {
        var recorder = new SubscriptionRecorder();
        ISubscriptions<object> subscriptions = recorder;
        BehaviorId publisher = new StateMachineId("machine", "instance");

        await subscriptions.SubscribeAsync<int>();
        await subscriptions.UnsubscribeAsync<int>(topicPattern: "orders:*");
        await subscriptions.SubscribeAsync(notificationName: "payload");
        await subscriptions.UnsubscribeAsync(notificationName: "payload", topicPattern: "orders:*");
        await subscriptions.SubscribeAsync<int>(behaviorId: publisher, topicPattern: "orders:*");
        await subscriptions.UnsubscribeAsync<int>(behaviorId: publisher);
        await subscriptions.SubscribeAsync(behaviorId: publisher, notificationName: "payload", topicPattern: "orders:*");
        await subscriptions.UnsubscribeAsync(behaviorId: publisher, notificationName: "payload");

        Assert.AreEqual(8, recorder.Calls.Count);
        Assert.AreEqual((false, (BehaviorId?)null, (string?)null, "*"), recorder.Calls[0]);
        Assert.AreEqual((true, (BehaviorId?)null, (string?)null, "orders:*"), recorder.Calls[1]);
        Assert.AreEqual((false, (BehaviorId?)null, "payload", "*"), recorder.Calls[2]);
        Assert.AreEqual((true, (BehaviorId?)null, "payload", "orders:*"), recorder.Calls[3]);
        Assert.AreEqual((false, (BehaviorId?)publisher, (string?)null, "orders:*"), recorder.Calls[4]);
        Assert.AreEqual((true, (BehaviorId?)publisher, (string?)null, "*"), recorder.Calls[5]);
        Assert.AreEqual((false, (BehaviorId?)publisher, "payload", "orders:*"), recorder.Calls[6]);
        Assert.AreEqual((true, (BehaviorId?)publisher, "payload", "*"), recorder.Calls[7]);
    }

    private sealed class SubscriptionRecorder : ISubscriptions<object>
    {
        public List<(bool Unsubscribe, BehaviorId? Publisher, string? Name, string Pattern)> Calls { get; } = [];

        private Task Record(bool unsubscribe, BehaviorId? publisher, string? name, string pattern)
        {
            Calls.Add((unsubscribe, publisher, name, pattern));
            return Task.CompletedTask;
        }

        public Task SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern = "*") => Record(false, behaviorId, null, topicPattern);
        public Task UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern = "*") => Record(true, behaviorId, null, topicPattern);
        public Task SubscribeAsync<TNotification>(string topicPattern = "*") => Record(false, null, null, topicPattern);
        public Task UnsubscribeAsync<TNotification>(string topicPattern = "*") => Record(true, null, null, topicPattern);
        public Task SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern = "*") => Record(false, behaviorId, notificationName, topicPattern);
        public Task UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern = "*") => Record(true, behaviorId, notificationName, topicPattern);
        public Task SubscribeAsync(string notificationName, string topicPattern = "*") => Record(false, null, notificationName, topicPattern);
        public Task UnsubscribeAsync(string notificationName, string topicPattern = "*") => Record(true, null, notificationName, topicPattern);
    }

    private sealed class SubscriberRecorder : IStateflowsSubscriber
    {
        public List<BehaviorId?> Publishers { get; } = [];
        private Task Record(BehaviorId? publisher) { Publishers.Add(publisher); return Task.CompletedTask; }
        public Task PublishRangeAsync<TNotification>(BehaviorId publisherBehaviorId, IEnumerable<TNotification> notificationEvents, StateflowsContext senderContext, IDictionary<string, object>? headers = null) => Task.CompletedTask;
        public Task SubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string topicPattern = "*") => Record(subscribedBehaviorId);
        public Task UnsubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string topicPattern = "*") => Record(subscribedBehaviorId);
        public Task SubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, string topicPattern = "*") => Record(null);
        public Task UnsubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, string topicPattern = "*") => Record(null);
        public Task SubscribeAsync(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string notificationName, string topicPattern = "*") => Record(subscribedBehaviorId);
        public Task UnsubscribeAsync(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string notificationName, string topicPattern = "*") => Record(subscribedBehaviorId);
        public Task SubscribeAsync(BehaviorId subscriberBehaviorId, string notificationName, string topicPattern = "*") => Record(null);
        public Task UnsubscribeAsync(BehaviorId subscriberBehaviorId, string notificationName, string topicPattern = "*") => Record(null);
    }
}
