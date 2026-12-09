using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyRuntimeDeliverySemantics : StateflowsTestClass
{
    public sealed record Increment;
    public sealed record Advance;
    public sealed record Block;

    private int executions;
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class FailingAfterExecute : IStateflowsExecutionInterceptor
    {
        public bool BeforeExecute(BehaviorId behaviorId, EventHolder eventHolder) => true;

        public void AfterExecute(BehaviorId behaviorId, EventHolder eventHolder)
        {
            if (eventHolder.BoxedPayload is Advance)
                throw new InvalidOperationException("AfterExecute failed.");
        }
    }

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup()
    {
        release.TrySetResult();
        base.Cleanup();
    }

    protected override void InitializeStateflows(IStateflowsBuilder builder)
    {
        builder.ServiceCollection.AddSingleton<IStateflowsExecutionInterceptor, FailingAfterExecute>();
        builder
            .AddResource("bounded-legacy", resource => resource.SetMaxConcurrentBehaviorExecutions(1)
                .SetMaxQueuedBehaviorExecutions(0).SetMaxQueueWaitTime(TimeSpan.FromMilliseconds(100)))
            .AddResource("timed-legacy", resource => resource.SetMaxConcurrentBehaviorExecutions(1)
                .SetMaxQueuedBehaviorExecutions(1).SetMaxQueueWaitTime(TimeSpan.FromMilliseconds(200)))
            .AddStateMachines(machines => machines
                .AddStateMachine("legacy-delivery", machine => machine
                    .SetResourceName("bounded-legacy")
                    .AddInitialState("active", state => state.AddTransition<Advance>("done")
                        .AddInternalTransition<Block>(transition => transition.AddEffect(async _ =>
                        {
                            entered.TrySetResult();
                            await release.Task;
                        }))
                        .AddInternalTransition<Increment>(transition => transition.AddEffect(_ =>
                        {
                            Interlocked.Increment(ref executions);
                            return Task.CompletedTask;
                        })))
                    .AddState("done"))
                .AddStateMachine("legacy-dedup-concurrent", machine => machine
                    .AddInitialState("active", state => state.AddInternalTransition<Increment>(transition =>
                        transition.AddEffect(_ =>
                        {
                            Interlocked.Increment(ref executions);
                            return Task.CompletedTask;
                        }))))
                .AddStateMachine("legacy-timed", machine => machine
                    .SetResourceName("timed-legacy")
                    .AddInitialState("active", state => state
                        .AddInternalTransition<Block>(transition => transition.AddEffect(async _ =>
                        {
                            entered.TrySetResult();
                            await release.Task;
                        }))
                        .AddInternalTransition<Increment>(transition => transition.AddEffect(_ =>
                        {
                            Interlocked.Increment(ref executions);
                            return Task.CompletedTask;
                        })))));
    }

    [TestMethod]
    public async Task InProcessLockTimeoutDoesNotReleaseAnotherTenantOrHolder()
    {
        var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
        var locks = ServiceProvider.GetRequiredService<IStateflowsLock>();
        var id = new BehaviorId(BehaviorType.StateMachine, "legacy-delivery", "lock-test");
        accessor.CurrentTenantId = "tenant-a";
        await using var first = await locks.AquireLockAsync(id);
        await Assert.ThrowsAsync<TimeoutException>(() => locks.AquireLockAsync(id, TimeSpan.Zero));
        await Assert.ThrowsAsync<TimeoutException>(() => locks.AquireLockAsync(id, TimeSpan.Zero));
        accessor.CurrentTenantId = "tenant-b";
        await using var second = await locks.AquireLockAsync(id, TimeSpan.Zero);
        Assert.IsNotNull(second);
    }

    [TestMethod]
    public async Task InProcessLockWaitersDoNotBlockTheCallingThread()
    {
        var locks = ServiceProvider.GetRequiredService<IStateflowsLock>();
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId = "host";
        var id = new BehaviorId(BehaviorType.StateMachine, "legacy-delivery", "async-lock");
        var first = await locks.AquireLockAsync(id);
        var returned = new TaskCompletionSource<Task<IStateflowsLockHandle>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var caller = Task.Run(() => returned.TrySetResult(locks.AquireLockAsync(id)));
        var released = false;
        try
        {
            var waiting = await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(waiting.IsCompleted);
            await first.DisposeAsync();
            released = true;
            await using var second = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            if (!released)
            {
                await first.DisposeAsync();
                await caller;
                await using var pending = await (await returned.Task).WaitAsync(TimeSpan.FromSeconds(5));
            }
            else
                await caller;
        }
    }

    [TestMethod]
    public async Task RepeatedEventIdExecutesOnce()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-delivery", "duplicate"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Increment(), headers)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await machine.SendAsync(new Increment(), headers)).Status);
            Assert.AreEqual(1, executions);
        }
    }

    [TestMethod]
    public async Task ConcurrentDuplicateEventIdsExecuteOnce()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-dedup-concurrent", "concurrent-duplicate"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => machine.SendAsync(new Increment(), headers)))
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, results.Count(result => result.Status == EventStatus.Consumed));
            Assert.AreEqual(4, results.Count(result => result.Status == EventStatus.Duplicated));
            Assert.AreEqual(1, executions);
        }
    }

    [TestMethod]
    public async Task OptedOutDuplicateEventIdExecutesAgain()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-delivery", "no-dedup"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var headers = new Dictionary<string, object>
            {
                [EventHeaderNames.EventId] = Guid.NewGuid(),
                [EventHeaderNames.NoDeduplication] = true
            };
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Increment(), headers)).Status);
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Increment(), headers)).Status);
            Assert.AreEqual(2, executions);
        }
    }

    [TestMethod]
    public async Task ReceiptUsesEnvelopeExpiryAndSurvivesRelocatingBehavior()
    {
        var id = new StateMachineId("legacy-delivery", "receipt");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(id, out var machine));
        var envelope = new EventHolder<Increment>
        {
            Payload = new Increment(),
            Headers = new Dictionary<string, object>
            {
                [EventHeaderNames.EventId] = Guid.NewGuid(),
                [EventHeaderNames.SentAt] = DateTime.UtcNow,
                [EventHeaderNames.TimeToLive] = 300
            }
        };
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            Assert.AreEqual(EventStatus.Consumed, (await envelope.SendAsync(machine)).Status);
        }

        var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
        accessor.CurrentTenantId = ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var context = await ServiceProvider.GetRequiredService<IStateflowsStorage>().HydrateAsync(id);
        Assert.IsTrue(context.EventReceipts.TryGetValue(envelope.Id, out var expiresAt));
        Assert.AreEqual(envelope.SentAt.AddSeconds(300), expiresAt);
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(id, out var relocated));
        using (relocated)
            Assert.AreEqual(EventStatus.Duplicated, (await envelope.SendAsync(relocated)).Status);
        Assert.AreEqual(1, executions);
    }

    [TestMethod]
    public async Task ZeroTtlReceiptExpiresOneHourAfterExecution()
    {
        var id = new StateMachineId("legacy-delivery", "default-receipt");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(id, out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var eventId = Guid.NewGuid();
            var before = DateTime.UtcNow;
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Increment(),
                new Dictionary<string, object> { [EventHeaderNames.EventId] = eventId })).Status);
            var after = DateTime.UtcNow;

            var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
            accessor.CurrentTenantId = ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
            var context = await ServiceProvider.GetRequiredService<IStateflowsStorage>().HydrateAsync(id);
            Assert.IsTrue(context.EventReceipts.TryGetValue(eventId, out var expiresAt));
            Assert.IsTrue(expiresAt >= before.AddHours(1) && expiresAt <= after.AddHours(1));
        }
    }

    [TestMethod]
    public async Task FullResetPreservesReceiptsWithoutListingADeletedInstance()
    {
        var id = new StateMachineId("legacy-delivery", "reset-receipt");
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(id, out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var incrementHeaders = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            var resetHeaders = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Increment(), incrementHeaders)).Status);
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Stateflows.Common.Reset(), resetHeaders)).Status);

            var accessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
            accessor.CurrentTenantId = ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
            var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
            Assert.IsFalse((await storage.GetAllContextIdsAsync([machine.Id.BehaviorClass])).Contains(machine.Id));
            Assert.IsFalse((await storage.GetAllContextsAsync([machine.Id.BehaviorClass])).Any(context => context.Id == machine.Id));
            Assert.AreEqual(EventStatus.Duplicated, (await machine.SendAsync(new Increment(), incrementHeaders)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await machine.SendAsync(new Stateflows.Common.Reset(), resetHeaders)).Status);
            Assert.AreEqual(1, executions);

            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            Assert.IsTrue((await storage.GetAllContextIdsAsync([machine.Id.BehaviorClass])).Contains(machine.Id));
        }
    }

    [TestMethod]
    public async Task OptedOutFullResetStillPreservesEarlierReceipts()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-delivery", "reset-opt-out"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var incrementHeaders = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Increment(), incrementHeaders)).Status);
            var resetHeaders = new Dictionary<string, object> { [EventHeaderNames.NoDeduplication] = true };
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Stateflows.Common.Reset(), resetHeaders)).Status);
            Assert.AreEqual(EventStatus.Duplicated, (await machine.SendAsync(new Increment(), incrementHeaders)).Status);
            Assert.AreEqual(1, executions);
        }
    }

    [TestMethod]
    public async Task ExpiredIncomingEnvelopeDoesNotExecute()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-delivery", "expired"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var envelope = new EventHolder<Increment>
            {
                Payload = new Increment(),
                Headers = new Dictionary<string, object>
                {
                    [EventHeaderNames.EventId] = Guid.NewGuid(),
                    [EventHeaderNames.SentAt] = DateTime.UtcNow.AddMinutes(-5),
                    [EventHeaderNames.TimeToLive] = 1
                }
            };
            Assert.AreEqual(EventStatus.Invalid, (await envelope.SendAsync(machine)).Status);
            Assert.AreEqual(0, executions);
        }
    }

    [TestMethod]
    public async Task AfterExecuteFailureDoesNotCommitState()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-delivery", "interceptor"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            Assert.AreEqual(EventStatus.Failed, (await machine.SendAsync(new Advance())).Status);
            Assert.AreEqual("active", (await machine.GetStatusAsync()).Response.CurrentStates.Value);
        }
    }

    [TestMethod]
    public async Task FullQueueRejectsWithoutExecutingAndRetrySucceeds()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-delivery", "blocker"), out var blocker));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-delivery", "queued"), out var queued));
        using (blocker)
        using (queued)
        {
            Assert.AreEqual(EventStatus.Initialized, (await blocker.SendAsync(new Initialize())).Status);
            Assert.AreEqual(EventStatus.Initialized, (await queued.SendAsync(new Initialize())).Status);
            var first = blocker.SendAsync(new Block());
            Task<SendResult>? second = null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = Guid.NewGuid() };
                second = queued.SendAsync(new Increment(), headers);
                var completed = await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(2)));
                Assert.AreSame(second, completed, "A full queue must return Overloaded promptly instead of leaving the caller waiting.");
                Assert.AreEqual(EventStatus.Overloaded, (await second).Status);
                Assert.AreEqual(0, executions);
                release.TrySetResult();
                Assert.AreEqual(EventStatus.Consumed, (await first.WaitAsync(TimeSpan.FromSeconds(10))).Status);
                Assert.AreEqual(EventStatus.Consumed, (await queued.SendAsync(new Increment(), headers).WaitAsync(TimeSpan.FromSeconds(10))).Status);
                Assert.AreEqual(1, executions);
            }
            finally
            {
                release.TrySetResult();
                await first.WaitAsync(TimeSpan.FromSeconds(10));
                if (second != null)
                    await second.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    [TestMethod]
    public async Task QueuedExecutionTimesOutWithoutExecuting()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-timed", "blocker"), out var blocker));
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("legacy-timed", "queued"), out var queued));
        using (blocker)
        using (queued)
        {
            Assert.AreEqual(EventStatus.Initialized, (await blocker.SendAsync(new Initialize())).Status);
            Assert.AreEqual(EventStatus.Initialized, (await queued.SendAsync(new Initialize())).Status);
            var first = blocker.SendAsync(new Block());
            Task<SendResult>? second = null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                second = queued.SendAsync(new Increment());
                var completed = await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(2)));
                Assert.AreSame(second, completed, "The configured wait timeout must release the queued caller.");
                Assert.AreEqual(EventStatus.Overloaded, (await second).Status);
                Assert.AreEqual(0, executions);
            }
            finally
            {
                release.TrySetResult();
                await first.WaitAsync(TimeSpan.FromSeconds(10));
                if (second != null)
                    await second.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}
