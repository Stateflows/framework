using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Extensions.MicrosoftAgentFramework.AIAgents.Classes;
using Stateflows.MAF.AIAgents.Registration;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Actions;
using Stateflows.Actions.Context.Interfaces;
using Stateflows.Common.Attributes;
using Stateflows.Entities;
using Stateflows.Extensions.MicrosoftAgentFramework.Agents.Classes;
using Stateflows.MAF.AIAgents.Events;
using Stateflows.StateMachines.Registration.Interfaces;

namespace Stateflows.MAF.AIAgents.Classes;

internal class AIAgentAction(
    IServiceProvider serviceProvider,
    IActionContext actionContext,
    IBehaviorContext behaviorContext,
    IExecutionContext executionContext) : IAction,
    IConfigurable<AIAgentFactoryAsync>,
    IConfigurable<AIAgentBuildAction?>,
    IConfigurable<IStateMachineMetadataBuilder>,
    IEventConsumer<string>,
    // IEventConsumer<ChatMessage>,
    IEventConsumer<AgenticMessage>,
    IEventConsumer<AgenticChatInquiry>,
    IEventProducer<AgenticMessage>
    // IEventProducer<AgentResponseUpdate>
{
    public Dictionary<Type, ChatMessageConverterHolder> EventFormatters { get; } = new();
    public Dictionary<Type, ChatMessageConverterHolder> TokenFormatters { get; } = new();
    public Dictionary<string, ChatMessageConverterHolder> PayloadFormatters { get; } = new(StringComparer.Ordinal);
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? InitialPrompt { get; set; }
    public EntityScope? SessionEntityScope { get; set; }
    public string? SessionEntityName { get; set; }
    public HashSet<string> ExposedTransitionGroups { get; } = new(StringComparer.Ordinal);
    public bool ExposeDefaultTransitionGroup { get; set; }

    public virtual async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        const string sessionDataKey = "system::aiAgentSession";
        
        var tools = new List<AITool>();

        if (StateMachineMetadata is not null && StateMachineMetadata.StateMachineMetadata.TryGetValue(AIAgentConstants.Transitions, out var agenticTransitionsObj))
        {
            var agenticTransitions = agenticTransitionsObj as List<Dictionary<string, object>> ?? [];
            if (agenticTransitions.Any())
            {
                tools.AddRange(agenticTransitions
                    .Where(transition => transition.TryGetValue(AIAgentConstants.TransitionGroup, out var group)
                        ? group is string name && ExposedTransitionGroups.Contains(name)
                        : ExposeDefaultTransitionGroup)
                    .Select(agenticTransition =>
                        AIFunctionFactory.Create(
                            () => DispatchAgenticTransitionAsync((string)agenticTransition[AIAgentConstants.GuardValue]),
                            // () => actionContext.Values.SetAsync(AIAgentConstants.GuardKey, agenticTransition.GetValueOrDefault(AIAgentConstants.GuardValue) as string),
                            new AIFunctionFactoryOptions()
                            {
                                Name = agenticTransition.GetValueOrDefault(AIAgentConstants.TransitionName) as string,
                                Description = agenticTransition.GetValueOrDefault(AIAgentConstants.TransitionDescription) as string
                            }
                        )
                    )
                );
            }
        }

        if (actionContext.HasTokensOfType<AgenticChatInquiry>())
        {
            var inquiry = actionContext.GetTokensOfType<AgenticChatInquiry>().First();
            tools.Add(AIFunctionFactory.Create(() => AcceptInquiryAsync(inquiry),
                new AIFunctionFactoryOptions()
                {
                    Name = AIAgentConstants.AgenticInquiryAcceptance,
                    Description = $"Call it if this statement is true: {inquiry.Message.Text}"
                }
            ));
        }
        
        var agent = await AIAgentFactoryAsync(actionContext.ServiceProvider, tools.ToArray());
        var sessionDataString = string.Empty;
        if (SessionEntityScope is not null)
        {
            var execution = (IActionDelegateContext)executionContext;
            var scopeId = SessionEntityScope switch
            {
                EntityScope.Parent when execution.TryGetParentBehaviorContext(out var parent) => parent.Id,
                EntityScope.Owner when execution.TryGetOwnerBehaviorContext(out var owner) => owner.Id,
                _ => throw new InvalidOperationException($"Agent session {SessionEntityScope} behavior is unavailable.")
            };
            await SessionEntityValidation.ValidateAsync(serviceProvider, scopeId, SessionEntityName!);
            var result = SessionEntityScope switch
            {
                EntityScope.Parent when execution.TryGetParentBehaviorContext(out var parent) =>
                    await parent.TryGetFieldAsync<string>(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData)),
                EntityScope.Owner when execution.TryGetOwnerBehaviorContext(out var owner) =>
                    await owner.TryGetFieldAsync<string>(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData)),
                _ => throw new InvalidOperationException($"Agent session {SessionEntityScope} behavior is unavailable.")
            };
            if (!result.Success)
                throw new InvalidOperationException($"Unable to read session entity '{SessionEntityName}' in {SessionEntityScope} scope.");
            sessionDataString = result.Field;
        }
        else
        {
            sessionDataString = await actionContext.Values.GetOrDefaultAsync(sessionDataKey, string.Empty);
        }
        
        var session = string.IsNullOrWhiteSpace(sessionDataString)
            ? await agent.CreateSessionAsync(cancellationToken: cancellationToken)
            : await agent.DeserializeSessionAsync(JsonElement.Parse(sessionDataString), cancellationToken: cancellationToken);

        List<ChatMessage> chatMessages = [];
        
        chatMessages.AddRange(
            actionContext.GetTokensOfType<string>()
                .Select(s => 
                    new ChatMessage
                    {
                        Role = ChatRole.User,
                        Contents = [ new TextContent(s)]
                    }
                )
        );
        
        // chatMessages.AddRange(actionContext.GetTokensOfType<ChatMessage>());
        
        chatMessages.AddRange(actionContext.GetTokensOfType<AgenticChatInquiry>().Select(t =>
            new ChatMessage
            {
                Role = ChatRole.User,
                Contents = [ new TextContent($"There is the inquiry about the statement: {GetInquiryText(t.Message)}") ]
            }
        ));
        
        chatMessages.AddRange(actionContext
            .GetTokensOfType<AgenticMessage>()
            .Select(t => t.ToChatMessage())
        );

        if (PayloadFormatters.Count != 0 || EventFormatters.Count != 0 || TokenFormatters.Count != 0)
        {
            var agentContext = new AIAgentContext(actionContext, actionContext, actionContext);
            foreach (var formatter in PayloadFormatters.Values)
            {
                chatMessages.AddRange(await formatter.ConvertAsync(agentContext, cancellationToken));
            }
            var formatters = executionContext.ExecutionTrigger is TokensInputEvent
                ? TokenFormatters
                : EventFormatters;
            foreach (var formatter in formatters.Values)
            {
                chatMessages.AddRange(await formatter.ConvertAsync(agentContext, cancellationToken));
            }
        }

        if (InitialPrompt != null && actionContext.HasTokensOfType<Initialize>())
        {
            chatMessages.Add(
                new ChatMessage
                {
                    Role = ChatRole.System,
                    AuthorName = "System",
                    Contents = [ new TextContent(InitialPrompt) ]
                }
            );
        }

        if (chatMessages.Any())
        {
            foreach (var chatMessage in chatMessages)
            {
                foreach (var chatMessageContent in chatMessage.Contents)
                {
                    Debug.WriteLine($">>> user: {chatMessageContent}");
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!chatMessages.Any())
        {
            return;
        }

        var response = await agent.RunAsync(chatMessages, session, cancellationToken: cancellationToken);

        Debug.WriteLine($">>> agent: '{response.Text}'");

        var messages = response.Messages.Select(AgenticMessage.FromChatMessage).ToArray();
        if (EventHeaderValues.Get<BehaviorCall>(executionContext.Headers, BehaviorCall.HeaderName) != null)
        {
            actionContext.OutputRange(messages);
        }
        else if (((IActionDelegateContext)executionContext).TryGetOwnerBehaviorContext(out var ownerBehaviorContext))
        {
            ownerBehaviorContext.PublishRange(messages, _ => { });
        }
        else
        {
            behaviorContext.PublishRange(messages, _ => { });
        }

        var sessionData = await agent.SerializeSessionAsync(session, cancellationToken: cancellationToken);
        if (SessionEntityScope is not null)
        {
            var execution = (IActionDelegateContext)executionContext;
            var saved = SessionEntityScope switch
            {
                EntityScope.Parent when execution.TryGetParentBehaviorContext(out var parent) =>
                    await parent.TrySetFieldAsync(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData), sessionData.GetRawText()),
                EntityScope.Owner when execution.TryGetOwnerBehaviorContext(out var owner) =>
                    await owner.TrySetFieldAsync(SessionEntityName!, nameof(AIAgentSessionEntity.AIAgentSessionData), sessionData.GetRawText()),
                _ => throw new InvalidOperationException($"Agent session {SessionEntityScope} behavior is unavailable.")
            };
            if (!saved)
                throw new InvalidOperationException($"Unable to write session entity '{SessionEntityName}' in {SessionEntityScope} scope.");
        }
        else
        {
            await actionContext.Values.SetAsync(sessionDataKey, sessionData.GetRawText());
        }
    }

    private static string GetInquiryText(ChatMessage message)
        => string.IsNullOrWhiteSpace(message.Text)
            ? message.ToString()
            : message.Text;

    private Task<SendResult> DispatchAgenticTransitionAsync(string marker)
    {
        var execution = (IActionDelegateContext)executionContext;
        if (!execution.TryGetParentBehaviorContext(out var parent))
            throw new InvalidOperationException("The agent has no parent state machine.");
        return parent.DispatchAsync(new AgenticTransition { TransitionMarker = marker });
    }

    private Task<SendResult> AcceptInquiryAsync(AgenticChatInquiry inquiry)
    {
        var execution = (IActionDelegateContext)executionContext;
        if (!execution.TryGetParentBehaviorContext(out var parent))
            throw new InvalidOperationException("The agent has no parent state machine.");
        var headers = new Dictionary<string, object>(inquiry.GuardTriggerHolder.Headers);
        var previous = headers.TryGetValue(EventHeaderNames.TransitionGuardInquiryAcceptance, out var accepted)
            ? accepted switch
            {
                string guard => new[] { guard },
                string[] guards => guards,
                _ => throw new InvalidOperationException("Invalid agent guard acceptance header.")
            }
            : Array.Empty<string>();
        headers[EventHeaderNames.TransitionGuardInquiryAcceptance] = previous.Append(inquiry.GuardIdentifier).Distinct(StringComparer.Ordinal).ToArray();
        var dispatch = typeof(AIAgentAction).GetMethod(nameof(DispatchInquiryAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        return (Task<SendResult>)dispatch.MakeGenericMethod(inquiry.GuardTriggerHolder.PayloadType)
            .Invoke(null, [parent, inquiry.GuardTriggerHolder.BoxedPayload, headers])!;
    }

    private static Task<SendResult> DispatchInquiryAsync<TEvent>(IParentBehaviorContext parent, TEvent value, IDictionary<string, object> headers)
        => parent.DispatchAsync(value, headers);

    protected virtual AIAgentFactoryAsync AIAgentFactoryAsync { get; private set; } = null!;

    AIAgentFactoryAsync IConfigurable<AIAgentFactoryAsync>.Configuration
    {
        set => AIAgentFactoryAsync = value;
    }

    protected AIAgentBuildAction? AgentBuildAction { get; private set; }

    AIAgentBuildAction? IConfigurable<AIAgentBuildAction?>.Configuration
    {
        set => AgentBuildAction = value;
    }

    protected IStateMachineMetadataBuilder? StateMachineMetadata { get; private set; }

    IStateMachineMetadataBuilder IConfigurable<IStateMachineMetadataBuilder>.Configuration
    {
        set => StateMachineMetadata = value;
    }
}

internal class AIAgentAction<TAgent>(
    IServiceProvider serviceProvider,
    IActionContext actionContext,
    IBehaviorContext behaviorContext,
    IExecutionContext executionContext
) : AIAgentAction(serviceProvider, actionContext, behaviorContext, executionContext)
    where TAgent : class, IAIAgent
{
    protected override AIAgentFactoryAsync AIAgentFactoryAsync
        => async (serviceProvider, tools) =>
        {
            var agentContext = new AIAgentContext(actionContext, actionContext, actionContext);
            var agentBehavior = await StateflowsActivator.CreateModelElementInstanceAsync<TAgent>(actionContext.ServiceProvider);
            if (agentBehavior.InitialPrompt != null && InitialPrompt == null)
            {
                InitialPrompt = agentBehavior.InitialPrompt;
            }
            var agent = await agentBehavior.BuildAgentAsync(agentContext, tools);

            return agent;
        };
}