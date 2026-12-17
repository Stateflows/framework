using Microsoft.Extensions.DependencyInjection;
using StateMachine.IntegrationTests.Utils;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;

namespace Action.IntegrationTests.Tests;

[TestClass]
public sealed class ClientDispatch : StateflowsTestClass
{
    private readonly TaskCompletionSource processingStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource releaseProcessing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource processingCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> interceptorTrace = [];
    private readonly List<(Guid EventId, Guid DeliveryId, BehaviorId? Sender)> observedHops = [];
    private bool shortCircuit;

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup()
    {
        releaseProcessing.TrySetResult();
        base.Cleanup();
    }

    protected override void InitializeStateflows(IStateflowsBuilder builder)
    {
        builder.ServiceCollection.AddSingleton<IStateflowsClientInterceptor>(new Probe(this));
        builder.AddActions(actions => actions.AddAction("dispatch-target", async _ =>
        {
            processingStarted.TrySetResult();
            await releaseProcessing.Task;
            processingCompleted.TrySetResult();
        }).AddAction("dispatch-source", async _ =>
        {
            using var scope = ServiceProvider.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Assert.IsTrue(locator.TryLocateBehavior(new ActionId("dispatch-receiver", "instance"), out var receiver));
            using (receiver)
            {
                var envelope = "relay".ToEventHolder();
                await receiver.SendAsync(envelope);
                await receiver.SendAsync(envelope);
                Assert.IsFalse(envelope.Headers.ContainsKey(EventHeaderNames.DeliveryId));
                Assert.IsNull(envelope.SenderId);
            }
        }).AddAction("dispatch-receiver", _ => Task.CompletedTask));
    }

    [TestMethod]
    public async Task DispatchAwaitsInterceptorsButNotEventProcessing()
    {
        Assert.IsTrue(ServiceProvider.GetRequiredService<IBehaviorLocator>()
            .TryLocateBehavior(new ActionId("dispatch-target", "instance"), out var behavior));

        var dispatchTask = behavior.DispatchAsync("event");
        try
        {
            await processingStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var result = await dispatchTask.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.AreEqual(EventStatus.Dispatched, result.Status);
            Assert.IsFalse(processingCompleted.Task.IsCompleted);
            CollectionAssert.AreEqual(new[] { "before", "after" }, interceptorTrace);
        }
        finally
        {
            releaseProcessing.TrySetResult();
        }

        await processingCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public async Task DispatchShortCircuitDoesNotStartProcessing()
    {
        shortCircuit = true;
        Assert.IsTrue(ServiceProvider.GetRequiredService<IBehaviorLocator>()
            .TryLocateBehavior(new ActionId("dispatch-target", "instance"), out var behavior));

        var result = await behavior.DispatchAsync("event");

        Assert.AreEqual(EventStatus.Undelivered, result.Status);
        Assert.IsFalse(processingStarted.Task.IsCompleted);
        CollectionAssert.AreEqual(new[] { "before" }, interceptorTrace);
    }

    [TestMethod]
    public async Task ReusingAnEnvelopeThroughADiLocatorStampsEachHopWithoutChangingTheEvent()
    {
        var source = new ActionId("dispatch-source", "instance");
        Assert.IsTrue(ServiceProvider.GetRequiredService<IBehaviorLocator>().TryLocateBehavior(source, out var behavior));
        using (behavior)
            Assert.AreEqual(EventStatus.Consumed, (await behavior.SendAsync("start")).Status);

        Assert.HasCount(2, observedHops);
        Assert.AreEqual(observedHops[0].EventId, observedHops[1].EventId);
        Assert.AreNotEqual(observedHops[0].DeliveryId, observedHops[1].DeliveryId);
        Assert.IsTrue(observedHops.All(hop => hop.Sender == (BehaviorId)source));
    }

    private sealed class Probe(ClientDispatch owner) : IStateflowsClientInterceptor
    {
        public async Task DispatchEventAsync<TEvent>(
            BehaviorId targetBehaviorId,
            TEvent @event,
            IDictionary<string, object> headers,
            Func<Task> next)
        {
            if (targetBehaviorId.Name == "dispatch-receiver")
                owner.observedHops.Add((Guid.Parse(headers[EventHeaderNames.EventId].ToString()!), (Guid)headers[EventHeaderNames.DeliveryId],
                    headers.TryGetValue(EventHeaderNames.SenderId, out var sender) ? (BehaviorId)sender : null));
            owner.interceptorTrace.Add("before");
            if (owner.shortCircuit) return;
            await next();
            owner.interceptorTrace.Add("after");
        }
    }
}
