using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Utilities;
using StateMachine.IntegrationTests.Utils;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public class HostedObservation : StateflowsTestClass
{
    private sealed record Ping;
    private sealed record Leave;
    private sealed record Finish;
    private readonly ConcurrentQueue<(string Operation, string Id, Guid EventId)> deliveries = new();
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<BehaviorId> selectedGuards = new();
    private readonly ConcurrentQueue<BehaviorId> selectedEffects = new();
    private readonly ConcurrentQueue<BehaviorId> selectedStateSites = new();
    private readonly TaskCompletionSource selectedEntry = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource firstEffect = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource secondEffect = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource activityEffect = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource deferralGuard = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource allStateSites = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BehaviorId entryId;
    private BehaviorId activityGuardId;
    private BehaviorId activityEffectId;
    private BehaviorId deferralGuardId;
    private int guardSelections;

    [TestInitialize] public override void Initialize() => base.Initialize();
    [TestCleanup] public override void Cleanup() { release.TrySetResult(); base.Cleanup(); }

    protected override void InitializeStateflows(IStateflowsBuilder builder) => builder.AddStateMachines(machines => machines
        .AddStateMachine("hosted-observation", machine => machine
            .AddObserver((_, _) => new Recorder(this))
            .AddInitialState("active", state => state
                .AddDoActivity(activity => activity.AddAcceptEventAction<Ping>(async _ =>
                {
                    entered.TrySetResult();
                    await release.Task;
                }))
                .AddTransition<Leave>("done"))
            .AddState("done"))
        .AddStateMachine("behavior-metadata", machine => machine
            .AddInitialState("source", state => state
                .AddOnEntryAction(_ => Task.CompletedTask)
                .AddTransition<Ping>("target", transition => transition
                    .AddGuardExpression(expression => expression.AddOrExpression(branch => branch
                        .AddGuard(_ => false)
                        .AddGuardAction(context => { context.Output(true); return Task.CompletedTask; })))
                    .AddEffectAction(_ => Task.CompletedTask)))
            .AddState("target"))
        .AddStateMachine("selected-embeddings", machine => machine
            .AddInitialState("active", state => state
                .AddOnEntryAction(context =>
                {
                    entryId = context.Behavior.Id;
                    selectedEntry.TrySetResult();
                    return Task.CompletedTask;
                }, null, context => Task.FromResult((string)context.Headers!["key"]))
                .AddInternalTransition<Ping>(transition => transition
                    .AddGuardAction(context =>
                    {
                        selectedGuards.Enqueue(context.Behavior.Id);
                        context.Output(true);
                        return Task.CompletedTask;
                    }, null, context =>
                    {
                        Interlocked.Increment(ref guardSelections);
                        return Task.FromResult((string)context.Headers!["key"]);
                    })
                    .AddEffectAction(context =>
                    {
                        selectedEffects.Enqueue(context.Behavior.Id);
                        if (selectedEffects.Count == 1) firstEffect.TrySetResult();
                        if (selectedEffects.Count == 2) secondEffect.TrySetResult();
                        return Task.CompletedTask;
                    }, null, context => Task.FromResult((string)context.Headers!["key"])))))
        .AddStateMachine("selected-activities", machine => machine
            .AddInitialState("active", state => state
                .AddTransition<Ping>("done", transition => transition
                    .AddGuardActivity(activity => activity
                        .AddAcceptEventAction<Ping>(context =>
                        {
                            activityGuardId = context.Behavior.Id;
                            context.Output(true);
                            return Task.CompletedTask;
                        }, node => node.AddFlow<bool, OutputPin<bool>>())
                        .AddOutputPin<bool>(), context => Task.FromResult((string)context.Headers!["key"]))
                    .AddEffectActivity(activity => activity
                        .AddInputPin<Ping>(pin => pin.AddFlow("work"))
                        .AddAction("work", context =>
                        {
                            activityEffectId = context.Behavior.Id;
                            activityEffect.TrySetResult();
                            return Task.CompletedTask;
                        }), context => Task.FromResult((string)context.Headers!["key"]))))
            .AddState("done"))
        .AddStateMachine("selected-deferral", machine => machine
            .AddInitialState("active", state => state
                .AddDeferredEvent<Ping>(rule => rule.AddGuardAction(context =>
                {
                    deferralGuardId = context.Behavior.Id;
                    context.Output(true);
                    deferralGuard.TrySetResult();
                    return Task.CompletedTask;
                }, null, context => Task.FromResult((string)context.Headers!["key"])))))
        .AddStateMachine("selected-state-sites", machine => machine
            .AddInitialCompositeState("active", state => state
                .AddOnInitializeAction(RecordStateSite, null, _ => Task.FromResult("same"))
                .AddOnInitializeAction(RecordStateSite, null, _ => Task.FromResult("same"))
                .AddOnFinalizeAction(RecordStateSite, null, _ => Task.FromResult("same"))
                .AddOnFinalizeAction(RecordStateSite, null, _ => Task.FromResult("same"))
                .AddOnExitAction(RecordStateSite, null, _ => Task.FromResult("same"))
                .AddOnExitAction(RecordStateSite, null, _ => Task.FromResult("same"))
                .AddTransition<Leave>("done")
                .AddInitialState("inside", inside => inside.AddTransition<Finish>("inner-final"))
                .AddFinalState("inner-final"))
            .AddState("done")));

    private Task RecordStateSite(Stateflows.Actions.Context.Interfaces.IActionDelegateContext context)
    {
        selectedStateSites.Enqueue(context.Behavior.Id);
        if (selectedStateSites.Count == 6) allStateSites.TrySetResult();
        return Task.CompletedTask;
    }

    [TestMethod]
    public async Task HostedScopesIdentifySchedulingWithoutWaitingForChildCompletion()
    {
        var metadata = new Metadata();
        await ServiceProvider.GetRequiredService<IStateMachinesRegister>()
            .VisitStateMachineAsync("hosted-observation", 1, metadata);
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("hosted-observation", "test"), out var machine));
        await machine.SendAsync(new Initialize());
        var delivery = new Ping().ToEventHolder();
        var forwarded = await delivery.SendAsync(machine).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(EventStatus.Forwarded, forwarded.Status);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(release.Task.IsCompleted);
        release.TrySetResult();
        await machine.SendAsync(new Leave());
        CollectionAssert.AreEqual(new[] { "initialize", "forward", "finalize" },
            deliveries.Select(item => item.Operation).ToArray());
        Assert.IsTrue(deliveries.All(item => item.Id == metadata.HostedId));
        Assert.AreEqual(delivery.Id, deliveries.Single(item => item.Operation == "forward").EventId);
    }

    [TestMethod]
    public async Task AnonymousBehaviorHelpersHaveRelationshipsIncludingNestedGuards()
    {
        var metadata = new Metadata();
        await ServiceProvider.GetRequiredService<IStateMachinesRegister>()
            .VisitStateMachineAsync("behavior-metadata", 1, metadata);
        Assert.HasCount(2, metadata.Actions);
        Assert.HasCount(1, metadata.Guards);
        Assert.IsTrue(metadata.Guards.Single().Contains("/guard:0/0/1", StringComparison.Ordinal));
        Assert.AreEqual(0, metadata.Typed);
    }

    [TestMethod]
    public async Task SelectorUsesHeaderForEntryGuardsAndEffectsWithoutRepeatingOnGuardReplay()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("selected-embeddings", "owner"), out var machine));
        using (machine)
        {
            var headers = new Dictionary<string, object> { ["key"] = "stable" };
            await machine.SendAsync(new Initialize(), headers);
            await selectedEntry.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await machine.SendAsync(new Ping(), headers);
            await firstEffect.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await machine.SendAsync(new Ping(), headers);
            await secondEffect.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.AreEqual("owner:stable", entryId.Instance);
        Assert.AreEqual(2, guardSelections);
        Assert.HasCount(2, selectedGuards);
        Assert.HasCount(2, selectedEffects);
        Assert.AreEqual(selectedGuards.First(), selectedGuards.Last());
        Assert.AreEqual(selectedEffects.First(), selectedEffects.Last());
        Assert.AreEqual("owner:stable", selectedGuards.First().Instance);
        Assert.AreEqual("owner:stable", selectedEffects.First().Instance);
        Assert.AreNotEqual(selectedGuards.First(), selectedEffects.First());
    }

    [TestMethod]
    public async Task SelectorAppliesToEmbeddedActivityGuardAndEffect()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("selected-activities", "owner"), out var machine));
        using (machine)
        {
            await machine.SendAsync(new Initialize());
            await machine.SendAsync(new Ping(), new Dictionary<string, object> { ["key"] = "case" });
            await activityEffect.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.AreEqual("owner:case", activityGuardId.Instance);
        Assert.AreEqual("owner:case", activityEffectId.Instance);
        Assert.AreNotEqual(activityGuardId, activityEffectId);
    }

    [TestMethod]
    public async Task SelectorAppliesToEmbeddedDeferralGuard()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("selected-deferral", "owner"), out var machine));
        using (machine)
        {
            await machine.SendAsync(new Initialize());
            await machine.SendAsync(new Ping(), new Dictionary<string, object> { ["key"] = "deferred" });
            await deferralGuard.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.AreEqual("owner:deferred", deferralGuardId.Instance);
    }

    [TestMethod]
    public async Task MultipleStateEmbeddingSitesHaveDistinctRegistrations()
    {
        Assert.IsTrue(StateMachineLocator.TryLocateStateMachine(new StateMachineId("selected-state-sites", "owner"), out var machine));
        using (machine)
        {
            await machine.SendAsync(new Initialize());
            await machine.SendAsync(new Finish());
            await machine.SendAsync(new Leave());
            await allStateSites.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.HasCount(6, selectedStateSites);
        Assert.AreEqual(6, selectedStateSites.Distinct().Count());
        Assert.IsTrue(selectedStateSites.All(id => id.Instance == "owner:same"));
    }

    private sealed class Metadata : StateMachineVisitor
    {
        public string? HostedId;
        public List<string> Actions { get; } = [];
        public List<string> Guards { get; } = [];
        public int Typed;
        public override Task HostedBehaviorAddedAsync(string id, string name, int version, string vertexId, BehaviorClass behavior)
        { HostedId = id; return Task.CompletedTask; }
        public override Task ActionBehaviorAddedAsync(string id, string name, int version, BehaviorClass behavior)
        { Actions.Add(id); return Task.CompletedTask; }
        public override Task GuardBehaviorAddedAsync(string id, string name, int version, BehaviorClass behavior)
        { Guards.Add(id); return Task.CompletedTask; }
        public override Task ActionTypeAddedAsync<TImplementation>(string id, string name, int version)
        { Typed++; return Task.CompletedTask; }
        public override Task GuardTypeAddedAsync<TImplementation>(string id, string name, int version)
        { Typed++; return Task.CompletedTask; }
    }

    private sealed class Recorder(HostedObservation owner) : StateMachineObserver
    {
        private async Task Observe(string operation, IHostedBehaviorObservationContext context, Func<Task> next)
        {
            await next();
            owner.deliveries.Enqueue((operation, context.Identifier, context.EventId));
        }
        public override Task OnHostedBehaviorInitializeAsync(IHostedBehaviorObservationContext context, Func<Task> next)
            => Observe("initialize", context, next);
        public override Task OnHostedBehaviorEventForwardAsync(IHostedBehaviorObservationContext context, Func<Task> next)
            => Observe("forward", context, next);
        public override Task OnHostedBehaviorFinalizeAsync(IHostedBehaviorObservationContext context, Func<Task> next)
            => Observe("finalize", context, next);
    }
}
