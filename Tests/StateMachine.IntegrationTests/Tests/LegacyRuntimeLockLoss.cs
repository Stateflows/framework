using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyRuntimeLockLoss : StateflowsTestClass
{
    public sealed record Advance;
    private readonly CancellationTokenSource lost = new();
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool signalLoss;

    private sealed class TestLock(LegacyRuntimeLockLoss owner) : IStateflowsLock
    {
        public Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, TimeSpan? timeout = null)
            => Task.FromResult<IStateflowsLockHandle>(new Handle(id, owner.signalLoss ? owner.lost.Token : CancellationToken.None));

        public Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, string scope, TimeSpan? timeout = null)
            => AquireLockAsync(id, timeout);

        private sealed class Handle(BehaviorId id, CancellationToken token) : IStateflowsLockHandle
        {
            public BehaviorId BehaviorId => id;
            public CancellationToken LockLost => token;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [TestInitialize]
    public override void Initialize()
    {
        ServiceCollection.AddSingleton<IStateflowsLock>(new TestLock(this));
        base.Initialize();
    }

    [TestCleanup]
    public override void Cleanup()
    {
        release.TrySetResult();
        lost.Dispose();
        base.Cleanup();
    }

    protected override void InitializeStateflows(IStateflowsBuilder builder) =>
        builder.AddStateMachines(machines => machines.AddStateMachine("legacy-lock-loss", machine => machine
            .AddInitialState("active", state => state.AddTransition<Advance>("done", transition =>
                transition.AddEffect(async context =>
                {
                    using var registration = context.CancellationToken.Register(() => canceled.TrySetResult());
                    entered.TrySetResult();
                    await Task.WhenAny(canceled.Task, release.Task);
                    context.CancellationToken.ThrowIfCancellationRequested();
                })))
            .AddState("done")));

    [TestMethod]
    public async Task LockLossCancelsTransitionAndDoesNotCommitState()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-lock-loss", "one"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            signalLoss = true;
            var execution = machine.SendAsync(new Advance());
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                lost.Cancel();
                await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.AreEqual(EventStatus.Failed, (await execution.WaitAsync(TimeSpan.FromSeconds(10))).Status);
                signalLoss = false;
                Assert.AreEqual("active", (await machine.GetStatusAsync()).Response.CurrentStates.Value);
            }
            finally
            {
                release.TrySetResult();
                await execution.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}
