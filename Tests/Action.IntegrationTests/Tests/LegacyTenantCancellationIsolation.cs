using Microsoft.Extensions.DependencyInjection;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace Action.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyTenantCancellationIsolation : StateflowsTestClass
{
    private static readonly AsyncLocal<string?> CurrentTenant = new();
    private readonly TaskCompletionSource enteredA = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource enteredB = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource canceledA = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource canceledB = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class TenantProvider : IStateflowsTenantProvider
    {
        public string GetCurrentTenantId() => CurrentTenant.Value ?? "tenant-a";
        public Task<IEnumerable<string>> GetAllTenantsAsync() =>
            Task.FromResult<IEnumerable<string>>(["tenant-a", "tenant-b"]);
    }

    private sealed class TenantInterceptor : IStateflowsTenantInterceptor
    {
        public async Task ExecuteAsync(string tenantId, Func<Task> next)
        {
            var previous = CurrentTenant.Value;
            CurrentTenant.Value = tenantId;
            try { await next(); }
            finally { CurrentTenant.Value = previous; }
        }
    }

    [TestInitialize]
    public override void Initialize()
    {
        ServiceCollection.AddSingleton<IStateflowsTenantProvider, TenantProvider>();
        ServiceCollection.AddSingleton<IStateflowsTenantInterceptor, TenantInterceptor>();
        base.Initialize();
    }

    [TestCleanup]
    public override void Cleanup()
    {
        release.TrySetResult();
        CurrentTenant.Value = null;
        base.Cleanup();
    }

    protected override void InitializeStateflows(IStateflowsBuilder builder) =>
        builder.AddActions(actions => actions.AddAction("tenant-cancellation", async context =>
        {
            var isA = CurrentTenant.Value == "tenant-a";
            var canceled = isA ? canceledA : canceledB;
            using var registration = context.CancellationToken.Register(() => canceled.TrySetResult());
            (isA ? enteredA : enteredB).TrySetResult();
            await Task.WhenAny(canceled.Task, release.Task);
            context.CancellationToken.ThrowIfCancellationRequested();
        }));

    [TestMethod]
    public async Task ImmediateFinalizationCancelsOnlyTheMatchingTenant()
    {
        Assert.IsTrue(ActionLocator.TryLocateAction(new ActionId("tenant-cancellation", "same"), out var action));
        using (action)
        {
            CurrentTenant.Value = "tenant-a";
            var first = action.SendAsync(true);
            await enteredA.Task.WaitAsync(TimeSpan.FromSeconds(10));
            CurrentTenant.Value = "tenant-b";
            var second = action.SendAsync(true);
            Task<SendResult>? finalize = null;
            try
            {
                await enteredB.Task.WaitAsync(TimeSpan.FromSeconds(10));
                CurrentTenant.Value = "tenant-a";
                finalize = action.SendAsync(new Finalize { Mode = FinalizationMode.Immediate });
                await canceledA.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Task.Delay(100);
                Assert.IsFalse(canceledB.Task.IsCompleted);
            }
            finally
            {
                release.TrySetResult();
                await first.WaitAsync(TimeSpan.FromSeconds(10));
                await second.WaitAsync(TimeSpan.FromSeconds(10));
                if (finalize != null)
                    await finalize.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}
