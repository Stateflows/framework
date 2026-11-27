using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Activities;
using Stateflows.Actions;
using Stateflows.Activities.Context.Classes;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using StateMachine.IntegrationTests.Utils;

namespace Activity.IntegrationTests.Tests;

[TestClass]
public sealed class BehaviorOutputs : StateflowsTestClass
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private readonly TaskCompletionSource entered = Signal();
    private readonly TaskCompletionSource release = Signal();
    private readonly TaskCompletionSource received = Signal();
    private readonly TaskCompletionSource completed = Signal();
    private readonly TaskCompletionSource secondReceived = Signal();
    private readonly ConcurrentQueue<int> values = new();
    private string? failure;
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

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
        builder.AddActions(actions => actions.AddAction("double", context =>
        {
            foreach (var value in context.GetTokensOfType<int>())
                context.Output(value * 2);
            return Task.CompletedTask;
        }));
        builder.AddActivities(activities =>
        {
            activities.AddActivity("reject-input", activity => activity.AddInputPin<string>(_ => { }));
            activities.AddActivity("rejected-caller", activity => activity
                .AddInitial(node => node.AddControlFlow("input"))
                .AddAction("input", context => { context.Output(1); return Task.CompletedTask; },
                    node => node.AddFlow<int>("call"))
                .AddActivityBehavior("call", "reject-input", node => node
                    .AddExceptionHandler<InvalidOperationException>(context =>
                    {
                        failure = context.Exception.Message;
                        completed.TrySetResult();
                        return Task.CompletedTask;
                    })));
            activities.AddActivity("queue-caller", activity => activity
                .AddInputPin<int>(pin => pin.AddFlow("call"))
                .AddActivityBehavior("call", "buffered", node => node.AddFlow<int>("sink"))
                .AddAction("sink", context =>
                {
                    foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                    if (values.Count == 2) secondReceived.TrySetResult();
                    return Task.CompletedTask;
                }));
            foreach (var streaming in new[] { false, true })
            {
                var name = streaming ? "streamed" : "buffered";
                activities.AddActivity(name, activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("produce"))
                    .AddAction("produce", context =>
                    {
                        context.PassTokensOfTypeOn<int>();
                        return Task.CompletedTask;
                    }, node => node.AddFlow<int, OutputPin<int>>().AddControlFlow("block"))
                    .AddOutputPin<int>(pin => pin.SetStreaming(streaming))
                    .AddAction("block", async _ =>
                    {
                        entered.TrySetResult();
                        await release.Task.WaitAsync(Deadline);
                    }));
                activities.AddActivity($"caller-{name}", activity => activity
                    .AddInitial(node => node.AddControlFlow("input"))
                    .AddAction("input", context =>
                    {
                        context.Output(42);
                        return Task.CompletedTask;
                    }, node => node.AddFlow<int>("call"))
                    .AddActivityBehavior("call", name, node => node.AddFlow<int>("sink").AddControlFlow("done"))
                    .AddAction("sink", context =>
                    {
                        foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                        received.TrySetResult();
                        return Task.CompletedTask;
                    })
                    .AddAction("done", _ =>
                    {
                        completed.TrySetResult();
                        return Task.CompletedTask;
                    }));
            }
            activities.AddActivity("action-caller", activity => activity
                .AddInitial(node => node.AddControlFlow("input"))
                .AddAction("input", context => { context.Output(21); return Task.CompletedTask; },
                    node => node.AddFlow<int>("call"))
                .AddActionBehavior("call", "double", node => node.AddFlow<int>("sink"))
                .AddAction("sink", context =>
                {
                    foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                    received.TrySetResult();
                    return Task.CompletedTask;
                }));
            activities.AddActivity("empty-child", activity => activity.AddAcceptEventAction<Later>(node => node
                .AddFlow<int, OutputPin<int>>()).AddOutputPin<int>());
            activities.AddActivity("empty-caller", activity => activity
                .AddInitial(node => node.AddControlFlow("call"))
                .AddActivityBehavior("call", "empty-child", node => node.AddControlFlow("done"))
                .AddAction("done", _ => { completed.TrySetResult(); return Task.CompletedTask; }));
        });
    }

    private IActivityBehavior Locate(string name)
    {
        Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId(name, "a"), out var activity));
        return activity;
    }

    [TestMethod]
    public async Task BufferedOutputResumesPersistedCallerOnlyAfterCalleeQuiescence()
    {
        using var caller = Locate("caller-buffered");
        Assert.AreEqual(EventStatus.Initialized, (await caller.SendAsync(new Initialize()).WaitAsync(Deadline)).Status);
        await entered.Task.WaitAsync(Deadline);
        Assert.IsFalse(received.Task.IsCompleted);
        Assert.IsFalse(completed.Task.IsCompleted);

        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
        var context = StateflowsJsonConverter.Clone(await storage.HydrateAsync(caller.Id));
        Assert.HasCount(1, new RootContext(context).PendingBehaviorCalls);
        Assert.AreEqual(BehaviorStatus.Initialized, (await caller.GetStatusAsync().WaitAsync(Deadline)).Response.BehaviorStatus);

        release.TrySetResult();
        await completed.Task.WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { 42 }, values.ToArray());
    }

    [TestMethod]
    public async Task StreamingOutputInterleavesBeforeCalleeQuiescenceButControlWaits()
    {
        using var caller = Locate("caller-streamed");
        await caller.SendAsync(new Initialize()).WaitAsync(Deadline);
        await entered.Task.WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        Assert.IsFalse(completed.Task.IsCompleted);
        CollectionAssert.AreEqual(new[] { 42 }, values.ToArray());
        release.TrySetResult();
        await completed.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { 42 }, values.ToArray());
    }

    [TestMethod]
    public async Task ActionBehaviorReturnsItsTokensToInvokingNode()
    {
        using var caller = Locate("action-caller");
        await caller.SendAsync(new Initialize()).WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { 42 }, values.ToArray());
    }

    [TestMethod]
    public async Task QuiescentChildWithoutOutputCompletesCallWithoutFinalizingChild()
    {
        using var caller = Locate("empty-caller");
        await caller.SendAsync(new Initialize()).WaitAsync(Deadline);
        await completed.Task.WaitAsync(Deadline);
        Assert.IsEmpty(values);
    }

    [TestMethod]
    public async Task ArrivalsWhileAwaitingOutputRemainQueuedForTheNextCall()
    {
        using var caller = Locate("queue-caller");
        await caller.SendInputAsync(1).WaitAsync(Deadline);
        await entered.Task.WaitAsync(Deadline);
        await caller.SendInputAsync(2).WaitAsync(Deadline);
        Assert.IsEmpty(values);
        release.TrySetResult();
        await secondReceived.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { 1, 2 }, values.ToArray());
    }

    [TestMethod]
    public async Task ReorderedSystemOutputsArePersistedAndDrainedBeforeCompletion()
    {
        using var caller = Locate("caller-buffered");
        await caller.SendAsync(new Initialize()).WaitAsync(Deadline);
        await entered.Task.WaitAsync(Deadline);
        ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId =
            ServiceProvider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        var storage = ServiceProvider.GetRequiredService<IStateflowsStorage>();
        var pending = new RootContext(await storage.HydrateAsync(caller.Id)).PendingBehaviorCalls.Single();
        var headers = new Dictionary<string, object> { [EventHeaderNames.Stream] = true };
        var processor = ServiceProvider.GetServices<IEventProcessor>().OfType<Stateflows.Activities.Engine.Processor>().Single();
        Task<EventStatus> DeliverAsync(BehaviorOutput message, BehaviorId sender)
        {
            var holder = new EventHolder<BehaviorOutput> { Payload = message, SenderId = sender, Headers = headers };
            return processor.ProcessLocalEventAsync(caller.Id, holder, []);
        }
        var completion = new BehaviorOutput { CallId = pending.Id, Sequence = 1, Completed = true };
        Assert.AreEqual(EventStatus.Consumed, await DeliverAsync(completion, pending.BehaviorId));
        Assert.IsFalse(completed.Task.IsCompleted);

        var wrongSender = new ActivityId("buffered", "wrong");
        var output = new BehaviorOutput { CallId = pending.Id, Tokens = [7.ToTokenHolder()] };
        Assert.AreEqual(EventStatus.Rejected, await DeliverAsync(output, wrongSender));
        Assert.AreEqual(EventStatus.Consumed, await DeliverAsync(output, pending.BehaviorId));
        await completed.Task.WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { 7 }, values.ToArray());
    }

    [TestMethod]
    public async Task RejectedChildInputReturnsAnInvocationFailureInsteadOfWaitingForever()
    {
        using var caller = Locate("rejected-caller");
        await caller.SendAsync(new Initialize()).WaitAsync(Deadline);
        await completed.Task.WaitAsync(Deadline);
        StringAssert.Contains(failure, "Rejected");
    }

    public sealed class Later;
}
