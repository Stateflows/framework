using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Collections.Concurrent;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using StateMachine.IntegrationTests.Utils;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Attributes;
using Stateflows.Common.Registration.Interfaces;
using Stateflows.MAF;
using Stateflows.MAF.AIAgents;
using Stateflows.MAF.AIAgents.Extensions;
using Stateflows.StateMachines;
using Stateflows.Activities;
using Stateflows.Entities.Attributes;

namespace AIAgent.IntegrationTests;

[TestClass]
[DoNotParallelize]
public sealed class AIAgentActionTests : StateflowsTestClass
{
    private static readonly AIAgentId AIAgentActionId = new("agent", "instance-1");
    private readonly ConcurrentQueue<AgenticMessage> activityMessages = new();
    private readonly TaskCompletionSource activityFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource activityCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int completedAgents;
    
    protected IAIAgentLocator AIAgentLocator => ServiceProvider.GetRequiredService<IAIAgentLocator>();

    [TestInitialize]
    public override void Initialize()
    {
        SharedTestAIAgent.Instance.Reset();
        base.Initialize();
    }

    [TestCleanup]
    public override void Cleanup()
    {
        SharedTestAIAgent.Instance.ReleaseRun?.TrySetResult();
        base.Cleanup();
    }

    protected override void InitializeStateflows(IStateflowsBuilder builder)
        => builder.AddAIAgents(b => b
            .AddAIAgent<TestBehaviorAgent>("agent", agentBuildAction: agent => agent
                .AddConsumedEvent<FormattedEvent>((_, value) => Task.FromResult(new ChatMessage(ChatRole.User, $"event:{value.Value}")))
                .AddConsumedToken<FormattedToken>((_, value) => Task.FromResult(new ChatMessage(ChatRole.User, $"token:{value.Value}")))
                .AddConsumedEvent<SharedInput>((_, value) => Task.FromResult(new ChatMessage(ChatRole.User, $"event:{value.Value}")))
                .AddConsumedToken<SharedInput>((_, value) => Task.FromResult(new ChatMessage(ChatRole.User, $"token:{value.Value}"))))
            .AddAIAgent("factory-agent", (_, _) => Task.FromResult<Microsoft.Agents.AI.AIAgent>(SharedTestAIAgent.Instance)))
            .AddStateMachines(b => b
                .AddStateMachine("session-machine", machine => machine
                    .AddEntity<AIAgentSessionEntity>("conversation")
                    .AddInitialState("active", state => state
                        .AddDoAIAgent<TestBehaviorAgent>(agent => agent.SetSessionEntity(EntityScope.Parent, "conversation"))))
                .AddStateMachine("tool-machine", machine => machine
                    .AddInitialState("active", state => state
                        .AddDoAIAgent<TestBehaviorAgent>(agent => agent
                            .ExposeAgenticTransitionGroup("included")
                            .ExposeDefaultAgenticTransitionGroup())
                        .AddAgenticTransition("other", "default transition"))
                    .AddState("other", state => state
                        .AddOnEntry(_ => { SharedTestAIAgent.Instance.GuardReached = true; return Task.CompletedTask; })
                        .AddAgenticTransition("active", "included transition", transition => transition.SetAgenticTransitionGroup("included"))
                        .AddAgenticTransition("final", "excluded transition", transition => transition.SetAgenticTransitionGroup("excluded")))
                    .AddState("final"))
                .AddStateMachine("typed-consumer-machine", machine => machine
                    .AddInitialState("active", state => state.AddDoAIAgent<TypedConsumerAgent>()))
                .AddStateMachine("composite-agent-machine", machine => machine
                    .AddInitialCompositeState("parent", state => state
                        .AddDoAIAgent<TestBehaviorAgent>(agent => agent.ExposeDefaultAgenticTransitionGroup())
                        .AddInitialState("child", child => child.AddAgenticTransition("other", "child transition"))
                        .AddState("other")))
                .AddStateMachine("guard-machine", machine => machine
                    .AddInitialState("active", state => state
                        .AddDoAIAgent<TestBehaviorAgent>()
                        .AddTransition<GuardEvent>("done", transition => transition
                            .AddAgentGuard(_ => new TextContent("Can we proceed?"))))
                    .AddState("done", state => state.AddOnEntry(_ =>
                    {
                        SharedTestAIAgent.Instance.GuardReached = true;
                        return Task.CompletedTask;
                    })))
                .AddStateMachine("two-guard-machine", machine => machine
                    .AddInitialState("active", state => state
                        .AddDoAIAgent<TestBehaviorAgent>()
                        .AddTransition<GuardEvent>("done", transition => transition
                            .AddAgentGuard(_ => new TextContent("First approval"))
                            .AddAgentGuard(_ => new TextContent("Second approval"))))
                    .AddState("done", state => state.AddOnEntry(_ =>
                    {
                        SharedTestAIAgent.Instance.GuardReached = true;
                        return Task.CompletedTask;
                    })))
                .AddStateMachine("effect-machine", machine => machine
                    .AddInitialState("active", state => state
                        .AddDoAIAgent<TestBehaviorAgent>()
                        .AddInternalTransition<EffectEvent>(transition => transition
                            .AddAgentEffect(_ => new TextContent("Effect triggered"))))))
            .AddActivities(b => b.AddActivity("session-activity", activity => activity
                .AddEntity<AIAgentSessionEntity>("conversation")
                .AddInitial(initial => initial.AddControlFlow("start"))
                .AddAction("start", _ => Task.CompletedTask)
                .AddAcceptEventAction<string>("accept", context =>
                {
                    context.Output(context.Event);
                    return Task.CompletedTask;
                }, accept => accept.AddFlow<string>("agent"))
                .AddAIAgentBehavior<TestBehaviorAgent>("agent", node => node.AddFlow<AgenticMessage>("sink"),
                    agent => agent.SetSessionEntity(EntityScope.Parent, "conversation"))
                .AddAction("sink", context =>
                {
                    foreach (var message in context.GetTokensOfType<AgenticMessage>())
                        activityMessages.Enqueue(message);
                    return Task.CompletedTask;
                }))
                .AddActivity("wrong-session-activity", activity => activity
                    .AddEntity<IWrongSessionEntity>("conversation")
                    .AddInitial(initial => initial.AddControlFlow("agent"))
                    .AddAIAgentBehavior<TestBehaviorAgent>("agent", node =>
                        node.AddExceptionHandler<InvalidOperationException>(_ =>
                        {
                            activityFailure.TrySetResult();
                            return Task.CompletedTask;
                        }), agent => agent.SetSessionEntity(EntityScope.Parent, "conversation")))
                .AddActivity("factory-activity", activity => activity
                    .AddInputPin<string>(pin => pin.AddFlow("agent"))
                    .AddAIAgentBehavior("agent",
                        (_, _) => Task.FromResult<Microsoft.Agents.AI.AIAgent>(SharedTestAIAgent.Instance),
                        node => node.AddFlow<AgenticMessage>("sink"))
                    .AddAction("sink", context =>
                    {
                        foreach (var message in context.GetTokensOfType<AgenticMessage>())
                            activityMessages.Enqueue(message);
                        return Task.CompletedTask;
                    }))
                .AddActivity("typed-input-activity", activity => activity
                    .AddInputPin<FormattedToken>(pin => pin.AddFlow("agent"))
                    .AddAIAgentBehavior<TypedConsumerAgent>("agent", node => node.AddControlFlow("done"))
                    .AddAction("done", _ => { activityCompleted.TrySetResult(); return Task.CompletedTask; }))
                .AddActivity("two-agent-activity", activity => activity
                    .AddInputPin<string>(pin => pin.AddFlow("first").AddFlow("second"))
                    .AddAIAgentBehavior<TestBehaviorAgent>("first", node => node.AddControlFlow("first-done"))
                    .AddAIAgentBehavior<TestBehaviorAgent>("second", node => node.AddControlFlow("second-done"))
                    .AddAction("first-done", _ => CompleteAgent())
                    .AddAction("second-done", _ => CompleteAgent()))
                .AddActivity("per-call-activity", activity => activity
                    .AddInputPin<string>(pin => pin.AddFlow("agent"))
                    .AddAIAgentBehavior<TestBehaviorAgent>("agent", node => node
                        .AddFlow<AgenticMessage>("sink").AddControlFlow("done"))
                    .AddAction("sink", context =>
                    {
                        foreach (var message in context.GetTokensOfType<AgenticMessage>())
                            activityMessages.Enqueue(message);
                        return Task.CompletedTask;
                    })
                    .AddAction("done", _ =>
                    {
                        activityCompleted.TrySetResult();
                        return Task.CompletedTask;
                    }))
                .AddActivity("selected-agent-activity", activity => activity
                    .AddInputPin<string>(pin => pin.AddFlow("agent"))
                    .AddAIAgentBehavior<TestBehaviorAgent>("agent", node => node.AddFlow<AgenticMessage>("sink"),
                        null, _ => Task.FromResult("conversation"))
                    .AddAction("sink", context =>
                    {
                        foreach (var message in context.GetTokensOfType<AgenticMessage>())
                            activityMessages.Enqueue(message);
                        return Task.CompletedTask;
                    })));

