using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Stateflows;
using Stateflows.Actions;
using Stateflows.Activities;
using Stateflows.Activities.Registration.Interfaces;
using Stateflows.Common;
using Stateflows.Common.Registration.Interfaces;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.StateMachines;

namespace Stateflows.ResetTests;

internal sealed class ResetNestingScenarios
{
    public sealed class Check;
    public sealed class CheckActivity;
    public sealed class DeferAction;
    public sealed class DeferActivity;
    public sealed class FinishInner;
    public sealed class Leave;
    public sealed class Finish;
    public sealed class Repeat;

    public interface IResetEntity
    {
        [Field(FieldAccess.Get | FieldAccess.Set)]
        int Count { get; set; }
    }

    public sealed class TypedDoAction : IAction
    {
        public Task ExecuteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class TypedDoActivity : IActivity
    {
        public static void Build(IActivityBuilder builder)
            => builder.AddAcceptEventAction<Check>(_ => Task.CompletedTask);
    }

    public sealed class TypedSubmachine : IStateMachine
    {
        public static void Build(IStateMachineBuilder builder)
            => builder.AddInitialState("inside");
    }

    private static readonly string[] LifecycleSites =
    [
        "initialize-action", "initialize-activity", "entry-action", "entry-activity",
        "finalize-action", "finalize-activity", "exit-action", "exit-activity",
        "guard-action", "guard-activity", "deferral-action", "deferral-activity",
        "effect-action", "effect-activity"
    ];

    private readonly ConcurrentDictionary<string, TaskCompletionSource<BehaviorId>> observed = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<bool>> existingValues = new();
    private int repeatedActions;
    private int repeatedActivities;

    private TaskCompletionSource<BehaviorId> Site(string name)
        => observed.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    private async Task RecordAsync(string name, IBehaviorContext behavior)
    {
        var (exists, _) = await behavior.Values.TryGetAsync<string>("value");
        existingValues.GetOrAdd(name, _ => new()).Enqueue(exists);
        await behavior.Values.SetAsync("value", name);
        Site(name).TrySetResult(behavior.Id);
    }

    private ReactiveActivityBuildAction StateActivity(string name)
        => activity => activity
            .AddInitial(initial => initial.AddControlFlow("work"))
            .AddAction("work", context => RecordAsync(name, context.Behavior));

