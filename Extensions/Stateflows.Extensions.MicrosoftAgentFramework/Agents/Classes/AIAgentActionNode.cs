using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Stateflows.Activities;
using Stateflows.Activities.Context.Interfaces;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Attributes;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Stateflows.Extensions.MicrosoftAgentFramework.AIAgents.Classes;
using Stateflows.MAF.AIAgents.Registration;

namespace Stateflows.MAF.AIAgents.Classes;

/// <summary>Runs a framework agent within an activity action node and emits its response as an output token.</summary>
/// <param name="activityContext">The activity context used to resolve services and access the current behavior.</param>
/// <param name="agentResponses">The output-token sink for generated agent responses.</param>
/// <param name="chatMessages">The incoming chat message tokens supplied to the agent.</param>
/// <param name="stringMessages">The incoming string tokens converted to user chat messages.</param>
public class AIAgentActionNode(
    IActivityContext activityContext,
    IOutputTokens<AgentResponse> agentResponses,
    IOptionalInputTokens<ChatMessage> chatMessages,
    IOptionalInputTokens<AgenticMessage> agenticMessages,
    IOptionalInputTokens<string> stringMessages
) : IActionNode,
    IConfigurable<AIAgentFactoryAsync>,
    IConfigurable<AIAgentBuildAction?>
{
    /// <summary>Gets or sets the behavior scope containing the session entity.</summary>
    public EntityScope? SessionEntityScope { get; set; }
    /// <summary>Gets or sets the registered session entity name.</summary>
    public string? SessionEntityName { get; set; }

    /// <summary>Creates an agent, runs it with the available chat or string inputs, and adds its response token.</summary>
    /// <param name="cancellationToken">A token that can cancel action execution.</param>
    /// <returns>A task that completes after the response is added to the output token stream.</returns>
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var agent = await AIAgentFactoryAsync(activityContext.ServiceProvider, []);
        var node = activityContext.ServiceProvider.GetRequiredService<INodeContext>();
        var sessionKey = $"system::aiAgentSession::{node.Identifier ?? throw new InvalidOperationException("The agent node has no definition identifier.")}";
        string? savedData;
        if (SessionEntityScope is EntityScope.Parent)
        {
            await SessionEntityValidation.ValidateAsync(activityContext.ServiceProvider, activityContext.Id, SessionEntityName!);
            var result = await activityContext.TryGetFieldAsync<string>(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData));
            if (!result.Success)
                throw new InvalidOperationException($"Unable to read session entity '{SessionEntityName}' in parent scope.");
            savedData = result.Field;
        }
        else if (SessionEntityScope is EntityScope.Owner)
        {
            if (!activityContext.IsEmbedded)
                throw new InvalidOperationException("The activity has no owner behavior.");
            var owner = activityContext.ServiceProvider.GetRequiredService<IOwnerBehaviorContext>();
            await SessionEntityValidation.ValidateAsync(activityContext.ServiceProvider, owner.Id, SessionEntityName!);
            var result = await owner.TryGetFieldAsync<string>(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData));
            if (!result.Success)
                throw new InvalidOperationException($"Unable to read session entity '{SessionEntityName}' in owner scope.");
            savedData = result.Field;
        }
        else
            savedData = await activityContext.Values.GetOrDefaultAsync(sessionKey, string.Empty);

        var session = string.IsNullOrWhiteSpace(savedData)
            ? await agent.CreateSessionAsync(cancellationToken: cancellationToken)
            : await agent.DeserializeSessionAsync(JsonElement.Parse(savedData), cancellationToken: cancellationToken);
        
        var messages = chatMessages
            .Concat(agenticMessages.Select(message => message.ToChatMessage()))
            .Concat(stringMessages.Select(message => new ChatMessage(ChatRole.User, message)))
            .ToArray();
        var response = messages.Length > 0
            ? await agent.RunAsync(messages, session, cancellationToken: cancellationToken)
            : await agent.RunAsync(session, cancellationToken: cancellationToken);
                
        // await foreach (var response in responseStream.WithCancellation(cancellationToken))
        {
            agentResponses.Add(response);
            // activityContext.Publish(response);
        }
        
        var sessionData = (await agent.SerializeSessionAsync(session, cancellationToken: cancellationToken)).GetRawText();
        if (SessionEntityScope is EntityScope.Parent)
        {
            if (!await activityContext.TrySetFieldAsync(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData), sessionData))
                throw new InvalidOperationException($"Unable to write session entity '{SessionEntityName}' in parent scope.");
        }
        else if (SessionEntityScope is EntityScope.Owner)
        {
            var owner = activityContext.ServiceProvider.GetRequiredService<IOwnerBehaviorContext>();
            if (!await owner.TrySetFieldAsync(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData), sessionData))
                throw new InvalidOperationException($"Unable to write session entity '{SessionEntityName}' in owner scope.");
        }
        else
            await activityContext.Values.SetAsync(sessionKey, sessionData);
                
        // await activityContext.Values.SetAsync(agentThreadKey, agentThread);
    }

    /// <summary>Gets the factory used to create the framework agent for this action node.</summary>
    protected virtual AIAgentFactoryAsync AIAgentFactoryAsync { get; private set; } = null!;

    // protected virtual AgentThreadFactoryAsync AgentThreadFactoryAsync { get; private set; } =
    //     chatHistory => Task.FromResult<AgentThread>(new ChatHistoryAgentThread(chatHistory));

    AIAgentFactoryAsync IConfigurable<AIAgentFactoryAsync>.Configuration
    {
        set => AIAgentFactoryAsync = value;
    }

    /// <summary>Gets the optional configuration action supplied during agent registration.</summary>
    protected virtual AIAgentBuildAction? AgentBuildAction { get; private set; }
    AIAgentBuildAction? IConfigurable<AIAgentBuildAction?>.Configuration
    {
        set => AgentBuildAction = value;
    }
}

