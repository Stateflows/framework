using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Context.Interfaces;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Subscription;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class OpenSubscriptionWithoutMachines : StateflowsTestClass
{
    private readonly VisibilityCapture capture = new();
    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
    {
        builder.ServiceCollection
            .AddSingleton<IBehaviorInterceptor>(capture)
            .AddSingleton<IStateflowsExecutionInterceptor>(capture)
            .AddSingleton<IStateflowsClientInterceptor>(capture)
            .AddSingleton<IStateflowsTenantInterceptor>(capture)
            .AddSingleton<IBehaviorObserver>(capture);
        builder.AddResource("publisher-permit", resource => resource.SetMaxConcurrentBehaviorExecutions(1));
        builder.AddActions(actions => actions.AddAction("only-action", context =>
        {
            context.Behavior.Publish(42,
                builder => builder.Retain(), new Dictionary<string, object> { [EventHeaderNames.GlobalPublish] = true });
            return Task.CompletedTask;
        }, action => action.SetResourceName("publisher-permit"))
            .AddAction("receiver-action", _ => Task.CompletedTask));
    }

    [TestMethod]
    public async Task OpenSubscriptionsWorkWithoutApplicationStateMachines()
    {
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var subscriber = ServiceProvider.GetRequiredService<IStateflowsSubscriber>();
        await subscriber.SubscribeAsync<int>(new ActionId("only-action", "receiver"), "orders:*");
        await subscriber.UnsubscribeAsync<int>(new ActionId("only-action", "receiver"), "orders:*");
    }

    [TestMethod]
    public async Task SystemBehaviorsUseTheEngineWithoutEnteringApplicationObservation()
    {
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var publisherId = new ActionId("only-action", "publisher");
        var subscriber = ServiceProvider.GetRequiredService<IStateflowsSubscriber>();
        var receiver = new ActionId("receiver-action", "receiver");
        var tenantCalls = capture.TenantCalls;
        await subscriber.SubscribeAsync<int>(receiver);
        Assert.AreEqual(tenantCalls, capture.TenantCalls);
        Assert.IsTrue(ActionLocator.TryLocateAction(publisherId, out var publisher));
        using (publisher)
            Assert.AreEqual(EventStatus.Consumed, (await publisher.ExecuteAsync()).Status);
        await subscriber.UnsubscribeAsync<int>(receiver);

        var relayId = OpenNotificationRelay.GetId(Event<int>.Name);
        var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
        var stored = await storage.HydrateAsync(relayId);
        Assert.AreEqual(BehaviorType.System, relayId.Type);
        Assert.AreEqual(BehaviorStatus.Initialized, stored.Status);
        Assert.IsTrue(stored.LastExecutedAt > default(DateTime));
        Assert.AreEqual(42, ((EventHolder<int>)NotificationRetention.GetOrCreate(stored).Find(Event<int>.Name, "*")!).Payload);
        Assert.IsTrue(capture.Behaviors.Any(id => id.Type == BehaviorType.Action));
        Assert.IsFalse(capture.Behaviors.Any(id => id.Type == BehaviorType.System));
        Assert.IsTrue(capture.TenantCalls > 0);

        var classes = ServiceProvider.GetRequiredService<IBehaviorClassesProvider>();
        Assert.IsFalse(classes.AllBehaviorClasses.Any(c => c.Type == BehaviorType.System));
        Assert.IsFalse(classes.LocalBehaviorClasses.Any(c => c.Type == BehaviorType.System));
        var resources = ServiceProvider.GetRequiredService<Stateflows.Common.Engine.Interfaces.IStateflowsResources>();
        Assert.IsFalse(resources.ResourcesByBehaviorClass.Keys.Any(c => c.Type == BehaviorType.System));
        Assert.IsFalse(resources.Resources.Any(resource => resource.Name == "$stateflows.system"));
    }

    [TestMethod]
    public async Task InvalidSystemCommandsFailWithoutCommittingState()
    {
        var id = OpenNotificationRelay.GetId("validation-test");
        Assert.IsTrue(ServiceProvider.GetRequiredService<IBehaviorLocator>().TryLocateBehavior(id, out var behavior));
        using (behavior)
        {
            Assert.AreEqual(EventStatus.Failed, (await behavior.SendAsync(new Subscribe
            {
                BehaviorId = new ActionId("only-action", "receiver"),
                NotificationNames = ["another-event"]
            })).Status);
            Assert.AreEqual(EventStatus.Rejected, (await behavior.SendAsync(new Initialize())).Status);
            Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync(new Subscribe
            {
                BehaviorId = new ActionId("only-action", "receiver"),
                NotificationNames = ["validation-test"]
            })).Status);
        }
        Assert.IsFalse(capture.Behaviors.Any(behaviorId => behaviorId.Type == BehaviorType.System));
    }

    [TestMethod]
    public async Task SystemDefinitionNamesDoNotReserveApplicationStateMachineNames()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStateflows(builder => builder.AddLegacyRuntime().AddStateMachines(machines => machines
            .AddStateMachine(OpenNotificationRelay.DefinitionName, machine => machine.AddInitialState("active"))
            .AddStateMachine(PublisherNotificationState.DefinitionName, machine => machine.AddInitialState("active"))));
        await using var provider = services.BuildServiceProvider();
        var locator = provider.GetRequiredService<IBehaviorLocator>();
        foreach (var name in new[] { OpenNotificationRelay.DefinitionName, PublisherNotificationState.DefinitionName })
        {
            var id = new StateMachineId(name, "application");
            Assert.IsTrue(locator.TryLocateBehavior(id, out var behavior));
            using (behavior)
                Assert.AreEqual(EventStatus.Initialized, (await behavior.SendAsync(new Initialize())).Status);
        }
    }

    private sealed class VisibilityCapture : BehaviorInterceptor, IStateflowsExecutionInterceptor,
        IStateflowsClientInterceptor, IStateflowsTenantInterceptor, IBehaviorObserver
    {
        internal ConcurrentQueue<BehaviorId> Behaviors { get; } = new();
        internal int TenantCalls;

        public bool BeforeExecute(BehaviorId id, EventHolder holder) { Behaviors.Enqueue(id); return true; }
        public void AfterExecute(BehaviorId id, EventHolder holder) => Behaviors.Enqueue(id);
        public override async Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> context, Func<Task<EventStatus>> next)
        { Behaviors.Enqueue(context.Behavior.Id); return await next(); }
        public override Task NotificationPublishedAsync<TNotification>(IBehaviorActionContext context, TNotification notification, IDictionary<string, object> headers)
        { Behaviors.Enqueue(context.Behavior.Id); return Task.CompletedTask; }
        public async Task DispatchEventAsync<TEvent>(BehaviorId id, TEvent @event, IDictionary<string, object> headers, Func<Task> next)
        { Behaviors.Enqueue(id); await next(); }
        public async Task ExecuteAsync(string tenantId, Func<Task> next)
        {
            Interlocked.Increment(ref TenantCalls);
            await next();
        }
        public async Task OnSendAsync(BehaviorCallContext context, Func<Task<SendResult>> next)
        { Behaviors.Enqueue(context.Source); Behaviors.Enqueue(context.Target); await next(); }
        public async Task OnRequestAsync<TResponse>(BehaviorCallContext context, Func<Task<RequestResult<TResponse>>> next)
        { Behaviors.Enqueue(context.Source); Behaviors.Enqueue(context.Target); await next(); }
        public Task OnEntityOperationAsync<TResult>(EntityOperationContext context, Func<Task<TResult>> next)
            => next();
        public void OnDispatch(BehaviorCallContext context, Action next)
        { Behaviors.Enqueue(context.Source); Behaviors.Enqueue(context.Target); next(); }
    }
}