    public void Register(IStateflowsBuilder builder)
    {
        builder.AddStateMachines(machines => machines
            .AddStateMachine("reset-lifecycle-sites", machine => machine
                .AddFinalizationResetPolicy()
                .AddInitialCompositeState("active", state => state
                    .AddOnInitializeAction(context => RecordAsync("initialize-action", context.Behavior))
                    .AddOnInitializeActivity(StateActivity("initialize-activity"))
                    .AddOnEntryAction(context => RecordAsync("entry-action", context.Behavior))
                    .AddOnEntryActivity(StateActivity("entry-activity"))
                    .AddOnFinalizeAction(context => RecordAsync("finalize-action", context.Behavior))
                    .AddOnFinalizeActivity(StateActivity("finalize-activity"))
                    .AddOnExitAction(context => RecordAsync("exit-action", context.Behavior))
                    .AddOnExitActivity(StateActivity("exit-activity"))
                    .AddInternalTransition<Check>(transition => transition
                        .AddGuardAction(async context =>
                        {
                            await RecordAsync("guard-action", context.Behavior);
                            context.Output(false);
                        }))
                    .AddInternalTransition<CheckActivity>(transition => transition
                        .AddGuardActivity(activity => activity
                            .AddAcceptEventAction<CheckActivity>(async context =>
                            {
                                await RecordAsync("guard-activity", context.Behavior);
                                context.Output(false);
                            }, node => node.AddFlow<bool, OutputPin<bool>>())
                            .AddOutputPin<bool>()))
                    .AddDeferredEvent<DeferAction>(rule => rule.AddGuardAction(async context =>
                    {
                        await RecordAsync("deferral-action", context.Behavior);
                        context.Output(false);
                    }))
                    .AddDeferredEvent<DeferActivity>(rule => rule.AddGuardActivity(activity => activity
                        .AddAcceptEventAction<DeferActivity>(async context =>
                        {
                            await RecordAsync("deferral-activity", context.Behavior);
                            context.Output(false);
                        }, node => node.AddFlow<bool, OutputPin<bool>>())
                        .AddOutputPin<bool>()))
                    .AddTransition<Leave>("waiting", transition => transition
                        .AddEffectAction(context => RecordAsync("effect-action", context.Behavior))
                        .AddEffectActivity(activity => activity
                            .AddInputPin<Leave>(pin => pin.AddFlow("work"))
                            .AddAction("work", context => RecordAsync("effect-activity", context.Behavior))))
                    .AddInitialState("inside", inner => inner.AddTransition<FinishInner>("inner-final"))
                    .AddFinalState("inner-final"))
                .AddState("waiting", state => state.AddTransition<Finish>("final"))
                .AddFinalState("final"))
            .AddStateMachine("reset-do-action", machine => machine
                .AddInitialState("active", state => state
                    .AddDoAction(context => RecordAsync("do-action", context.Behavior))))
            .AddStateMachine("reset-typed-do-action", machine => machine
                .AddInitialState("active", state => state.AddDoAction<TypedDoAction>()))
            .AddStateMachine("reset-typed-do-activity", machine => machine
                .AddInitialState("active", state => state.AddDoActivity<TypedDoActivity>()))
            .AddStateMachine("reset-typed-submachine", machine => machine
                .AddInitialState("active", state => state.AddSubmachine<TypedSubmachine>()))
            .AddStateMachine("reset-default-action-guard", machine => machine
                .AddInitialState("active", state => state
                    .AddDefaultTransition("waiting", transition => transition
                        .AddGuardAction(async context =>
                        {
                            await RecordAsync("default-guard-action", context.Behavior);
                            context.Output(false);
                        })))
                .AddState("waiting"))
            .AddStateMachine("reset-default-activity-guard", machine => machine
                .AddInitialState("active", state => state
                    .AddDefaultTransition("waiting", transition => transition
                        .AddGuardActivity(activity => activity
                            .AddAcceptEventAction<Completion>(async context =>
                            {
                                await RecordAsync("default-guard-activity", context.Behavior);
                                context.Output(false);
                            }, node => node.AddFlow<bool, OutputPin<bool>>())
                            .AddOutputPin<bool>())))
                .AddState("waiting"))
            .AddStateMachine("reset-default-effects", machine => machine
                .AddInitialState("active", state => state
                    .AddDefaultTransition("waiting", transition => transition
                        .AddEffectAction(context => RecordAsync("default-effect-action", context.Behavior))
                        .AddEffectActivity(activity => activity
                            .AddInputPin<Completion>(pin => pin.AddFlow("work"))
                            .AddAction("work", context => RecordAsync("default-effect-activity", context.Behavior)))))
                .AddState("waiting"))
            .AddStateMachine("reset-repeated-effects", machine => machine
                .AddInitialState("active", state => state
                    .AddInternalTransition<Repeat>(transition => transition
                        .AddEffectAction(context => RecordAsync(
                            $"repeat-action-{Interlocked.Increment(ref repeatedActions)}", context.Behavior))
                        .AddEffectActivity(activity => activity
                            .AddInputPin<Repeat>(pin => pin.AddFlow("work"))
                            .AddAction("work", context => RecordAsync(
                                $"repeat-activity-{Interlocked.Increment(ref repeatedActivities)}", context.Behavior))))))
            .AddStateMachine("reset-nested-activities", machine => machine
                .AddInitialState("active", state => state.AddDoActivity(activity => activity
                    .AddInitial(initial => initial.AddControlFlow("call-action"))
                    .AddActionBehavior("call-action", context => RecordAsync("activity-action", context.Behavior),
                        node => node.AddControlFlow("call-activity"))
                    .AddActivityBehavior("call-activity", child => child
                        .AddEntity<IResetEntity>("counter")
                        .AddInitial(initial => initial.AddControlFlow("work"))
                        .AddAction("work", async context =>
                        {
                            if (!await context.Behavior.TrySetFieldAsync("counter", nameof(IResetEntity.Count), 7))
                                throw new InvalidOperationException("Failed to initialize nested activity entity.");
                            var id = context.Behavior.Id;
                            Site("activity-entity").TrySetResult(new EntityId($"{id.Name}.entity.counter", id.Instance));
                            await RecordAsync("activity-activity", context.Behavior);
                        }, node => node.AddControlFlow("deep-action"))
                        .AddActionBehavior("deep-action", context => RecordAsync("deep-action", context.Behavior),
                            node => node.AddControlFlow<FinalNode>())
                        .AddFinal(), node => node.AddControlFlow<FinalNode>())
                    .AddFinal()))));
    }