/// <summary>Creates a typed Stateflows agent behavior and runs it within an activity action node.</summary>
/// <typeparam name="TAgent">The Stateflows agent implementation type.</typeparam>
/// <param name="activityContext">The activity context used to resolve services and access the current behavior.</param>
/// <param name="agentResponses">The output-token sink for generated agent responses.</param>
/// <param name="chatMessages">The incoming chat message tokens supplied to the agent.</param>
/// <param name="stringMessages">The incoming string tokens converted to user chat messages.</param>
/// <param name="input">The activity input used to provide agent-consumed tokens.</param>
/// <param name="output">The activity output used to publish agent outputs.</param>
public class AIAgentActionNode<TAgent>(
    IActivityContext activityContext, 
    IOutputTokens<AgentResponse> agentResponses,
    IOptionalInputTokens<ChatMessage> chatMessages,
    IOptionalInputTokens<AgenticMessage> agenticMessages,
    IOptionalInputTokens<string> stringMessages,
    IExecutionContext executionContext
)
    : AIAgentActionNode(activityContext, agentResponses, chatMessages, agenticMessages, stringMessages),
    ITokenConsumer<string>,
    ITokenConsumer<ChatMessage>
    where TAgent : class, IAIAgent
{
    /// <summary>Creates the typed agent behavior, builds its framework agent, and supplies the available activity tools.</summary>
    protected override AIAgentFactoryAsync AIAgentFactoryAsync
        => async (_, tools) =>
        {
            var actionContext = executionContext as Stateflows.Activities.Context.Interfaces.IActionContext
                ?? throw new InvalidOperationException("The agent must run in an activity action context.");
            var agentContext = new AIAgentContext(activityContext, actionContext, actionContext);
            var agentBehavior = await StateflowsActivator.CreateModelElementInstanceAsync<TAgent>(activityContext.ServiceProvider);
            var agent = await agentBehavior.BuildAgentAsync(agentContext, tools);

            return agent;
        };
}