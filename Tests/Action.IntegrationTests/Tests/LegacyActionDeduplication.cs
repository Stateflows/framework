using Stateflows.Actions;
using Stateflows.Common;
using StateMachine.IntegrationTests.Utils;

namespace Action.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyActionDeduplication : StateflowsTestClass
{
    private int executions;

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder) =>
        builder.AddActions(actions => actions
            .AddAction("stateful-dedup", _ =>
            {
                Interlocked.Increment(ref executions);
                return Task.CompletedTask;
            })
            .AddAction("stateless-dedup", _ =>
            {
                Interlocked.Increment(ref executions);
                return Task.CompletedTask;
            }, action => action.SetIsStateless(true)));

    [TestMethod]
    public async Task StatefulActionSuppressesRepeatedEventId()
    {
        Assert.IsTrue(ActionLocator.TryLocateAction(new ActionId("stateful-dedup", "same"), out var action));
        using (action)
        {
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(true, headers)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await action.SendAsync(true, headers)).Status);
            Assert.AreEqual(1, executions);
        }
    }

    [TestMethod]
    public async Task StatelessActionDoesNotSuppressRepeatedEventId()
    {
        Assert.IsTrue(ActionLocator.TryLocateAction(new ActionId("stateless-dedup", "same"), out var action));
        using (action)
        {
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(true, headers)).Status);
            Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(true, headers)).Status);
            Assert.AreEqual(2, executions);
        }
    }
}