    private static readonly Dictionary<string, object> NoImplicitInitialization = new()
    {
        [EventHeaderNames.NoImplicitInitialization] = true
    };

    private async Task<IBehavior> GetObservedAsync(IBehaviorLocator locator, string site)
    {
        var id = await Site(site).Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.IsTrue(locator.TryLocateBehavior(id, out var behavior), $"Cannot locate {site}: {id}");
        var result = await behavior.GetStatusAsync(NoImplicitInitialization);
        Assert.IsNotNull(result.Response, $"{site}: {result.Status}");
        Assert.IsTrue(result.Response.BehaviorStatus is BehaviorStatus.Initialized or BehaviorStatus.Finalized, site);
        return behavior;
    }

    private static async Task AssertResetAsync(IBehavior behavior, string site)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var result = await behavior.GetStatusAsync(NoImplicitInitialization).WaitAsync(timeout.Token);
            Assert.IsNotNull(result.Response, $"{site}: {result.Status}");
            if (result.Response.BehaviorStatus == BehaviorStatus.NotInitialized)
                return;
            await Task.Delay(20, timeout.Token);
        }
    }

    private static void AssertGuardDelivery(SendResult result)
        => Assert.IsTrue(result.Status is EventStatus.Consumed or EventStatus.NotConsumed or
            EventStatus.Deferred or EventStatus.Forwarded, $"Guard event returned {result.Status}.");

    public async Task CheckLifecycleAsync(IBehaviorLocator locator, bool finalization)
    {
        Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("reset-lifecycle-sites", "one"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            _ = await Site("initialize-action").Task.WaitAsync(TimeSpan.FromSeconds(15));
            _ = await Site("initialize-activity").Task.WaitAsync(TimeSpan.FromSeconds(15));
            _ = await Site("entry-action").Task.WaitAsync(TimeSpan.FromSeconds(15));
            _ = await Site("entry-activity").Task.WaitAsync(TimeSpan.FromSeconds(15));
            AssertGuardDelivery(await machine.SendAsync(new Check()));
            using (await GetObservedAsync(locator, "guard-action")) { }
            AssertGuardDelivery(await machine.SendAsync(new CheckActivity()));
            using (await GetObservedAsync(locator, "guard-activity")) { }
            AssertGuardDelivery(await machine.SendAsync(new DeferAction()));
            using (await GetObservedAsync(locator, "deferral-action")) { }
            AssertGuardDelivery(await machine.SendAsync(new DeferActivity()));
            using (await GetObservedAsync(locator, "deferral-activity")) { }
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new FinishInner())).Status);
            _ = await Site("finalize-action").Task.WaitAsync(TimeSpan.FromSeconds(15));
            _ = await Site("finalize-activity").Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Leave())).Status);

            var children = new List<(string Site, IBehavior Behavior)>();
            try
            {
                foreach (var site in LifecycleSites)
                    children.Add((site, await GetObservedAsync(locator, site)));

                if (finalization)
                {
                    Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Finish())).Status);
                    await AssertResetAsync(machine, "machine");
                }
                else
                    Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync(ResetMode.KeepVersionAndSubscriptions)).Status);

                foreach (var child in children)
                    await AssertResetAsync(child.Behavior, child.Site);

                foreach (var child in children.Where(child => child.Behavior.Id.Type == BehaviorType.Action ||
                    child.Site is "initialize-activity" or "entry-activity" or "finalize-activity" or "exit-activity"))
                {
                    var result = await child.Behavior.SendAsync(new Initialize());
                    Assert.IsTrue(result.Status is EventStatus.Consumed or EventStatus.Initialized, child.Site);
                    CollectionAssert.AreEqual(new[] { false, false }, existingValues[child.Site].ToArray(), child.Site);
                }
            }
            finally
            {
                foreach (var child in children)
                    child.Behavior.Dispose();
            }
        }
    }

    public async Task CheckHostedAndNestedAsync(IBehaviorLocator locator)
    {
        Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("reset-do-action", "one"), out var doMachine));
        using (doMachine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await doMachine.SendAsync(new Initialize())).Status);
            using var child = await GetObservedAsync(locator, "do-action");
            Assert.AreEqual(EventStatus.Consumed, (await doMachine.ResetAsync()).Status);
            await AssertResetAsync(child, "do-action");
        }

        Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("reset-nested-activities", "one"), out var machine));
        Assert.IsTrue(locator.TryLocateBehavior(new ActivityId("reset-nested-activities.active.do", "one"), out var activity));
        using (machine)
        using (activity)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            _ = await Site("deep-action").Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while ((await activity.GetStatusAsync(NoImplicitInitialization).WaitAsync(timeout.Token)).Response.BehaviorStatus != BehaviorStatus.Finalized)
                await Task.Delay(20, timeout.Token);

            using var nestedAction = await GetObservedAsync(locator, "activity-action");
            using var nestedActivity = await GetObservedAsync(locator, "activity-activity");
            using var deepAction = await GetObservedAsync(locator, "deep-action");
            using var nestedEntity = await GetObservedAsync(locator, "activity-entity");
            Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync()).Status);
            await AssertResetAsync(activity, "do-activity");
            await AssertResetAsync(nestedAction, "activity-action");
            await AssertResetAsync(nestedActivity, "activity-activity");
            await AssertResetAsync(deepAction, "deep-action");
            await AssertResetAsync(nestedEntity, "activity-entity");
        }
    }

    public async Task CheckDefaultTransitionsAsync(IBehaviorLocator locator)
    {
        foreach (var (machineName, sites) in new[]
        {
            ("reset-default-action-guard", new[] { "default-guard-action" }),
            ("reset-default-activity-guard", new[] { "default-guard-activity" }),
            ("reset-default-effects", new[] { "default-effect-action", "default-effect-activity" })
        })
        {
            Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId(machineName, "one"), out var machine));
            using (machine)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                var children = new List<IBehavior>();
                try
                {
                    foreach (var site in sites)
                        children.Add(await GetObservedAsync(locator, site));
                    Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync()).Status);
                    for (var index = 0; index < sites.Length; index++)
                        await AssertResetAsync(children[index], sites[index]);
                }
                finally
                {
                    foreach (var child in children)
                        child.Dispose();
                }
            }
        }
    }

    public async Task CheckTypedHostedAsync(IBehaviorLocator locator)
    {
        foreach (var (parentId, childId) in new (StateMachineId, BehaviorId)[]
        {
            (new StateMachineId("reset-typed-do-action", "one"), new ActionId("reset-typed-do-action.active.do", "one")),
            (new StateMachineId("reset-typed-do-activity", "one"), new ActivityId("reset-typed-do-activity.active.do", "one")),
            (new StateMachineId("reset-typed-submachine", "one"), new StateMachineId("reset-typed-submachine.active.submachine", "one"))
        })
        {
            Assert.IsTrue(locator.TryLocateBehavior(parentId, out var machine));
            Assert.IsTrue(locator.TryLocateBehavior(childId, out var child));
            using (machine)
            using (child)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while ((await child.GetStatusAsync(NoImplicitInitialization).WaitAsync(timeout.Token)).Response.BehaviorStatus != BehaviorStatus.Initialized)
                    await Task.Delay(20, timeout.Token);
                Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync()).Status);
                await AssertResetAsync(child, childId.ToString());
            }
        }
    }

    public async Task CheckRepeatedEffectsAsync(IBehaviorLocator locator)
    {
        Assert.IsTrue(locator.TryLocateBehavior(new StateMachineId("reset-repeated-effects", "one"), out var machine));
        using (machine)
        {
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var children = new List<IBehavior>();
            try
            {
                for (var index = 1; index <= 2; index++)
                {
                    Assert.AreEqual(EventStatus.Consumed, (await machine.SendAsync(new Repeat())).Status);
                    children.Add(await GetObservedAsync(locator, $"repeat-action-{index}"));
                    children.Add(await GetObservedAsync(locator, $"repeat-activity-{index}"));
                }
                Assert.AreNotEqual(children[0].Id, children[2].Id);
                Assert.AreNotEqual(children[1].Id, children[3].Id);
                Assert.AreEqual(EventStatus.Consumed, (await machine.ResetAsync()).Status);
                foreach (var child in children)
                    await AssertResetAsync(child, child.Id.ToString());
            }
            finally
            {
                foreach (var child in children)
                    child.Dispose();
            }
        }
    }
}
