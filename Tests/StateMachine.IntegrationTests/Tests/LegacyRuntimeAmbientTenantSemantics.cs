using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyRuntimeAmbientTenantSemantics : StateflowsTestClass
{
    public sealed record Advance;
    public sealed record Publish;
    [GlobalPublish]
    public sealed record Notice;
    private string? observedTenant;
    private readonly TaskCompletionSource<string> notificationTenant = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class AmbientTenantProvider : IStateflowsTenantProvider
    {
        public static readonly AsyncLocal<string?> Current = new();

        public string GetCurrentTenantId() => Current.Value ?? "host";

        public Task<IEnumerable<string>> GetAllTenantsAsync() =>
            Task.FromResult<IEnumerable<string>>(["tenant-a", "tenant-b"]);
    }

    private sealed class AmbientTenantInterceptor : IStateflowsTenantInterceptor
    {
        public string? OverrideTenant { get; set; }

        public async Task ExecuteAsync(string tenantId, Func<Task> next)
        {
            var previous = AmbientTenantProvider.Current.Value;
            AmbientTenantProvider.Current.Value = OverrideTenant ?? tenantId;
            try
            {
                await next();
            }
            finally
            {
                AmbientTenantProvider.Current.Value = previous;
            }
        }
    }

    private sealed class HeaderDomainInterceptor : IStateflowsExecutionInterceptor
    {
        public bool AfterCalled { get; private set; }
        public string? RedirectAfter { get; set; }

        public bool BeforeExecute(BehaviorId behaviorId, EventHolder eventHolder)
        {
            if (eventHolder.Headers.TryGetValue("test-domain", out var value) && value is string domain)
                AmbientTenantProvider.Current.Value = domain;
            return true;
        }

        public void AfterExecute(BehaviorId behaviorId, EventHolder eventHolder)
        {
            AfterCalled = true;
            if (RedirectAfter != null)
                AmbientTenantProvider.Current.Value = RedirectAfter;
        }
    }

    [TestInitialize]
    public override void Initialize()
    {
        ServiceCollection.AddSingleton<IStateflowsTenantProvider, AmbientTenantProvider>();
        ServiceCollection.AddSingleton<IStateflowsTenantInterceptor, AmbientTenantInterceptor>();
        ServiceCollection.AddSingleton<IStateflowsExecutionInterceptor, HeaderDomainInterceptor>();
        base.Initialize();
    }

    [TestCleanup]
    public override void Cleanup()
    {
        AmbientTenantProvider.Current.Value = null;
        base.Cleanup();
    }

    protected override void InitializeStateflows(IStateflowsBuilder builder) =>
        builder.AddStateMachines(machines => machines.AddStateMachine("legacy-tenant", machine => machine
            .AddInitialState("active", state => state
                .AddTransition<Advance>("done", transition => transition.AddEffect(_ =>
                    {
                        observedTenant = AmbientTenantProvider.Current.Value;
                        return Task.CompletedTask;
                    }))
                .AddInternalTransition<Publish>(transition => transition.AddEffect(context =>
                    {
                        context.Behavior.Publish(new Notice(), _ => { });
                        return Task.CompletedTask;
                    }))
                .AddInternalTransition<Notice>(transition => transition.AddEffect(_ =>
                    {
                        notificationTenant.TrySetResult(AmbientTenantProvider.Current.Value!);
                        return Task.CompletedTask;
                    })))
            .AddState("done")));

    [TestMethod]
    public async Task TenantExecutorRejectsUnregisteredTenantsAndPropagatesFailures()
    {
        var executor = ServiceProvider.GetRequiredService<IStateflowsTenantExecutor>();
        var invoked = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteByTenantAsync("host", () =>
        {
            invoked = true;
            return Task.CompletedTask;
        }));
        Assert.IsFalse(invoked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteByTenantAsync("tenant-a",
            () => throw new InvalidOperationException("tenant operation failed")));
        var visited = new List<string?>();
        await Assert.ThrowsAsync<AggregateException>(() => executor.ExecuteByTenantsAsync(() =>
        {
            visited.Add(AmbientTenantProvider.Current.Value);
            return AmbientTenantProvider.Current.Value == "tenant-a"
                ? Task.FromException(new InvalidOperationException("tenant operation failed"))
                : Task.CompletedTask;
        }));
        CollectionAssert.AreEqual(new[] { "tenant-a", "tenant-b" }, visited);
    }

    [TestMethod]
    public async Task ExecutionHeaderCannotRedirectTheValidatedTenant()
    {
        AmbientTenantProvider.Current.Value = "tenant-a";
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-tenant", "header-domain"), out var machine));
        using (machine)
        {
            var result = await machine.SendAsync(new Advance(), new Dictionary<string, object> { ["test-domain"] = "tenant-b" });
            Assert.AreEqual(EventStatus.Failed, result.Status);
            Assert.IsNull(observedTenant);
            Assert.AreEqual("tenant-a", AmbientTenantProvider.Current.Value);
            Assert.IsTrue(((HeaderDomainInterceptor)ServiceProvider.GetRequiredService<IStateflowsExecutionInterceptor>()).AfterCalled);

            var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
            accessor.CurrentTenantId = "tenant-b";
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            Assert.AreNotEqual(BehaviorStatus.Initialized, (await storage.HydrateAsync(machine.Id)).Status);
        }
    }

    [TestMethod]
    public async Task MatchingExecutionHeaderKeepsTheValidatedTenant()
    {
        AmbientTenantProvider.Current.Value = "tenant-a";
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-tenant", "matching-domain"), out var machine));
        using (machine)
        {
            var result = await machine.SendAsync(new Advance(), new Dictionary<string, object> { ["test-domain"] = "tenant-a" });
            Assert.AreEqual(EventStatus.Consumed, result.Status);
            Assert.AreEqual("tenant-a", observedTenant);
            Assert.AreEqual("tenant-a", AmbientTenantProvider.Current.Value);
        }
    }

    [TestMethod]
    public async Task TenantInterceptorCannotRedirectTheValidatedTenant()
    {
        AmbientTenantProvider.Current.Value = "tenant-a";
        ((AmbientTenantInterceptor)ServiceProvider.GetRequiredService<IStateflowsTenantInterceptor>()).OverrideTenant = "tenant-b";
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-tenant", "interceptor-domain"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Failed, (await machine.SendAsync(new Advance())).Status);
            Assert.IsNull(observedTenant);
            Assert.AreEqual("tenant-a", AmbientTenantProvider.Current.Value);
        }
    }

    [TestMethod]
    public async Task CleanupCannotCommitToAnotherTenant()
    {
        AmbientTenantProvider.Current.Value = "tenant-a";
        ((HeaderDomainInterceptor)ServiceProvider.GetRequiredService<IStateflowsExecutionInterceptor>()).RedirectAfter = "tenant-b";
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-tenant", "cleanup-domain"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Failed, (await machine.SendAsync(new Advance())).Status);
            Assert.AreEqual("tenant-a", AmbientTenantProvider.Current.Value);
            var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            foreach (var tenant in new[] { "tenant-a", "tenant-b" })
            {
                accessor.CurrentTenantId = tenant;
                Assert.AreNotEqual(BehaviorStatus.Initialized, (await storage.HydrateAsync(machine.Id)).Status);
            }
        }
    }

    [TestMethod]
    public async Task UnregisteredFallbackTenantIsRejected()
    {
        AmbientTenantProvider.Current.Value = null;
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-tenant", "invalid"), out var machine));
        using (machine)
            await Assert.ThrowsAsync<InvalidOperationException>(() => machine.SendAsync(new Advance()));
    }

    [TestMethod]
    public async Task WatchesInSameHostDoNotCrossTenantBoundaries()
    {
        var id = new StateMachineId("legacy-tenant", "watch");
        AmbientTenantProvider.Current.Value = "tenant-a";
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(id, out var publisher));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(id, out var otherTenant));
        using (publisher)
        using (otherTenant)
        {
            var local = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var foreign = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var localWatch = await publisher.WatchAsync<Notice>(_ =>
            {
                local.TrySetResult();
                return Task.CompletedTask;
            });
            AmbientTenantProvider.Current.Value = "tenant-b";
            await using var foreignWatch = await otherTenant.WatchAsync<Notice>(_ =>
            {
                foreign.TrySetResult();
                return Task.CompletedTask;
            });
            AmbientTenantProvider.Current.Value = "tenant-a";
            Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new Publish())).Status);
            await local.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(250);
            Assert.IsFalse(foreign.Task.IsCompleted);
        }
    }

    [TestMethod]
    public async Task OpenSubscriptionsDoNotCrossTenantBoundaries()
    {
        var publisherId = new StateMachineId("legacy-tenant", "open-publisher");
        var receiverId = new StateMachineId("legacy-tenant", "open-receiver");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(publisherId, out var publisher));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(receiverId, out var receiver));
        using (publisher)
        using (receiver)
        {
            AmbientTenantProvider.Current.Value = "tenant-a";
            await receiver.SendAsync(new Stateflows.Common.Initialize());
            ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId = "tenant-a";
            await ServiceProvider.GetRequiredService<IStateflowsSubscriber>().SubscribeAsync<Notice>(receiverId);
            AmbientTenantProvider.Current.Value = "tenant-b";
            Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new Publish())).Status);
            await Task.Delay(250);
            Assert.IsFalse(notificationTenant.Task.IsCompleted);
            AmbientTenantProvider.Current.Value = "tenant-a";
            Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new Publish())).Status);
            Assert.AreEqual("tenant-a", await notificationTenant.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    [TestMethod]
    public async Task TenantInterceptorEstablishesExternalContextDuringExecution()
    {
        AmbientTenantProvider.Current.Value = "tenant-a";
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-tenant", "interceptor"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Advance())).Status);
            Assert.AreEqual("tenant-a", observedTenant);
            Assert.AreEqual("tenant-a", AmbientTenantProvider.Current.Value);
        }
    }

    [TestMethod]
    public async Task QueuedExecutionsPreserveCallerTenantAndIsolateSameBehaviorId()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-tenant", "shared"), out var machine));
        using (machine)
        {
            AmbientTenantProvider.Current.Value = "tenant-a";
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Advance())).Status);
            AmbientTenantProvider.Current.Value = "tenant-b";
            Assert.AreEqual("active", (await machine.GetStatusAsync()).Response.CurrentStates.Value);

            var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            accessor.CurrentTenantId = "host";
            Assert.AreNotEqual(BehaviorStatus.Initialized, (await storage.HydrateAsync(machine.Id)).Status);
            accessor.CurrentTenantId = "tenant-a";
            Assert.AreEqual(BehaviorStatus.Initialized, (await storage.HydrateAsync(machine.Id)).Status);
            accessor.CurrentTenantId = "tenant-b";
            Assert.AreEqual(BehaviorStatus.Initialized, (await storage.HydrateAsync(machine.Id)).Status);
            Assert.AreEqual("tenant-b", AmbientTenantProvider.Current.Value);
        }
    }
}
