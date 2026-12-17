using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orleans.Hosting;
using Orleans.Runtime;
using Stateflows;
using Stateflows.Common;
using Stateflows.Activities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.StateMachines;
using Stateflows.ResetTests;

namespace Orleans.IntegrationTests;

[TestClass]
public sealed class BehaviorContextPersistenceTests
{
    public interface IResetEntity
    {
        [Field(FieldAccess.Get | FieldAccess.Set)]
        int Count { get; set; }
    }

    public sealed class ExitChild;
    public sealed class Finish;
    public sealed class ChildEvent;

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ResetCascadesToExitedChildrenAndEntities(bool finalization)
    {
        var entryAction = new TaskCompletionSource<BehaviorId>(TaskCreationOptions.RunContinuationsAsynchronously);
        var effectAction = new TaskCompletionSource<BehaviorId>(TaskCreationOptions.RunContinuationsAsynchronously);
        var effectActivity = new TaskCompletionSource<BehaviorId>(TaskCreationOptions.RunContinuationsAsynchronously);
        var existingActionValues = new ConcurrentQueue<bool>();
        var instantEntityWritten = false;
        var instantActivityEntityWritten = false;
        var ports = GetFreeTcpPorts(2);
        var clusterId = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider(options => options.ValidateScopes = true)
            .ConfigureServices(services => services.AddStateflows(stateflows =>
            {
                stateflows.AddStateMachines(machines => machines.AddStateMachine("reset-cascade", machine => machine
                    .AddFinalizationResetPolicy()
                    .AddEntity<IResetEntity>("counter")
                    .AddInitialState("active", state => state
                        .AddOnEntry(async c =>
                        {
                            if (!await c.Behavior.TrySetFieldAsync("counter", nameof(IResetEntity.Count), 7))
                                throw new InvalidOperationException("Failed to initialize the embedded entity.");
                        })
                        .AddOnEntryAction(async c =>
                        {
                            var (exists, _) = await c.Behavior.Values.TryGetAsync<int>("value");
                            existingActionValues.Enqueue(exists);
                            await c.Behavior.Values.SetAsync("value", 7);
                            entryAction.TrySetResult(c.Behavior.Id);
                        })
                        .AddDoActivity(activity => activity.AddAcceptEventAction<ChildEvent>(_ => Task.CompletedTask))
                        .AddTransition<ExitChild>("waiting", transition => transition
                            .AddEffectAction(async c =>
                            {
                                await c.Behavior.Values.SetAsync("value", 7);
                                effectAction.TrySetResult(c.Behavior.Id);
                            })
                            .AddEffectActivity(activity => activity
                                .AddInputPin<ExitChild>(pin => pin.AddFlow("work"))
                                .AddAction("work", async c =>
                                {
                                    await c.Behavior.Values.SetAsync("value", 7);
                                    effectActivity.TrySetResult(c.Behavior.Id);
                                }))))
                    .AddState("waiting", state => state.AddTransition<Finish>("final"))
                    .AddFinalState("final"))
                    .AddStateMachine("nested-cascade", machine => machine
                        .AddInitialState("active", state => state.AddSubmachine(child => child
                            .AddEntity<IResetEntity>("nested")
                            .AddInitialState("inside", inner => inner.AddOnEntry(async c =>
                            {
                                if (!await c.Behavior.TrySetFieldAsync("nested", nameof(IResetEntity.Count), 8))
                                    throw new InvalidOperationException("Failed to initialize nested entity.");
                            })))))
                    .AddStateMachine("instant-cascade", machine => machine
                        .AddFinalizationResetPolicy()
                        .AddEntity<IResetEntity>("counter")
                        .AddInitialState("active", state => state
                            .AddOnEntry(async c =>
                            {
                                instantEntityWritten = await c.Behavior.TrySetFieldAsync("counter", nameof(IResetEntity.Count), 9);
                            })
                            .AddDefaultTransition("final"))
                        .AddFinalState("final")))
                .AddActivities(activities => activities.AddActivity("instant-activity-cascade", activity => activity
                    .AddFinalizationResetPolicy()
                    .AddEntity<IResetEntity>("counter")
                    .AddInitial(initial => initial.AddControlFlow("write"))
                    .AddAction("write", async c =>
                    {
                        instantActivityEntityWritten = await c.Behavior.TrySetFieldAsync("counter", nameof(IResetEntity.Count), 9);
                    }, action => action.AddControlFlow<FinalNode>())
                    .AddFinal()));
            }))
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], null, clusterId, clusterId)
                .AddMemoryGrainStorageAsDefault()
                .UseInMemoryReminderService()
                .AddStateflowsRuntime())
            .Build();
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("reset-cascade", "one"), out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("reset-cascade.active.do", "one"), out var activity));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("reset-cascade.entity.counter", "one"), out var entity));
            using (machine)
            using (activity)
            using (entity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                var actionId = await entryAction.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsTrue(locator.TryLocateBehavior(actionId, out var action));
                using (action)
                {
                    await WaitForStatus(action, BehaviorStatus.Initialized);
                    await WaitForStatus(activity, BehaviorStatus.Initialized);
                    await WaitForStatus(entity, BehaviorStatus.Initialized);
                    Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new ExitChild())).Status);
                    await WaitForStatus(activity, BehaviorStatus.Finalized);
                    var effectActionId = await effectAction.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    var effectActivityId = await effectActivity.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.IsTrue(locator.TryLocateBehavior(effectActionId, out var effectActionBehavior));
                    Assert.IsTrue(locator.TryLocateBehavior(effectActivityId, out var effectActivityBehavior));
                    using var effectActionLifetime = effectActionBehavior;
                    using var effectActivityLifetime = effectActivityBehavior;
                    await WaitForStatus(effectActionBehavior, BehaviorStatus.Initialized);
                    var effectActivityStatus = (await effectActivityBehavior.GetStatusAsync(new Dictionary<string, object>
                        { [EventHeaderNames.NoImplicitInitialization] = true })).Response.BehaviorStatus;
                    Assert.IsTrue(effectActivityStatus is BehaviorStatus.Initialized or BehaviorStatus.Finalized);
                    var management = host.Services.GetRequiredService<IGrainFactory>().GetGrain<IManagementGrain>(0);
                    await management.ForceActivationCollection(TimeSpan.Zero);
                    var statistics = await management.GetSimpleGrainStatistics();
                    Assert.IsFalse(statistics.Any(s => s.GrainType.Contains(nameof(StateflowsBehavior)) && s.ActivationCount > 0),
                        "Behavior grains must be deactivated before reset.");
                    if (finalization)
                    {
                        Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Finish())).Status);
                        await WaitForStatus(machine, BehaviorStatus.NotInitialized);
                    }
                    else
                    {
                        Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync(ResetMode.KeepVersionAndSubscriptions)).Status);
                    }
                    await WaitForStatus(action, BehaviorStatus.NotInitialized);
                    await WaitForStatus(activity, BehaviorStatus.NotInitialized);
                    await WaitForStatus(entity, BehaviorStatus.NotInitialized);
                    await WaitForStatus(effectActionBehavior, BehaviorStatus.NotInitialized);
                    await WaitForStatus(effectActivityBehavior, BehaviorStatus.NotInitialized);
                    Assert.AreEqual(EventStatus.Consumed, (await action.SendAsync(new Initialize())).Status);
                    CollectionAssert.AreEqual(new[] { false, false }, existingActionValues.ToArray());
                }
            }

            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade", "one"), out var nestedMachine));
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("nested-cascade.active.submachine", "one"), out var nestedChild));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("nested-cascade.active.submachine.entity.nested", "one"), out var nestedEntity));
            using (nestedMachine)
            using (nestedChild)
            using (nestedEntity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await nestedMachine.SendAsync(new Initialize())).Status);
                await WaitForStatus(nestedChild, BehaviorStatus.Initialized);
                await WaitForStatus(nestedEntity, BehaviorStatus.Initialized);
                Assert.AreEqual(EventStatus.Consumed, (await nestedMachine.ResetAsync()).Status);
                await WaitForStatus(nestedChild, BehaviorStatus.NotInitialized);
                await WaitForStatus(nestedEntity, BehaviorStatus.NotInitialized);
            }

            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("instant-cascade", "one"), out var instantMachine));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("instant-cascade.entity.counter", "one"), out var instantEntity));
            using (instantMachine)
            using (instantEntity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await instantMachine.SendAsync(new Initialize())).Status);
                Assert.IsTrue(instantEntityWritten);
                await WaitForStatus(instantEntity, BehaviorStatus.NotInitialized);
            }

            Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("instant-activity-cascade", "one"), out var instantActivity));
            Assert.IsTrue(locator.TryLocateBehavior(new EntityId("instant-activity-cascade.entity.counter", "one"), out var activityEntity));
            using (instantActivity)
            using (activityEntity)
            {
                Assert.AreEqual(EventStatus.Initialized, (await instantActivity.SendAsync(new Initialize())).Status);
                Assert.IsTrue(instantActivityEntityWritten);
                await WaitForStatus(activityEntity, BehaviorStatus.NotInitialized);
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ResetCascadesThroughLifecycleBehaviors(bool finalization)
        => RunNestingScenarioAsync((nesting, locator) => nesting.CheckLifecycleAsync(locator, finalization));

    [TestMethod]
    public Task ResetCascadesThroughHostedAndActivityBehaviors()
        => RunNestingScenarioAsync((nesting, locator) => nesting.CheckHostedAndNestedAsync(locator));

    [TestMethod]
    public Task ResetCascadesThroughDefaultTransitionBehaviors()
        => RunNestingScenarioAsync((nesting, locator) => nesting.CheckDefaultTransitionsAsync(locator));

    [TestMethod]
    public Task ResetCascadesToEveryRepeatedEffectInstance()
        => RunNestingScenarioAsync((nesting, locator) => nesting.CheckRepeatedEffectsAsync(locator));

    [TestMethod]
    public Task ResetCascadesThroughTypedHostedBehaviors()
        => RunNestingScenarioAsync((nesting, locator) => nesting.CheckTypedHostedAsync(locator));

    private static async Task RunNestingScenarioAsync(Func<ResetNestingScenarios, IBehaviorLocator, Task> scenario)
    {
        var nesting = new ResetNestingScenarios();
        var ports = GetFreeTcpPorts(2);
        var clusterId = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider(options => options.ValidateScopes = true)
            .ConfigureServices(services => services.AddStateflows(nesting.Register))
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], null, clusterId, clusterId)
                .AddMemoryGrainStorageAsDefault()
                .UseInMemoryReminderService()
                .AddStateflowsRuntime())
            .Build();
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            await scenario(nesting, scope.ServiceProvider.GetRequiredService<IBehaviorLocator>());
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task WaitForStatus(IBehavior behavior, BehaviorStatus expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while ((await behavior.GetStatusAsync(new Dictionary<string, object>
            { [EventHeaderNames.NoImplicitInitialization] = true })).Response.BehaviorStatus != expected)
            await Task.Delay(20, timeout.Token);
    }

    [TestMethod]
    public async Task ContextIsRestoredFromOrleansStorageAfterReactivation()
    {
        var payloads = Channel.CreateUnbounded<UserPayload?>();
        var ports = GetFreeTcpPorts(2);
        var clusterId = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                services.AddStateflows(stateflows => stateflows
                    .AddStateMachines(machines => machines.AddStateMachine(
                        "persisted-machine",
                        machine => machine
                            .AddInitialState("idle", state => state
                                .AddTransition<StorePayload>("waiting", transition => transition
                                    .AddEffect(c => c.Behavior.Values.SetAsync("payload", c.Event.Payload))))
                            .AddState("waiting", state => state
                                .AddTransition<LongDelay>("expired")
                                .AddInternalTransition<ReadPayload>(transition => transition
                                    .AddEffect(async c =>
                                    {
                                        var (success, payload) = await c.Behavior.Values.TryGetAsync<UserPayload>("payload");
                                        payloads.Writer.TryWrite(success ? payload : null);
                                    })))
                            .AddState("expired")))
                    );
            })
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], null, clusterId, clusterId)
                .AddMemoryGrainStorageAsDefault()
                .UseInMemoryReminderService()
                .AddStateflowsRuntime()
            )
            .Build();
        try
        {
            await host.StartAsync();
            using var scope = host.Services.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IStateMachineLocator>();
            Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("persisted-machine", "one"), out var machine));
            using (machine)
            {
                var stored = new UserPayload { Text = "persisted", Numbers = [4, 2] };
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new StorePayload { Payload = stored })).Status);

                var management = host.Services.GetRequiredService<IGrainFactory>().GetGrain<IManagementGrain>(0);
                await management.ForceActivationCollection(TimeSpan.Zero);
                var statistics = await management.GetSimpleGrainStatistics();
                Assert.IsFalse(
                    statistics.Any(s => s.GrainType.Contains(nameof(StateflowsBehavior)) && s.ActivationCount > 0),
                    "Behavior grains must be deactivated, so the context is read back from storage.");

                Assert.AreEqual("waiting", (await machine.GetStatusAsync()).Response.CurrentStates.Value);
                Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new ReadPayload())).Status);
                Assert.IsTrue(payloads.Reader.TryRead(out var restored));
                Assert.IsNotNull(restored);
                Assert.AreEqual(stored.Text, restored.Text);
                CollectionAssert.AreEqual(stored.Numbers, restored.Numbers);
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static int[] GetFreeTcpPorts(int count)
    {
        var listeners = new TcpListener[count];
        var ports = new int[count];
        try
        {
            for (var i = 0; i < count; i++)
            {
                listeners[i] = new TcpListener(IPAddress.Loopback, 0);
                listeners[i].Start();
                ports[i] = ((IPEndPoint)listeners[i].LocalEndpoint).Port;
            }
        }
        finally
        {
            foreach (var listener in listeners)
            {
                listener?.Stop();
            }
        }
        return ports;
    }

    public sealed class UserPayload
    {
        public string Text { get; set; } = string.Empty;
        public List<int> Numbers { get; set; } = [];
    }

    public sealed class StorePayload
    {
        public UserPayload Payload { get; set; } = new();
    }

    public sealed class ReadPayload;

    public sealed class LongDelay : DelayEvent
    {
        protected override TimeSpan Delay => TimeSpan.FromHours(1);

        protected override DateTime GetTriggerTime(DateTime startedAt) => startedAt.Add(Delay);
    }
}
