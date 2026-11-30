using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Activities;
using Stateflows.Actions;
using Stateflows.Activities.Context.Classes;
using Stateflows.Activities.Registration;
using Stateflows.Common;
using Stateflows.Common.Context;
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
    private readonly TaskCompletionSource thirdReceived = Signal();
    private readonly ConcurrentQueue<int> values = new();
    private readonly ConcurrentQueue<BehaviorId> selectedIds = new();
    private readonly ConcurrentQueue<string> selectedInstanceNames = new();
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
        void BuildOutputChild(IActivityBuilder activity, bool streaming) => activity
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
            });

        builder.AddActivities(activities =>
        {
            activities.AddActivity("rejected-caller", activity => activity
                .AddInitial(node => node.AddControlFlow("input"))
                .AddAction("input", context => { context.Output(1); return Task.CompletedTask; },
                    node => node.AddFlow<int>("call"))
                .AddActivityBehavior("call", child => child.AddInputPin<string>(_ => { }), node => node
                    .AddExceptionHandler<InvalidOperationException>(context =>
                    {
                        failure = context.Exception.Message;
                        completed.TrySetResult();
                        return Task.CompletedTask;
                    })));
            activities.AddActivity("queue-caller", activity => activity
                .AddInputPin<int>(pin => pin.AddFlow("call"))
                .AddActivityBehavior("call", child => BuildOutputChild(child, false), node => node.AddFlow<int>("sink"))
                .AddAction("sink", context =>
                {
                    foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                    if (values.Count == 2) secondReceived.TrySetResult();
                    return Task.CompletedTask;
                }));
            foreach (var streaming in new[] { false, true })
            {
                var name = streaming ? "streamed" : "buffered";
                activities.AddActivity(name, activity => BuildOutputChild(activity, streaming));
                activities.AddActivity($"caller-{name}", activity => activity
                    .AddInitial(node => node.AddControlFlow("input"))
                    .AddAction("input", context =>
                    {
                        context.Output(42);
                        return Task.CompletedTask;
                    }, node => node.AddFlow<int>("call"))
                    .AddActivityBehavior("call", child => BuildOutputChild(child, streaming),
                        node => node.AddFlow<int>("sink").AddControlFlow("done"))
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
                .AddActionBehavior<EmbeddedDouble>("call", node => node.AddFlow<int>("sink"))
                .AddAction("sink", context =>
                {
                    foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                    received.TrySetResult();
                    return Task.CompletedTask;
                }));
            activities.AddActivity("empty-caller", activity => activity
                .AddInitial(node => node.AddControlFlow("call"))
                .AddActivityBehavior("call", child => child.AddAcceptEventAction<Later>(node => node
                    .AddFlow<int, OutputPin<int>>()).AddOutputPin<int>(), node => node.AddControlFlow("done"))
                .AddAction("done", _ => { completed.TrySetResult(); return Task.CompletedTask; }));
            foreach (var kind in new[] { "selector-action", "selector-activity" })
            {
                activities.AddActivity(kind, activity =>
                {
                    activity.AddInputPin<int>(pin => pin.AddFlow("call"));
                    if (kind == "selector-action")
                    {
                        activity.AddActionBehavior("call", context =>
                        {
                            selectedIds.Enqueue(context.Behavior.Id);
                            context.Output(context.GetTokensOfType<int>().Single());
                            return Task.CompletedTask;
                        }, node => node.AddFlow<int>("sink"), null,
                            context => Task.FromResult(context.GetTokensOfType<int>().Single().ToString()));
                    }
                    else
                    {
                        activity.AddActivityBehavior("call", child => child
                            .AddInputPin<int>(pin => pin.AddFlow("work"))
                            .AddAction("work", context =>
                            {
                                selectedIds.Enqueue(context.Behavior.Id);
                                context.PassTokensOfTypeOn<int>();
                                return Task.CompletedTask;
                            }, node => node.AddFlow<int, OutputPin<int>>())
                            .AddOutputPin<int>()
                            .AddAcceptEventAction<Later>(node => node.AddFlow<int, OutputPin<int>>()),
                            node => node.AddFlow<int>("sink"),
                            context => Task.FromResult(context.GetTokensOfType<int>().Single().ToString()));
                    }
                    activity.AddAction("sink", context =>
                    {
                        foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                        if (values.Count == 1) received.TrySetResult();
                        if (values.Count == 2) secondReceived.TrySetResult();
                        if (values.Count == 3) thirdReceived.TrySetResult();
                        return Task.CompletedTask;
                    });
                });
            }
            activities.AddActivity("invalid-selector", activity => activity
                .AddInputPin<int>(pin => pin.AddFlow("call"))
                .AddActionBehavior("call", _ => Task.CompletedTask, node => node
                    .AddExceptionHandler<InvalidOperationException>(context =>
                    {
                        failure = context.Exception.Message;
                        completed.TrySetResult();
                        return Task.CompletedTask;
                    }), null, _ => Task.FromResult("")));
            foreach (var kind in new[] { "selector-typed-action", "selector-typed-activity" })
            {
                activities.AddActivity(kind, activity =>
                {
                    activity.AddInputPin<int>(pin => pin.AddFlow("call"));
                    if (kind == "selector-typed-action")
                        activity.AddActionBehavior<EmbeddedInstanceAction>("call", node => node.AddFlow<string>("sink"),
                            null, context => Task.FromResult(context.GetTokensOfType<int>().Single().ToString()));
                    else
                        activity.AddActivityBehavior<EmbeddedInstanceActivity>("call", node => node.AddFlow<string>("sink")
                            .AddExceptionHandler<InvalidOperationException>(context =>
                            {
                                failure = context.Exception.Message;
                                completed.TrySetResult();
                                return Task.CompletedTask;
                            }),
                            null, context => Task.FromResult(context.GetTokensOfType<int>().Single().ToString()));
                    activity.AddAction("sink", context =>
                    {
                        foreach (var value in context.GetTokensOfType<string>()) selectedInstanceNames.Enqueue(value);
                        received.TrySetResult();
                        return Task.CompletedTask;
                    });
                });
            }
            foreach (var kind in new[] { "inline-action", "typed-action", "custom-action", "inline-activity", "typed-activity" })
            {
                activities.AddActivity(kind, activity =>
                {
                    activity.AddInputPin<int>(pin => pin.AddFlow("call"));
                    switch (kind)
                    {
                        case "inline-action":
                            activity.AddActionBehavior("call", context =>
                            {
                                foreach (var value in context.GetTokensOfType<int>())
                                    context.Output(value * 2);
                                return Task.CompletedTask;
                            }, node => node.AddFlow<int>("sink"));
                            break;
                        case "typed-action":
                            activity.AddActionBehavior<EmbeddedDouble>("call", node => node.AddFlow<int>("sink"));
                            break;
                        case "custom-action":
                            activity.AddActionBehavior<EmbeddedDouble>("call", node => node.AddFlow<int>("sink"),
                                behavior => behavior.SetCustomBehaviorClassType("CustomEmbeddedAction"));
                            break;
                        case "inline-activity":
                            activity.AddActivityBehavior("call", child => child
                                .AddInputPin<int>(pin => pin.AddFlow<OutputPin<int>>())
                                .AddOutputPin<int>(), node => node.AddFlow<int>("sink"));
                            break;
                        case "typed-activity":
                            activity.AddActivityBehavior<EmbeddedIdentity>("call", node => node.AddFlow<int>("sink"));
                            break;
                    }
                    activity.AddAction("sink", context =>
                    {
                        foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                        received.TrySetResult();
                        return Task.CompletedTask;
                    });
                });
            }
            foreach (var version in new[] { 1, 2 })
            {
                activities.AddActivity("versioned-inline", version, activity => activity
                    .AddInputPin<int>(pin => pin.AddFlow("call"))
                    .AddActionBehavior("call", context =>
                    {
                        foreach (var value in context.GetTokensOfType<int>())
                            context.Output(value * version);
                        return Task.CompletedTask;
                    }, node => node.AddFlow<int>("sink"))
                    .AddAction("sink", context =>
                    {
                        foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                        received.TrySetResult();
                        return Task.CompletedTask;
                    }));
            }
            activities.AddActivity("inherited-call", activity => activity
                .UseActivity<InheritedBehaviorCaller>(inherited => inherited
                    .UseAction("call", node => node.SetOptions(NodeOptions.ActionDefault))
                    .AddAction("sink", context =>
                    {
                        foreach (var value in context.GetTokensOfType<int>()) values.Enqueue(value);
                        received.TrySetResult();
                        return Task.CompletedTask;
                    })));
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
    [DataRow("selector-action")]
    [DataRow("selector-activity")]
    public async Task InstanceSelectorReusesChildPerParentAndKeepsCallOutputsSeparate(string name)
    {
        using var caller = Locate(name);
        await caller.SendInputAsync(7).WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        await caller.SendInputAsync(7).WaitAsync(Deadline);
        await secondReceived.Task.WaitAsync(Deadline);
        Assert.IsTrue(ActivityLocator.TryLocateActivity(new ActivityId(name, "b"), out var other));
        using (other)
        {
            await other.SendInputAsync(7).WaitAsync(Deadline);
            await thirdReceived.Task.WaitAsync(Deadline);
        }

        var ids = selectedIds.ToArray();
        Assert.HasCount(3, ids);
        Assert.AreEqual(ids[0], ids[1]);
        Assert.AreEqual("a:7", ids[0].Instance);
        Assert.AreEqual("b:7", ids[2].Instance);
        Assert.AreNotEqual(ids[0], ids[2]);
        CollectionAssert.AreEqual(new[] { 7, 7, 7 }, values.ToArray());
    }

    [TestMethod]
    public async Task InvalidInstanceSelectorFailsTheCall()
    {
        using var caller = Locate("invalid-selector");
        await caller.SendInputAsync(1).WaitAsync(Deadline);
        await completed.Task.WaitAsync(Deadline);
        StringAssert.Contains(failure, "instance ID selector");
    }

    [TestMethod]
    [DataRow("selector-typed-action")]
    [DataRow("selector-typed-activity")]
    public async Task TypedEmbeddingUsesSelectedInstance(string name)
    {
        using var caller = Locate(name);
        await caller.SendInputAsync(9).WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { "a:9" }, selectedInstanceNames.ToArray());
    }

    [TestMethod]
    public async Task ReusingFinalizedActivityFailsInsteadOfResettingIt()
    {
        using var caller = Locate("selector-typed-activity");
        await caller.SendInputAsync(9).WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        var visitor = new EmbeddingVisitor();
        await ((ActivitiesRegister)ServiceProvider.GetRequiredService<IActivitiesRegister>())
            .VisitActivityAsync("selector-typed-activity", 1, visitor);
        Assert.IsTrue(ActivityLocator.TryLocateActivity(
            new ActivityId(visitor.Embeddings.Single().Target.Name, "a:9"), out var child));
        using (child)
        {
            await child.SendAsync(new Later()).WaitAsync(Deadline);
            Assert.AreEqual(BehaviorStatus.Finalized,
                (await child.GetStatusAsync().WaitAsync(Deadline)).Response.BehaviorStatus);
        }
        await caller.SendInputAsync(9).WaitAsync(Deadline);
        await completed.Task.WaitAsync(Deadline);
        StringAssert.Contains(failure, "Invocation returned");
        Assert.HasCount(1, selectedInstanceNames);
    }

    [TestMethod]
    public async Task ChildCallerReservationCannotBeReplacedByAnotherCall()
    {
        var root = new RootContext(new StateflowsContext(new ActivityId("child", "instance")));
        var first = new BehaviorCall { CallerId = new ActivityId("parent", "first"), CallId = Guid.NewGuid() };
        var second = new BehaviorCall { CallerId = new ActivityId("parent", "second"), CallId = Guid.NewGuid() };
        var attempts = await Task.WhenAll(Task.Run(() => root.TrySetCaller(first)), Task.Run(() => root.TrySetCaller(second)));

        Assert.AreEqual(1, attempts.Count(acquired => acquired));
        var winner = attempts[0] ? first : second;
        var loser = attempts[0] ? second : first;
        root.ClearCaller(loser);
        Assert.AreEqual(winner.CallId, root.Caller.CallId);
        root.ClearCaller(winner);
        Assert.IsTrue(root.TrySetCaller(loser));
    }

    [TestMethod]
    [DataRow("inline-action", 42)]
    [DataRow("typed-action", 42)]
    [DataRow("custom-action", 42)]
    [DataRow("inherited-call", 42)]
    [DataRow("inline-activity", 21)]
    [DataRow("typed-activity", 21)]
    public async Task InPlaceBehaviorReturnsItsTokens(string callerName, int expected)
    {
        using var caller = Locate(callerName);
        await caller.SendInputAsync(21).WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { expected }, values.ToArray());
    }

    [TestMethod]
    [DataRow(1, 21)]
    [DataRow(2, 42)]
    public async Task InPlaceBehaviorUsesTheCallingActivityVersion(int version, int expected)
    {
        using var caller = Locate("versioned-inline");
        var headers = new Dictionary<string, object> { [EventHeaderNames.BehaviorVersion] = version };
        await caller.SendAsync(new TokensInput().Add(21), headers).WaitAsync(Deadline);
        await received.Task.WaitAsync(Deadline);
        CollectionAssert.AreEqual(new[] { expected }, values.ToArray());
    }

    [TestMethod]
    [DataRow("action-caller", true, typeof(EmbeddedDouble), BehaviorType.Action)]
    [DataRow("inline-action", true, null, BehaviorType.Action)]
    [DataRow("typed-action", true, typeof(EmbeddedDouble), BehaviorType.Action)]
    [DataRow("custom-action", true, typeof(EmbeddedDouble), "CustomEmbeddedAction")]
    [DataRow("inline-activity", true, null, BehaviorType.Activity)]
    [DataRow("typed-activity", true, typeof(EmbeddedIdentity), BehaviorType.Activity)]
    public async Task VisitorReportsBehaviorCallsWithoutTraversingTheirDefinitions(
        string name, bool registered, Type? implementation, string behaviorType)
    {
        var visitor = new EmbeddingVisitor();
        var register = (ActivitiesRegister)ServiceProvider.GetRequiredService<IActivitiesRegister>();
        await register.VisitActivityAsync(name, 1, visitor);

        Assert.AreEqual(1, visitor.Definitions);
        Assert.HasCount(1, visitor.Embeddings);
        var embedding = visitor.Embeddings.Single();
        Assert.AreEqual(NodeType.CallBehaviorAction, visitor.Nodes[embedding.NodeId]);
        Assert.AreEqual(registered, embedding.Registered);
        Assert.AreEqual(behaviorType, embedding.Target.Type);
        Assert.AreEqual(implementation, visitor.Implementations.GetValueOrDefault(embedding.Id));
    }

    [TestMethod]
    public async Task InPlaceEmbeddingsHaveDistinctRegistrations()
    {
        var register = (ActivitiesRegister)ServiceProvider.GetRequiredService<IActivitiesRegister>();
        var first = new EmbeddingVisitor();
        var second = new EmbeddingVisitor();
        await register.VisitActivityAsync("action-caller", 1, first);
        await register.VisitActivityAsync("typed-action", 1, second);

        Assert.AreNotEqual(first.Embeddings.Single().Target, second.Embeddings.Single().Target);
    }

    [TestMethod]
    [DataRow("streamed", true)]
    [DataRow("buffered", false)]
    public async Task VisitorReportsOutputPinStreamingConfiguration(string name, bool streaming)
    {
        var visitor = new EmbeddingVisitor();
        await ((ActivitiesRegister)ServiceProvider.GetRequiredService<IActivitiesRegister>())
            .VisitActivityAsync(name, 1, visitor);
        CollectionAssert.AreEqual(new[] { streaming }, visitor.OutputModes.ToArray());
    }

    private sealed class EmbeddingVisitor : ActivityVisitor
    {
        public int Definitions;
        public Dictionary<string, NodeType> Nodes { get; } = [];
        public List<(string Id, string NodeId, BehaviorClass Target, bool Registered)> Embeddings { get; } = [];
        public Dictionary<string, Type> Implementations { get; } = [];
        public List<bool> OutputModes { get; } = [];
        private string last = "";

        public override Task ActivityAddingAsync(string id, string name, int version,
            BehaviorClass? ownerClass = null, BehaviorClass? parentClass = null, bool hasDefaultInstance = false)
        {
            Definitions++;
            return Task.CompletedTask;
        }

        public override Task NodeAddedAsync(string id, string name, int version, string nodeName,
            NodeType nodeType, string? parentNodeId)
        {
            Nodes.Add(id, nodeType);
            last = id;
            return Task.CompletedTask;
        }

        public override Task EmbeddedBehaviorAddedAsync(string embeddingId, string name, int version,
            string nodeId, BehaviorClass target, bool registeredForEmbedding)
        {
            Assert.AreEqual(nodeId, last);
            Assert.IsFalse(Nodes.ContainsKey(embeddingId));
            Embeddings.Add((embeddingId, nodeId, target, registeredForEmbedding));
            last = embeddingId;
            return Task.CompletedTask;
        }

        public override Task EmbeddedBehaviorTypeAddedAsync<TImplementation>(string id, string name, int version)
        {
            Assert.AreEqual(id, last);
            Implementations.Add(id, typeof(TImplementation));
            return Task.CompletedTask;
        }

        public override Task OutputPinAddedAsync<TToken>(string id, string name, int version, string? parentNodeId)
        {
            last = id;
            return Task.CompletedTask;
        }

        public override Task OutputPinConfigurationAddedAsync(string id, string name, int version, bool streaming)
        {
            Assert.AreEqual(id, last);
            OutputModes.Add(streaming);
            return Task.CompletedTask;
        }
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

    public sealed class EmbeddedInstanceAction(Stateflows.Actions.IActionContext context, IBehaviorContext behavior) : IAction
    {
        public Task ExecuteAsync(CancellationToken cancellationToken)
        {
            context.Output(behavior.Id.Instance);
            return Task.CompletedTask;
        }
    }

    public sealed class EmbeddedInstanceActivity : IActivity
    {
        public static void Build(IActivityBuilder builder) => builder
            .AddInputPin<int>(pin => pin.AddFlow("work"))
            .AddAction("work", context =>
            {
                context.Output(context.Behavior.Id.Instance);
                return Task.CompletedTask;
            }, node => node.AddFlow<string, OutputPin<string>>())
            .AddOutputPin<string>()
            .AddAcceptEventAction<Later>(node => node.AddControlFlow<FinalNode>())
            .AddFinal();
    }

    public sealed class EmbeddedDouble(Stateflows.Actions.IActionContext context) : IAction
    {
        public Task ExecuteAsync(CancellationToken cancellationToken)
        {
            foreach (var value in context.GetTokensOfType<int>())
                context.Output(value * 2);
            return Task.CompletedTask;
        }
    }

    public sealed class EmbeddedIdentity : IActivity
    {
        public static void Build(IActivityBuilder builder) => builder
            .AddInputPin<int>(pin => pin.AddFlow<OutputPin<int>>())
            .AddOutputPin<int>();
    }

    public sealed class InheritedBehaviorCaller : IActivity
    {
        public static void Build(IActivityBuilder builder) => builder
            .AddInputPin<int>(pin => pin.AddFlow("call"))
            .AddActionBehavior<EmbeddedDouble>("call", node => node.AddFlow<int>("sink"));
    }
}
