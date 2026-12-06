using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Interfaces;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Subscription;
using Stateflows.Common.Utilities;
using Stateflows.Interfaces;
using Stateflows.Systems.Events;

namespace Orleans.IntegrationTests;

public sealed partial class BehaviorNotificationTests
{
    [GlobalPublish]
    public sealed record GlobalNotice;
    public sealed record LocalNotice;

    [TestMethod]
    [DataRow(false, null, false)]
    [DataRow(false, true, true)]
    [DataRow(true, null, true)]
    [DataRow(true, false, false)]
    public async Task GlobalPublicationIsOptInForDeliveryAndRetention(bool attributed, bool? flag, bool enabled)
    {
        var calls = new NotificationDeliveryCallFilter();
        using var host = CreateHost(GetFreeTcpPorts(2), calls);
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var subscriber = scope.ServiceProvider.GetRequiredService<IStateflowsSubscriber>();
            var publisher = CreatePublisherId("opt-in");
            var name = attributed ? Event<GlobalNotice>.Name : Event<LocalNotice>.Name;
            await subscriber.SubscribeAsync(CreateSubscriberId("specific"), publisher, name, "orders:*");
            await subscriber.SubscribeAsync(CreateSubscriberId("open"), name, "orders:*");
            var headers = new Dictionary<string, object>
            {
                [EventHeaderNames.Topic] = "orders:created",
                [EventHeaderNames.Retain] = true
            };
            if (flag is { } value)
                headers[EventHeaderNames.GlobalPublish] = value;
            if (attributed)
                await subscriber.PublishRangeAsync(publisher, [new GlobalNotice()], new StateflowsContext(publisher), headers);
            else
                await subscriber.PublishRangeAsync(publisher, [new LocalNotice()], new StateflowsContext(publisher), headers);
            var first = await calls.ReadAttemptAsync(name, failed: false);
            if (enabled)
                Assert.AreEqual(first.NotificationId, (await calls.ReadAttemptAsync(name, failed: false)).NotificationId);
            await Task.Delay(200);
            while (calls.Attempts.Reader.TryRead(out var extra))
                Assert.AreNotEqual(name, extra.NotificationName);
            var retained = await GetSubscriptions(host.Services, OpenNotificationRelay.GetId(name))
                .GetNotificationsAsync(null, [name]);
            Assert.AreEqual(enabled ? 1 : 0, retained.Length);
            await subscriber.SubscribeAsync(CreateSubscriberId("late-open"), name, "orders:*");
            if (enabled)
                Assert.AreEqual(first.NotificationId, (await calls.ReadAttemptAsync(name, failed: false)).NotificationId);
            await Task.Delay(200);
            while (calls.Attempts.Reader.TryRead(out var extraReplay))
                Assert.AreNotEqual(name, extraReplay.NotificationName);
            await subscriber.SubscribeAsync(CreateSubscriberId("late-specific"), publisher, name, "orders:*");
            Assert.AreEqual(first.NotificationId, (await calls.ReadAttemptAsync(name, failed: false)).NotificationId);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task PublisherIndexSystemBehaviorUsesTheNormalOrleansProcessor()
    {
        using var host = CreateHost(GetFreeTcpPorts(2));
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            var publisher = CreatePublisherId("system-index-publisher");
            var target = CreateSubscriberId("system-index-subscriber");
            var notification = (EventHolder)CreateNotification(new CustomNotification { Text = "indexed" },
                publisher, retained: true, timeToLive: 0);
            notification.Headers[EventHeaderNames.Topic] = "orders:created";
            await PublisherNotificationState.RequestAsync(locator, new PublisherNotifications
            {
                Publisher = publisher,
                Operation = PublisherNotificationOperation.Publish,
                Notification = notification
            });
            var subscription = new PublisherNotifications
            {
                Publisher = publisher,
                Operation = PublisherNotificationOperation.Subscribe,
                IncludeMembership = true,
                Subscription = new Subscribe
                {
                    BehaviorId = target,
                    NotificationNames = [notification.Name],
                    TopicPattern = "orders:*"
                }
            };
            var replay = await PublisherNotificationState.RequestAsync(locator, subscription);
            Assert.AreEqual(notification.Id, replay.Replay.Single().Id);
            var sequence = await PublisherNotificationState.ReadSequenceAsync(locator, publisher);
            await PublisherNotificationState.ResetAsync(locator, publisher, sequence);
            Assert.AreEqual(0, (await PublisherNotificationState.RequestAsync(locator, subscription)).Replay.Length);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task SystemCommandReceiptIsAtomicWithItsState(bool optimized, bool committedBeforeFailure)
    {
        var storage = new FaultingNotificationsStorage();
        using var host = CreateDeliveryScenarioHost(GetFreeTcpPorts(2), new NotificationDeliveryCallFilter(),
            Channel.CreateUnbounded<int>().Writer, storage);
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var id = OpenNotificationRelay.GetId(Event<CustomNotification>.Name);
            var client = host.Services.GetRequiredService<IGrainFactory>();
            var grain = client.GetGrain<IBehaviorGrain>(GetBehaviorGrainKey(id));
            Assert.IsTrue(scope.ServiceProvider.GetRequiredService<IBehaviorLocator>().TryLocateBehavior(id, out var behavior));
            using var system = behavior;
            var command = new Subscribe
            {
                BehaviorId = new BehaviorId(BehaviorType.StateMachine, "self-subscribing-machine", "atomic-target"),
                NotificationNames = [Event<CustomNotification>.Name]
            }.ToEventHolder();
            async Task<SendResult> SendAsync()
            {
                if (optimized)
                    return await system.SendAsync(command);
                var result = await grain.ProcessEventAsync(command, default);
                return new SendResult(result.Status, result.Validation);
            }
            if (optimized)
                storage.FailNextNotificationsWrite(committedBeforeFailure);
            else
                storage.FailNextContextWrite(committedBeforeFailure);
            await StorageTestHelpers.AssertCommitFailureAsync(() => SendAsync(), "Injected notifications storage");
            Assert.AreEqual(committedBeforeFailure ? EventStatus.Duplicated : EventStatus.Consumed, (await SendAsync()).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await SendAsync()).Status);
            if (optimized)
                Assert.IsTrue(storage.GetNotificationsState(id).SystemEventReceipts.ContainsKey(command.Id));
            else
                Assert.IsTrue(storage.GetContext(id).EventReceipts.ContainsKey(command.Id));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SystemDispatcherWorksThroughBothRuntimePaths(bool optimized)
    {
        var calls = new NotificationDeliveryCallFilter();
        var observation = new SystemVisibilityCapture();
        using var host = CreateHost(GetFreeTcpPorts(2), calls, services => services
            .AddSingleton<IBehaviorInterceptor>(observation)
            .AddSingleton<IStateflowsExecutionInterceptor>(observation)
            .AddSingleton<IStateflowsClientInterceptor>(observation)
            .AddSingleton<IStateflowsTenantInterceptor>(observation)
            .AddSingleton<IBehaviorObserver>(observation));
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var client = host.Services.GetRequiredService<IClusterClient>();
            var id = OpenNotificationRelay.GetId(Event<CustomNotification>.Name);
            var grain = client.GetGrain<IBehaviorGrain>(GetBehaviorGrainKey(id));
            Assert.IsTrue(scope.ServiceProvider.GetRequiredService<IBehaviorLocator>().TryLocateBehavior(id, out var behavior));
            using var system = behavior;
            async Task<SendResult> SendAsync(EventHolder command)
            {
                if (optimized)
                    return await system.SendAsync(command);
                var result = await grain.ProcessEventAsync((OrleansEventHolder)command, CancellationToken.None);
                return new SendResult(result.Status, result.Validation);
            }
            var source = CreatePublisherId("normal-system-source");
            var target = CreateSubscriberId("normal-system-target");
            var notification = (EventHolder)CreateNotification(new CustomNotification { Text = "normal" }, source, retained: true);
            notification.Headers[EventHeaderNames.Topic] = "orders:created";

            var tenantCalls = observation.TenantCalls;
            Assert.AreEqual(EventStatus.Failed, (await SendAsync(
                new DispatchNotifications { Notifications = [notification] }.ToEventHolder())).Status);
            notification.Headers[EventHeaderNames.GlobalPublish] = false;
            Assert.AreEqual(EventStatus.Failed, (await SendAsync(
                new DispatchNotifications { Notifications = [notification] }.ToEventHolder())).Status);
            notification.Headers[EventHeaderNames.GlobalPublish] = true;
            var dispatch = new DispatchNotifications { Notifications = [notification] }.ToEventHolder();
            Assert.AreEqual(EventStatus.Consumed, (await SendAsync(dispatch)).Status);
            Assert.AreEqual(EventStatus.Consumed, (await SendAsync(dispatch)).Status);
            Assert.AreEqual(tenantCalls, observation.TenantCalls);
            var subscribe = new Subscribe
            {
                BehaviorId = target,
                NotificationNames = [notification.Name],
                TopicPattern = "orders:*"
            }.ToEventHolder();
            Assert.AreEqual(EventStatus.Consumed, (await SendAsync(subscribe)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await SendAsync(subscribe)).Status);
            var replay = await calls.ReadAttemptAsync(notification.Name, failed: false);
            Assert.AreEqual(notification.Id, replay.NotificationId);
            Assert.AreEqual(EventStatus.NotConsumed, replay.Status);
            var invalid = new Subscribe
            {
                BehaviorId = target,
                NotificationNames = [notification.Name],
                TopicPattern = "orders:**"
            }.ToEventHolder();
            Assert.AreEqual(EventStatus.Failed, (await SendAsync(invalid)).Status);
            Assert.AreEqual(EventStatus.Consumed, (await SendAsync(new Unsubscribe
            {
                BehaviorId = target,
                NotificationNames = [notification.Name],
                TopicPattern = "orders:*"
            }.ToEventHolder())).Status);
            var next = (EventHolder)CreateNotification(new CustomNotification { Text = "unsubscribed" }, source);
            next.Headers[EventHeaderNames.Topic] = "orders:paid";
            next.Headers[EventHeaderNames.GlobalPublish] = true;
            Assert.AreEqual(EventStatus.Consumed, (await SendAsync(new DispatchNotifications { Notifications = [next] }.ToEventHolder())).Status);
            await Task.Delay(200);
            Assert.AreEqual(1, calls.ObservedAttempts.Values.Count(a => a.NotificationName == notification.Name));
            Assert.AreEqual(!optimized, calls.ObservedAttempts.Values.Any(a => a.NotificationName == Event<DispatchNotifications>.Name));
            Assert.IsTrue(observation.Behaviors.Any(c => c.Type == BehaviorType.StateMachine));
            Assert.IsFalse(observation.Behaviors.Any(c => c.Type == BehaviorType.System));
            Assert.IsFalse(host.Services.GetRequiredService<IBehaviorClassesProvider>()
                .AllBehaviorClasses.Any(c => c.Type == BehaviorType.System));
            Assert.IsFalse(host.Services.GetRequiredService<LocalBehaviorCatalog>().Classes
                .Any(c => c.Type == BehaviorType.System));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private sealed class SystemVisibilityCapture : BehaviorInterceptor, IStateflowsExecutionInterceptor,
        IStateflowsClientInterceptor, IStateflowsTenantInterceptor, IBehaviorObserver
    {
        internal ConcurrentQueue<BehaviorId> Behaviors { get; } = new();
        internal int TenantCalls;

        public bool BeforeExecute(BehaviorId id, EventHolder holder) { Behaviors.Enqueue(id); return true; }
        public void AfterExecute(BehaviorId id, EventHolder holder) => Behaviors.Enqueue(id);
        public override async Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> context, Func<Task<EventStatus>> next)
        { Behaviors.Enqueue(context.Behavior.Id); return await next(); }
        public async Task DispatchEventAsync<TEvent>(BehaviorId id, TEvent @event, IDictionary<string, object> headers, Func<Task> next)
        { Behaviors.Enqueue(id); await next(); }
        public async Task ExecuteAsync(string tenantId, Func<Task> next)
        { Interlocked.Increment(ref TenantCalls); await next(); }
        public async Task OnSendAsync(BehaviorCallContext context, Func<Task<SendResult>> next)
        { Behaviors.Enqueue(context.Source); Behaviors.Enqueue(context.Target); await next(); }
        public async Task OnRequestAsync<TResponse>(BehaviorCallContext context, Func<Task<RequestResult<TResponse>>> next)
        { Behaviors.Enqueue(context.Source); Behaviors.Enqueue(context.Target); await next(); }
        public Task OnEntityOperationAsync<TResult>(EntityOperationContext context, Func<Task<TResult>> next) => next();
        public void OnDispatch(BehaviorCallContext context, Action next)
        { Behaviors.Enqueue(context.Source); Behaviors.Enqueue(context.Target); next(); }
    }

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
                [EventHeaderNames.GlobalPublish] = true,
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
                    [EventHeaderNames.GlobalPublish] = true,
                    [EventHeaderNames.Retain] = true
                });
            await subscriber.PublishRangeAsync(publisherB,
                [new CustomNotification { Text = "orders" }],
                new StateflowsContext(publisherB), new Dictionary<string, object>
                {
                    [EventHeaderNames.Topic] = "orders:created",
                    [EventHeaderNames.GlobalPublish] = true,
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
