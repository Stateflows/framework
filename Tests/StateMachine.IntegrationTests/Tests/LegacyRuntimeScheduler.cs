using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Interfaces;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyRuntimeScheduler : StateflowsTestClass
{
    public sealed class FirstDelay : DelayEvent
    {
        protected override TimeSpan Delay => TimeSpan.FromSeconds(1);
    }

    public sealed class SecondDelay : DelayEvent
    {
        protected override TimeSpan Delay => TimeSpan.FromSeconds(1);
    }

    private readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource second = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int recurringExecutions;

    [TestInitialize]
    public override void Initialize() => base.Initialize();

    [TestCleanup]
    public override void Cleanup() => base.Cleanup();

    protected override void InitializeStateflows(IStateflowsBuilder builder) =>
        builder.AddStateMachines(machines => machines.AddStateMachine("scheduler-continuity", machine => machine
            .AddInitialState("first", state => state.AddTransition<FirstDelay>("second", transition =>
                transition.AddEffect(_ =>
                {
                    first.TrySetResult();
                    return Task.CompletedTask;
                })))
            .AddState("second", state => state.AddTransition<SecondDelay>("done", transition =>
                transition.AddEffect(_ =>
                {
                    second.TrySetResult();
                    return Task.CompletedTask;
                })))
            .AddState("done"))
            .AddStateMachine("scheduler-recurring", machine => machine
                .AddInitialState("active", state => state.AddInternalTransition<EveryOneMinute>(transition =>
                    transition.AddEffect(_ =>
                    {
                        Interlocked.Increment(ref recurringExecutions);
                        return Task.CompletedTask;
                    })))));

    private async Task RunScanAsync()
    {
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var type = typeof(BaseContext).Assembly.GetType("Stateflows.Common.Scheduler.ScheduleExecutor", throwOnError: true)!;
        var executor = ServiceProvider.GetRequiredService(type);
        await (Task)type.GetMethod("ExecuteAsync")!.Invoke(executor, null)!;
    }

    private async Task SetPendingTriggerAsync(BehaviorId id, DateTime trigger)
    {
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
        var context = await storage.HydrateAsync(id);
        context.PendingTimeEvents.Values.Single().TriggerTime = trigger;
        context.TriggerTime = trigger;
        await storage.DehydrateAsync(context);
    }

    [TestMethod]
    public async Task OverdueOneShotIsDeliveredDuringScan()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("scheduler-continuity", "overdue"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            await SetPendingTriggerAsync(machine.Id, DateTime.UtcNow.AddMinutes(-5));
            await RunScanAsync();
            await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual("second", (await machine.GetStatusAsync()).Response.CurrentStates.Value);
        }
    }

    [TestMethod]
    public async Task StaleRecurringOccurrenceIsSkippedAndRescheduled()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("scheduler-recurring", "stale"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            await SetPendingTriggerAsync(machine.Id, DateTime.UtcNow.AddMinutes(-2));
            await RunScanAsync();
            await RunScanAsync();
            Assert.AreEqual(0, recurringExecutions);
            ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
                ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
            var context = await ServiceProvider.GetRequiredService<IStateflowsStorage>().HydrateAsync(machine.Id);
            Assert.IsTrue(context.PendingTimeEvents.Values.Single().TriggerTime > DateTime.UtcNow);
        }
    }

    [TestMethod]
    public async Task RecentRecurringOccurrenceIsDelivered()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("scheduler-recurring", "recent"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            await SetPendingTriggerAsync(machine.Id, DateTime.UtcNow.AddSeconds(-10));
            await RunScanAsync();
            Assert.AreEqual(1, recurringExecutions);
        }
    }

    [TestMethod]
    public void MonthlyRecurringEventAdvancesToNextMonth()
    {
        var recurring = new EveryOneMonth();
        recurring.SetTriggerTime(new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc));
        Assert.AreEqual(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), recurring.TriggerTime);
    }

    [TestMethod]
    [TestCategory("LegacySlow")]
    [Timeout(150_000)]
    public async Task SchedulerContinuesScanningAfterItsFirstTick()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("scheduler-continuity", "one"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            await first.Task.WaitAsync(TimeSpan.FromSeconds(70));
            var completed = await Task.WhenAny(second.Task, Task.Delay(TimeSpan.FromSeconds(70)));
            Assert.AreSame(second.Task, completed, "The scheduler must deliver a timer due after its first scan.");
        }
    }
}
