using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace Activity.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyActivityDeduplication : StateflowsTestClass
{
    public sealed record Signal;
    public sealed record FailSignal;
    private int executions;

    private sealed class FailingAfterExecute : IStateflowsExecutionInterceptor
    {
        public bool BeforeExecute(BehaviorId behaviorId, EventHolder eventHolder) => true;
        public void AfterExecute(BehaviorId behaviorId, EventHolder eventHolder)
        {
            if (eventHolder.BoxedPayload is FailSignal)
                throw new InvalidOperationException("AfterExecute failed.");
        }
    }

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder)
    {
        builder.ServiceCollection.AddSingleton<IStateflowsExecutionInterceptor, FailingAfterExecute>();
        builder.AddActivities(activities => activities.AddActivity("legacy-activity-dedup", activity => activity
            .AddInitial(node => node.AddControlFlow("final"))
            .AddAcceptEventAction<Signal>("accept", _ =>
            {
                Interlocked.Increment(ref executions);
                return Task.CompletedTask;
            }, node => node.AddControlFlow("final"))
            .AddAction("final", _ => Task.CompletedTask))
            .AddActivity("legacy-activity-with-call", activity => activity
                .AddInitial(node => node.AddControlFlow("final"))
                .AddAcceptEventAction<Signal>("accept", _ =>
                {
                    Interlocked.Increment(ref executions);
                    return Task.CompletedTask;
                }, node => node.AddControlFlow("call"))
                .AddAcceptEventAction<FailSignal>("fail", _ => Task.CompletedTask,
                    node => node.AddControlFlow("call"))
                .AddActionBehavior("call", _ => Task.CompletedTask, node => node.AddControlFlow("final"))
                .AddAction("final", _ => Task.CompletedTask)));
    }

    [TestMethod]
    public async Task ActivitySuppressesRepeatedEventIdWithoutStreaming()
    {
        Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId("legacy-activity-dedup", "same"), out var activity));
        using (activity)
        {
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await activity.SendAsync(new Signal(), headers)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await activity.SendAsync(new Signal(), headers)).Status);
            Assert.AreEqual(1, executions);
        }
    }

    [TestMethod]
    public async Task ActivityWithEmbeddedCallSuppressesRepeatedEventId()
    {
        Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId("legacy-activity-with-call", "same"), out var activity));
        using (activity)
        {
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await activity.SendAsync(new Signal(), headers)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await activity.SendAsync(new Signal(), headers)).Status);
            Assert.AreEqual(1, executions);
        }
    }

    [TestMethod]
    public async Task ActivityWithEmbeddedCallDoesNotCommitWhenAfterExecuteFails()
    {
        Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId("legacy-activity-with-call", "failure"), out var activity));
        using (activity)
        {
            var eventId = Guid.NewGuid();
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = eventId };
            Assert.AreEqual(EventStatus.Failed, (await activity.SendAsync(new FailSignal(), headers)).Status);
            ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
                ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
            var context = await ServiceProvider.GetRequiredService<IStateflowsStorage>().HydrateAsync(activity.Id);
            Assert.IsFalse(context.EventReceipts.ContainsKey(eventId));
            Assert.AreNotEqual(BehaviorStatus.Initialized, context.Status);
        }
    }
}
