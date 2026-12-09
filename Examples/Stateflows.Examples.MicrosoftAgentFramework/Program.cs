using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stateflows;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Attributes;
using Stateflows.MAF;
using Stateflows.MAF.AIAgents;
using Stateflows.MAF.AIAgents.Extensions;
using Stateflows.StateMachines;

var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var activityResponses = 0;
var activityCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var host = Host.CreateDefaultBuilder(args)
    .ConfigureServices(services => services.AddStateflows(stateflows => stateflows
        .AddLegacyRuntime()
        .AddStateMachines(machines => machines.AddStateMachine("review", machine => machine
            .AddEntity<AIAgentSessionEntity>("conversation")
            .AddInitialState("reviewing", state => state
                .AddDoAIAgent<DemoAgent>(agent => agent
                    .SetSessionEntity(EntityScope.Parent, "conversation")
                    .ExposeAgenticTransitionGroup("review"))
                .AddAgenticTransition("approved", "Approve the request", transition =>
                    transition.SetAgenticTransitionGroup("review")))
            .AddState("approved", state => state.AddOnEntry(_ =>
            {
                Console.WriteLine("State machine: approved");
                completed.TrySetResult();
                return Task.CompletedTask;
            }))))
        .AddActivities(activities => activities.AddActivity("conversation", activity => activity
            .AddEntity<AIAgentSessionEntity>("conversation")
            .AddInitial(initial => initial.AddControlFlow("start"))
            .AddAction("start", _ => Task.CompletedTask)
            .AddAcceptEventAction<string>("message", context =>
            {
                context.Output(context.Event);
                return Task.CompletedTask;
            }, accept => accept.AddFlow<string>("agent"))
            .AddAIAgentBehavior<DemoAgent>("agent", node => node.AddFlow<AgenticMessage>("response"),
                agent => agent.SetSessionEntity(EntityScope.Parent, "conversation"))
            .AddAction("response", context =>
            {
                if (Interlocked.Increment(ref activityResponses) == 2)
                    activityCompleted.TrySetResult();
                return Task.CompletedTask;
            })))))
    .Build();

await host.StartAsync();
try
{
    var machines = host.Services.GetRequiredService<IStateMachineLocator>();
    if (!machines.TryLocateStateMachine(new StateMachineId("review", "demo"), out var machine))
        throw new InvalidOperationException("Review state machine not found.");
    await machine.SendAsync(new Initialize());
    await machine.SendAsync("approve");
    await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));

    var activities = host.Services.GetRequiredService<IActivityLocator>();
    if (!activities.TryLocateActivity(new ActivityId("conversation", "demo"), out var activity))
        throw new InvalidOperationException("Conversation activity not found.");
    await activity.SendAsync(new Initialize());
    await activity.SendAsync("Hello from an activity");
    await activity.SendAsync("Continue the conversation");
    await activityCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
}
finally
{
    await host.StopAsync();
    host.Dispose();
}

public sealed class DemoAgent : IAIAgent
{
    public Task<AIAgent> BuildAgentAsync(IAIAgentContext context, AITool[] tools)
        => Task.FromResult<AIAgent>(new LocalAgent(tools));
}

public sealed class LocalAgent(AITool[] tools) : AIAgent
{
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken)
        => ValueTask.FromResult<AgentSession>(new LocalSession());

    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? options, CancellationToken cancellationToken)
        => ValueTask.FromResult(JsonSerializer.SerializeToElement(((LocalSession)session).Turns));

    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement data, JsonSerializerOptions? options, CancellationToken cancellationToken)
        => ValueTask.FromResult<AgentSession>(new LocalSession { Turns = data.GetInt32() });

    protected override async Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session, AgentRunOptions? options, CancellationToken cancellationToken)
    {
        var localSession = (LocalSession)session!;
        localSession.Turns++;
        var text = string.Join(" ", messages.Select(message => message.Text));
        Console.WriteLine($"Agent turn {localSession.Turns}: {text}");
        if (text.Contains("approve", StringComparison.OrdinalIgnoreCase))
        {
            var tool = tools.OfType<AIFunction>().Single(function => function.Description == "Approve the request");
            await tool.InvokeAsync(new AIFunctionArguments(), cancellationToken);
        }
        return new AgentResponse(new ChatMessage(ChatRole.Assistant, $"Received: {text}"));
    }

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages, AgentSession? session, AgentRunOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        throw new NotSupportedException("The example uses non-streaming execution.");
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    private sealed class LocalSession : AgentSession
    {
        public int Turns { get; set; }
    }
}