    [TestMethod]
    public async Task ActivityAgent_StoresAndRestoresSession()
    {
        SharedTestAIAgent.Instance.ResponseText = "reply";
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("session-activity", "instance"), out var activity));
        await activity.SendAsync(new Initialize());
        await activity.SendAsync("first");
        await WaitForAsync(() => activityMessages.Count >= 1);
        await activity.SendAsync("second");
        await WaitForAsync(() => activityMessages.Count >= 2);

        Assert.AreEqual(1, SharedTestAIAgent.Instance.DeserializeSessionCalls);
        Assert.AreSame(SharedTestAIAgent.Instance.LastDeserializedSession, SharedTestAIAgent.Instance.LastRunSession);
        Assert.AreEqual(2, TestBehaviorAgent.BehaviorIds.Distinct().Count());
        Assert.IsTrue(TestBehaviorAgent.BehaviorIds.All(id => id.BehaviorId.Type == MAFBehaviorType.AIAgent));
        CollectionAssert.AreEqual(new[] { "reply", "reply" }, activityMessages.Select(message => message.ToChatMessage().Text).ToArray());
    }

    [TestMethod]
    public async Task ActivityAgent_FactoryIsDefinedInline()
    {
        SharedTestAIAgent.Instance.ResponseText = "reply";
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("factory-activity", "instance"), out var activity));
        await activity.SendInputAsync("hello");
        await WaitForAsync(() => activityMessages.Count == 1);
        Assert.AreEqual("hello", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
        Assert.AreEqual("reply", activityMessages.Single().ToChatMessage().Text);
    }

    [TestMethod]
    public async Task ActivityAgent_TypedInputConsumerIsConfiguredInline()
    {
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("typed-input-activity", "instance"), out var activity));
        await activity.SendInputAsync(new FormattedToken("hello"));
        await activityCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual("typed-token:hello", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task ActivityAgent_EachNodeRegistersItsOwnBehavior()
    {
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("two-agent-activity", "instance"), out var activity));
        await activity.SendInputAsync("hello");
        await activityCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(2, TestBehaviorAgent.BehaviorIds.Select(id => id.BehaviorId.Name).Distinct().Count());
    }

    private Task CompleteAgent()
    {
        if (Interlocked.Increment(ref completedAgents) == 2)
            activityCompleted.TrySetResult();
        return Task.CompletedTask;
    }

    [TestMethod]
    public async Task ActivityAgent_VisitorReportsUserImplementationAndAgentClass()
    {
        var visitor = new AgentEmbeddingVisitor();
        await ServiceProvider.GetRequiredService<IActivitiesRegister>().VisitActivitiesAsync(visitor);
        Assert.AreEqual(MAFBehaviorType.AIAgent, visitor.Target.Type);
        Assert.AreEqual(typeof(TestBehaviorAgent), visitor.Implementation);
        Assert.IsTrue(visitor.Registered);
    }

    private sealed class AgentEmbeddingVisitor : ActivityVisitor
    {
        public BehaviorClass Target;
        public Type? Implementation;
        public bool Registered;

        public override Task EmbeddedBehaviorAddedAsync(string id, string name, int version,
            string nodeId, BehaviorClass target, bool registeredForEmbedding)
        {
            if (name == "per-call-activity")
            {
                Target = target;
                Registered = registeredForEmbedding;
            }
            return Task.CompletedTask;
        }

        public override Task EmbeddedBehaviorTypeAddedAsync<TImplementation>(string id, string name, int version)
        {
            if (name == "per-call-activity")
                Implementation = typeof(TImplementation);
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task ActivityAgent_RejectsDifferentEntityTemplate()
    {
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("wrong-session-activity", "instance"), out var activity));
        await activity.SendAsync(new Initialize());
        await activityFailure.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(0, SharedTestAIAgent.Instance.RunCalls);
    }

    [TestMethod]
    public async Task ActivityAgent_UsesFreshSessionForEachInvocationWithoutSharedEntity()
    {
        SharedTestAIAgent.Instance.ResponseText = "reply";
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("per-call-activity", "instance"), out var activity));
        await activity.SendInputAsync("first");
        await WaitForAsync(() => activityMessages.Count == 1);
        await activity.SendInputAsync("second");
        await WaitForAsync(() => activityMessages.Count == 2);

        Assert.AreEqual(0, SharedTestAIAgent.Instance.DeserializeSessionCalls);
        Assert.AreEqual(2, TestBehaviorAgent.BehaviorIds.Distinct().Count());
    }

    [TestMethod]
    public async Task ActivityAgent_SelectorReusesBehaviorAndItsSession()
    {
        SharedTestAIAgent.Instance.ResponseText = "reply";
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("selected-agent-activity", "instance"), out var activity));
        using (activity)
        {
            await activity.SendInputAsync("first");
            await WaitForAsync(() => activityMessages.Count == 1);
            await activity.SendInputAsync("second");
            await WaitForAsync(() => activityMessages.Count == 2);
        }

        Assert.AreEqual(1, TestBehaviorAgent.BehaviorIds.Distinct().Count());
        Assert.AreEqual("instance:conversation", TestBehaviorAgent.BehaviorIds.First().BehaviorId.Instance);
        Assert.AreEqual(1, SharedTestAIAgent.Instance.DeserializeSessionCalls);
    }

    [TestMethod]
    public async Task ActivityAgent_WaitsWithoutKeepingCallerBusyAndQueuesLaterInputs()
    {
        SharedTestAIAgent.Instance.ResponseText = "reply";
        SharedTestAIAgent.Instance.EnteredRun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SharedTestAIAgent.Instance.ReleaseRun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("per-call-activity", "instance"), out var activity));

        await activity.SendInputAsync("first").WaitAsync(TimeSpan.FromSeconds(10));
        await SharedTestAIAgent.Instance.EnteredRun.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(activityCompleted.Task.IsCompleted);
        Assert.AreEqual(BehaviorStatus.Initialized,
            (await activity.GetStatusAsync().WaitAsync(TimeSpan.FromSeconds(10))).Response.BehaviorStatus);
        await activity.SendInputAsync("second").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(1, SharedTestAIAgent.Instance.RunCalls);
        Assert.IsEmpty(activityMessages);

        SharedTestAIAgent.Instance.ReleaseRun.TrySetResult();
        await WaitForAsync(() => activityMessages.Count == 2);
        Assert.AreEqual(2, TestBehaviorAgent.BehaviorIds.Distinct().Count());
        CollectionAssert.AreEqual(new[] { "first", "second" }, SharedTestAIAgent.Instance.ReceivedTexts.ToArray());
    }

    [TestMethod]
    public async Task ActivityAgent_EmptyResponseStillCompletesInvocation()
    {
        var locator = ServiceProvider.GetRequiredService<IActivityLocator>();
        Assert.IsTrue(locator.TryLocateActivity(new ActivityId("per-call-activity", "instance"), out var activity));
        await activity.SendInputAsync("hello");
        await activityCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsEmpty(activityMessages);
    }

    [TestMethod]
    public async Task AgentGuard_AcceptanceReplaysTrigger()
    {
        SharedTestAIAgent.Instance.ToolNameToInvoke = AIAgentConstants.AgenticInquiryAcceptance;
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("guard-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        var eventId = Guid.NewGuid();
        var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = eventId };
        Assert.AreEqual(EventStatus.NotConsumed, (await machine.SendAsync(new GuardEvent(), headers)).Status);
        await WaitForAsync(() => SharedTestAIAgent.Instance.GuardReached);
        Assert.AreEqual(eventId, headers[EventHeaderNames.EventId]);
        Assert.AreEqual(EventStatus.Duplicated, (await machine.SendAsync(new GuardEvent(), headers)).Status);
        Assert.AreEqual(1, SharedTestAIAgent.Instance.RunCalls);
    }

    [TestMethod]
    public async Task MultipleAgentGuards_PreserveEarlierAcceptances()
    {
        SharedTestAIAgent.Instance.ToolNameToInvoke = AIAgentConstants.AgenticInquiryAcceptance;
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("two-guard-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        await machine.SendAsync(new GuardEvent());
        await WaitForAsync(() => SharedTestAIAgent.Instance.GuardReached);
        Assert.AreEqual(2, SharedTestAIAgent.Instance.RunCalls);
    }

    [TestMethod]
    public async Task AgentEffect_DispatchesMessageToAgent()
    {
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("effect-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        await machine.SendAsync(new EffectEvent());
        await WaitForAsync(() => SharedTestAIAgent.Instance.RunCalls > 0);
        Assert.AreEqual("Effect triggered", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task ExposedGroups_IncludeTransitionsFromInactiveStates()
    {
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("tool-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        await machine.SendAsync("hello");
        await WaitForAsync(() => SharedTestAIAgent.Instance.RunCalls > 0);

        var tools = SharedTestAIAgent.Instance.LastTools;
        CollectionAssert.AreEquivalent(new[] { "default transition", "included transition" }, tools.Select(tool => tool.Description).ToArray());
        Assert.AreEqual(tools.Length, tools.Select(tool => tool.Name).Distinct().Count());
    }

    [TestMethod]
    public async Task AgenticTransitionTool_DispatchesToActiveTransition()
    {
        SharedTestAIAgent.Instance.ToolDescriptionToInvoke = "default transition";
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("tool-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        await machine.SendAsync("hello");
        await WaitForAsync(() => SharedTestAIAgent.Instance.GuardReached);
    }

    [TestMethod]
    public async Task TypedAgent_FormatsConsumedEvents()
    {
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("typed-consumer-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        await machine.SendAsync(new FormattedEvent("hello"));
        await WaitForAsync(() => SharedTestAIAgent.Instance.RunCalls > 0);
        Assert.AreEqual("typed:hello", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task CompositeStateAgent_SeesNestedTransition()
    {
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("composite-agent-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        await machine.SendAsync("hello");
        await WaitForAsync(() => SharedTestAIAgent.Instance.RunCalls > 0);
        Assert.AreEqual("child transition", SharedTestAIAgent.Instance.LastTools.Single().Description);
    }

    [TestMethod]
    public async Task EmbeddedAgent_StoresAndRestoresParentSession()
    {
        var locator = ServiceProvider.GetRequiredService<IStateMachineLocator>();
        Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("session-machine", "instance"), out var machine));
        await machine.SendAsync(new Initialize());
        await machine.SendAsync("first");
        await WaitForAsync(() => SharedTestAIAgent.Instance.SerializeSessionCalls >= 1);
        await machine.SendAsync("second");
        await WaitForAsync(() => SharedTestAIAgent.Instance.SerializeSessionCalls >= 2);

        Assert.AreEqual(1, SharedTestAIAgent.Instance.DeserializeSessionCalls);
        Assert.AreSame(SharedTestAIAgent.Instance.LastDeserializedSession, SharedTestAIAgent.Instance.LastRunSession);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.IsTrue(condition(), "Timed out waiting for the embedded agent.");
    }

    [TestMethod]
    public async Task FactoryRegistration_IsLocatableAsAnAgent()
    {
        Assert.IsTrue(AIAgentLocator.TryLocateAIAgent(new AIAgentId("factory-agent", "instance"), out var agent));
        await agent.SendInputAsync("hello");
        Assert.AreEqual("hello", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task ConsumedEvent_UsesEventFormatter()
    {
        await LocateAIAgent().SendAsync(new FormattedEvent("hello"));

        Assert.AreEqual("event:hello", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task ConsumedToken_UsesTokenFormatter()
    {
        await LocateAIAgent().SendInputAsync(new FormattedToken("hello"));

        Assert.AreEqual("token:hello", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task SharedInput_UsesFormatterForDeliveryKind()
    {
        var agent = LocateAIAgent();
        await agent.SendAsync(new SharedInput("first"));
        Assert.AreEqual("event:first", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);

        await agent.SendInputAsync(new SharedInput("second"));
        Assert.AreEqual("token:second", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task AgentContext_DelegatesEntityOperations()
    {
        TestBehaviorAgent.CheckEntityOperations = true;
        try
        {
            await LocateAIAgent().SendInputAsync("hello");
            Assert.IsTrue(TestBehaviorAgent.EntityOperationsChecked);
        }
        finally
        {
            TestBehaviorAgent.CheckEntityOperations = false;
            TestBehaviorAgent.EntityOperationsChecked = false;
        }
    }

    [TestMethod]
    public async Task FirstRun_DoesNotDeserialize_AndPersistsSession()
    {
        var action = LocateAIAgent();

        await action.SendInputAsync(b => b.Add("hello"));

        Assert.AreEqual(0, SharedTestAIAgent.Instance.DeserializeSessionCalls);
        Assert.AreEqual(1, SharedTestAIAgent.Instance.SerializeSessionCalls);
        Assert.IsFalse(string.IsNullOrWhiteSpace(SharedTestAIAgent.Instance.LastSerializedSessionRaw));
        Assert.AreEqual("hello", SharedTestAIAgent.Instance.LastRunMessages.Single().Text);
    }

    [TestMethod]
    public async Task SecondRun_Deserializes_PreviouslyPersistedSession()
    {
        var action = LocateAIAgent();

        await action.SendInputAsync(b => b.Add("first"));
        await action.SendInputAsync(b => b.Add("second"));

        Assert.AreEqual(1, SharedTestAIAgent.Instance.DeserializeSessionCalls);
        Assert.AreEqual(1, SharedTestAIAgent.Instance.LastDeserializedSessionVersion);
        Assert.AreSame(SharedTestAIAgent.Instance.LastDeserializedSession, SharedTestAIAgent.Instance.LastRunSession);
    }

    [TestMethod]
    public async Task EmptyChatMessage_DoesNotThrow_DuringLogging()
    {
        var action = LocateAIAgent();

        await action.SendInputAsync(b => b.Add(new ChatMessage { Role = ChatRole.User }));

        Assert.AreEqual(0, SharedTestAIAgent.Instance.RunCalls);
    }

    [TestMethod]
    public async Task AgenticInquiry_IsFormatted_UsingMessageText()
    {
        var action = LocateAIAgent();
        var inquiry = new AgenticChatInquiry
        {
            Message = new ChatMessage
            {
                Role = ChatRole.System,
                Contents = [ new TextContent("Approval required") ]
            },
            GuardTriggerHolder = new EventHolder<string> { Payload = "ignored" }
        };

        await action.SendInputAsync(b => b.Add(inquiry));

        var formatted = SharedTestAIAgent.Instance.LastRunMessages.Single();
        Assert.AreEqual(ChatRole.User, formatted.Role);
        Assert.AreEqual("There is the inquiry about the statement: Approval required", formatted.Text);
    }

    private IAIAgentBehavior LocateAIAgent()
    {
        var found = AIAgentLocator.TryLocateAIAgent(AIAgentActionId, out var aiAgent);
        Assert.IsTrue(found && aiAgent != null);
        return aiAgent;
    }

}

public sealed record FormattedEvent(string Value);
public sealed record FormattedToken(string Value);
public sealed record SharedInput(string Value);
public sealed record GuardEvent;
public sealed record EffectEvent;

public interface IWrongSessionEntity
{
    [Field(FieldAccess.Get | FieldAccess.Set)]
    string AIAgentSessionData { get; set; }
}

public sealed class TestBehaviorAgent : IAIAgent
{
    public static ConcurrentQueue<AIAgentId> BehaviorIds { get; } = new();
    public static bool CheckEntityOperations { get; set; }
    public static bool EntityOperationsChecked { get; set; }
    public string? Name => "test";
    public string? Description => null;
    public string? Instructions => null;
    public string? Arguments => null;
    public string? Template => null;
    public string? InitialPrompt => null;

    public async Task<Microsoft.Agents.AI.AIAgent> BuildAgentAsync(IAIAgentContext aiAgentContext, AITool[] frameworkTools)
    {
        BehaviorIds.Enqueue(aiAgentContext.Id);
        SharedTestAIAgent.Instance.LastTools = frameworkTools;
        if (CheckEntityOperations)
        {
            Assert.IsFalse(await aiAgentContext.TryMutateAsync("missing", "value"));
            Assert.IsFalse((await aiAgentContext.TryGetProjectionAsync<int>("missing")).Success);
            Assert.IsFalse(await aiAgentContext.TrySetFieldAsync("missing", "field", 1));
            Assert.IsFalse((await aiAgentContext.TryGetFieldAsync<int>("missing", "field")).Success);
            EntityOperationsChecked = true;
        }

        return SharedTestAIAgent.Instance;
    }
}

public sealed class TypedConsumerAgent : IEventConsumerAIAgent<FormattedEvent>, ITokenConsumerAIAgent<FormattedToken>
{
    public static Task<ChatMessage> FormatEventAsync(IAIAgentContext context, FormattedEvent value)
        => Task.FromResult(new ChatMessage(ChatRole.User, $"typed:{value.Value}"));

    public static Task<ChatMessage> FormatTokenAsync(IAIAgentContext context, FormattedToken value)
        => Task.FromResult(new ChatMessage(ChatRole.User, $"typed-token:{value.Value}"));

    public Task<Microsoft.Agents.AI.AIAgent> BuildAgentAsync(IAIAgentContext context, AITool[] tools)
        => Task.FromResult<Microsoft.Agents.AI.AIAgent>(SharedTestAIAgent.Instance);
}

public sealed class SharedTestAIAgent : Microsoft.Agents.AI.AIAgent
{
    public static SharedTestAIAgent Instance { get; } = new();

    public int RunCalls { get; private set; }
    public int SerializeSessionCalls { get; private set; }
    public int DeserializeSessionCalls { get; private set; }
    public string LastSerializedSessionRaw { get; private set; } = string.Empty;
    public string FirstSerializedSessionRaw { get; private set; } = string.Empty;
    public string LastDeserializedSessionRaw { get; private set; } = string.Empty;
    public int LastDeserializedSessionVersion { get; private set; }
    public IReadOnlyList<ChatMessage> LastRunMessages { get; private set; } = [];
    public AgentSession? LastDeserializedSession { get; private set; }
    public AgentSession? LastRunSession { get; private set; }
    public AITool[] LastTools { get; set; } = [];
    public string? ToolNameToInvoke { get; set; }
    public string? ToolDescriptionToInvoke { get; set; }
    public string? ResponseText { get; set; }
    public TaskCompletionSource? EnteredRun { get; set; }
    public TaskCompletionSource? ReleaseRun { get; set; }
    public ConcurrentQueue<string> ReceivedTexts { get; } = new();
    public bool GuardReached { get; set; }

    public void Reset()
    {
        RunCalls = 0;
        SerializeSessionCalls = 0;
        DeserializeSessionCalls = 0;
        LastSerializedSessionRaw = string.Empty;
        FirstSerializedSessionRaw = string.Empty;
        LastDeserializedSessionRaw = string.Empty;
        LastDeserializedSessionVersion = 0;
        LastRunMessages = [];
        LastDeserializedSession = null;
        LastRunSession = null;
        LastTools = [];
        ToolNameToInvoke = null;
        ToolDescriptionToInvoke = null;
        ResponseText = null;
        EnteredRun = null;
        ReleaseRun = null;
        ReceivedTexts.Clear();
        TestBehaviorAgent.BehaviorIds.Clear();
        GuardReached = false;
    }

    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken)
        => ValueTask.FromResult<AgentSession>(new TestAgentSession());

    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? serializerOptions, CancellationToken cancellationToken)
    {
        SerializeSessionCalls++;
        var sessionData = JsonSerializer.SerializeToElement(new { Version = SerializeSessionCalls });
        LastSerializedSessionRaw = sessionData.GetRawText();
        if (string.IsNullOrWhiteSpace(FirstSerializedSessionRaw))
        {
            FirstSerializedSessionRaw = LastSerializedSessionRaw;
        }
        return ValueTask.FromResult(sessionData);
    }

    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement sessionData, JsonSerializerOptions? serializerOptions, CancellationToken cancellationToken)
    {
        DeserializeSessionCalls++;
        LastDeserializedSessionRaw = sessionData.GetRawText();
        if (sessionData.TryGetProperty("Version", out var versionElement))
        {
            LastDeserializedSessionVersion = versionElement.GetInt32();
        }
        LastDeserializedSession = new TestAgentSession();
        return ValueTask.FromResult(LastDeserializedSession);
    }

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session,
        AgentRunOptions? runOptions,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        RunCalls++;
        LastRunMessages = messages.ToArray();
        await Task.CompletedTask;
        yield break;
    }

    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session,
        AgentRunOptions? runOptions,
        CancellationToken cancellationToken)
    {
        RunCalls++;
        LastRunMessages = messages.ToArray();
        ReceivedTexts.Enqueue(string.Join(" ", LastRunMessages.Select(message => message.Text)));
        LastRunSession = session;
        if (EnteredRun != null && ReleaseRun != null && RunCalls == 1)
        {
            EnteredRun.TrySetResult();
            await ReleaseRun.Task.WaitAsync(cancellationToken);
        }
        if (ToolNameToInvoke is not null)
            await ((AIFunction)LastTools.Single(tool => tool.Name == ToolNameToInvoke)).InvokeAsync(new AIFunctionArguments(), cancellationToken);
        if (ToolDescriptionToInvoke is not null)
            await ((AIFunction)LastTools.Single(tool => tool.Description == ToolDescriptionToInvoke)).InvokeAsync(new AIFunctionArguments(), cancellationToken);
        return ResponseText == null
            ? new AgentResponse()
            : new AgentResponse(new ChatMessage(ChatRole.Assistant, ResponseText));
    }

    private sealed class TestAgentSession : AgentSession;
}