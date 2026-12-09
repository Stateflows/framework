using Medallion.Threading;
using Microsoft.Extensions.DependencyInjection;
using Stateflows;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace Action.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyDistributedLockLoss : StateflowsTestClass
{
    private readonly CancellationTokenSource lockLost = new();
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup()
    {
        release.TrySetResult();
        lockLost.Dispose();
        base.Cleanup();
    }

    protected override void InitializeStateflows(IStateflowsBuilder builder) =>
        builder.AddDistributedLock((_, key) => Task.FromResult<IDistributedLock>(new TestLock(key, lockLost.Token)))
            .AddActions(actions => actions.AddAction("lock-loss", async context =>
            {
                using var registration = context.CancellationToken.Register(() => canceled.TrySetResult());
                entered.TrySetResult();
                await Task.WhenAny(canceled.Task, release.Task);
                context.CancellationToken.ThrowIfCancellationRequested();
            }));

    [TestMethod]
    public async Task LosingDistributedLockCancelsStatefulActionAndReportsFailure()
    {
        Assert.IsTrue(ActionLocator.TryLocateAction(new ActionId("lock-loss", "one"), out var action));
        using (action)
        {
            var execution = action.SendAsync(true);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                lockLost.Cancel();
                var completed = await Task.WhenAny(canceled.Task, Task.Delay(TimeSpan.FromSeconds(2)));
                Assert.AreSame(canceled.Task, completed, "Lock loss must cancel the running action.");
                Assert.AreEqual(EventStatus.Failed, (await execution.WaitAsync(TimeSpan.FromSeconds(10))).Status);
            }

            finally
            {
                release.TrySetResult();
                await execution.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    [TestMethod]
    public async Task DifferentTenantsDoNotShareTheLocalLockGate()
    {
        var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
        var locks = ServiceProvider.GetRequiredService<IStateflowsLock>();
        var id = new BehaviorId(BehaviorType.Action, "lock-loss", "shared");
        accessor.CurrentTenantId = "tenant-a";
        await using var first = await locks.AquireLockAsync(id, TimeSpan.FromSeconds(1));
        accessor.CurrentTenantId = "tenant-b";
        await using var second = await locks.AquireLockAsync(id, TimeSpan.FromSeconds(1));
        Assert.IsNotNull(second);
    }

    private sealed class TestLock(string name, CancellationToken lost) : IDistributedLock
    {
        public string Name => name;
        public IDistributedSynchronizationHandle Acquire(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public IDistributedSynchronizationHandle? TryAcquire(TimeSpan timeout = default, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public ValueTask<IDistributedSynchronizationHandle> AcquireAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IDistributedSynchronizationHandle>(new TestHandle(lost));
        public ValueTask<IDistributedSynchronizationHandle?> TryAcquireAsync(TimeSpan timeout = default, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class TestHandle(CancellationToken lost) : IDistributedSynchronizationHandle
    {
        public CancellationToken HandleLostToken => lost;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
