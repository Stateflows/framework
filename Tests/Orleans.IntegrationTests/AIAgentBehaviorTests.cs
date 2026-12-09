using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stateflows;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.MAF;
using Stateflows.MAF.AIAgents;
using Stateflows.MAF.AIAgents.Extensions;
using Stateflows.StateMachines;

namespace Orleans.IntegrationTests;

[TestClass]
public sealed class AIAgentBehaviorTests
{
    public sealed record GuardEvent;

    [TestMethod]
    [Timeout(60_000)]
    public async Task AcceptedAgentGuardsContinueWithoutReprocessingOriginalDelivery()
    {
        var probe = new AgentProbe { AutoApprove = true };
        var ports = GetPorts();
        var cluster = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                services.AddSingleton(probe);
                services.AddStateflows(stateflows => stateflows.AddStateMachines(machines =>
                    machines.AddStateMachine("agent-guard", machine => machine
                        .AddInitialState("active", state => state
                            .AddDoAIAgent<TestAgent>()
                            .AddTransition<GuardEvent>("done", transition => transition
                                .AddAgentGuard(_ => new TextContent("First approval"))
                                .AddAgentGuard(_ => new TextContent("Second approval"))))
                        .AddState("done", state => state.AddOnEntry(_ =>
                        {
                            probe.GuardReached.TrySetResult();
                            return Task.CompletedTask;
                        })))));
            })
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], null, cluster, cluster)
                .UseInMemoryReminderService()
                .AddMemoryGrainStorageAsDefault()
                .AddStateflowsRuntime())
            .Build();

        await host.StartAsync();
        try
        {
            using var machine = host.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new StateMachineId("agent-guard", "instance"));
            Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
            var eventId = Guid.NewGuid();
            var headers = new Dictionary<string, object> { [EventHeaderNames.EventId] = eventId };
            Assert.AreEqual(EventStatus.NotConsumed, (await machine.SendAsync(new GuardEvent(), headers)).Status);
            await probe.GuardReached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.AreEqual(EventStatus.Duplicated, (await machine.SendAsync(new GuardEvent(), headers)).Status);
            Assert.AreEqual(2, probe.Approvals);
            Assert.AreEqual(eventId, headers[EventHeaderNames.EventId]);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [Timeout(60_000)]
    public async Task EmbeddedAgentReturnsMessagesAfterCallerBecomesIdle(bool useSelector)
    {
        var probe = new AgentProbe();
        var ports = GetPorts();
        var cluster = Guid.NewGuid().ToString("N");
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                services.AddSingleton(probe);
                services.AddStateflows(stateflows => stateflows
                    .AddActivities(activities => activities.AddActivity("agent-caller", activity => activity
                        .AddInitial(node => node.AddControlFlow("input"))
                        .AddAction("input", context =>
                        {
                            context.Output("hello");
                            return Task.CompletedTask;
                        }, node => node.AddFlow<string>("agent"))
                        .AddAIAgentBehavior<TestAgent>("agent", node => node.AddFlow<AgenticMessage>("sink"),
                            null, useSelector ? _ => Task.FromResult("selected") : null)
                        .AddAction("sink", context =>
                        {
                            probe.Message.TrySetResult(context.GetTokensOfType<AgenticMessage>().Single());
                            return Task.CompletedTask;
                        }))));
            })
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error))
            .UseOrleans(silo => silo
                .UseLocalhostClustering(ports[0], ports[1], null, cluster, cluster)
                .UseInMemoryReminderService()
                .AddMemoryGrainStorageAsDefault()
                .AddStateflowsRuntime())
            .Build();

        await host.StartAsync();
        try
        {
            using var caller = host.Services.GetRequiredService<IBehaviorFactory>()
                .CreateBehavior(new ActivityId("agent-caller", "instance"));
            Assert.AreEqual(EventStatus.Initialized, (await caller.SendAsync(new Initialize())).Status);
            await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(probe.Message.Task.IsCompleted);
            Assert.AreEqual(BehaviorStatus.Initialized,
                (await caller.GetStatusAsync().WaitAsync(TimeSpan.FromSeconds(10))).Response.BehaviorStatus);
            Assert.AreEqual(MAFBehaviorType.AIAgent, probe.AgentId.BehaviorId.Type);
            if (useSelector)
                Assert.AreEqual("instance:selected", probe.AgentId.BehaviorId.Instance);
            else
                StringAssert.StartsWith(probe.AgentId.BehaviorId.Instance, "instance:");

            probe.Release.TrySetResult();
            var message = await probe.Message.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual("reply: hello", message.ToChatMessage().Text);
        }
        finally
        {
            probe.Release.TrySetResult();
            await host.StopAsync();
        }
    }

    private static int[] GetPorts()
    {
        var listeners = new List<TcpListener>();
        try
        {
            for (var index = 0; index < 2; index++)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                listeners.Add(listener);
            }
            return listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();
        }
        finally
        {
            foreach (var listener in listeners)
                listener.Stop();
        }
    }

    public sealed class AgentProbe
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource GuardReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AgenticMessage> Message { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AIAgentId AgentId { get; set; }
        public bool AutoApprove { get; set; }
        public int Approvals;
    }

    public sealed class TestAgent(AgentProbe probe) : IAIAgent
    {
        public Task<AIAgent> BuildAgentAsync(IAIAgentContext context, AITool[] tools)
        {
            probe.AgentId = context.Id;
            return Task.FromResult<AIAgent>(new LocalAgent(probe, tools));
        }
    }

    private sealed class LocalAgent(AgentProbe probe, AITool[] tools) : AIAgent
    {
        protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult<AgentSession>(new LocalSession());

        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? options,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(JsonSerializer.SerializeToElement(0));

        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement data, JsonSerializerOptions? options,
            CancellationToken cancellationToken)
            => ValueTask.FromResult<AgentSession>(new LocalSession());

        protected override async Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session,
            AgentRunOptions? options, CancellationToken cancellationToken)
        {
            if (probe.AutoApprove)
            {
                Interlocked.Increment(ref probe.Approvals);
                await ((AIFunction)tools.Single(tool => tool.Name == AIAgentConstants.AgenticInquiryAcceptance))
                    .InvokeAsync(new AIFunctionArguments(), cancellationToken);
                return new AgentResponse();
            }
            probe.Entered.TrySetResult();
            await probe.Release.Task.WaitAsync(cancellationToken);
            return new AgentResponse(new ChatMessage(ChatRole.Assistant, $"reply: {messages.Single().Text}"));
        }

        protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
            IEnumerable<ChatMessage> messages, AgentSession? session, AgentRunOptions? options,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        private sealed class LocalSession : AgentSession;
    }
}
