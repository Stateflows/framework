using Microsoft.Extensions.AI;
using Stateflows.Common;
using Stateflows.Common.Attributes;
using Stateflows.Entities;
using Stateflows.Actions.Registration.Interfaces;
using Stateflows.Extensions.MicrosoftAgentFramework.Agents.Classes;
using Stateflows.MAF.AIAgents.Classes;

namespace Stateflows.MAF.AIAgents.Registration;

internal class AIAgentBuilder(IActionBuilder<AIAgentAction> actionBuilder) : IAIAgentBuilder
{
    public IAIAgentBuilder ExposeAgenticTransitionGroup(params string[] transitionsGroupNames)
    {
        ArgumentNullException.ThrowIfNull(transitionsGroupNames);
        foreach (var name in transitionsGroupNames)
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var names = transitionsGroupNames.ToArray();
        actionBuilder.Configure(agent => agent.ExposedTransitionGroups.UnionWith(names));
        return this;
    }

    public IAIAgentBuilder ExposeDefaultAgenticTransitionGroup()
    {
        actionBuilder.Configure(agent => agent.ExposeDefaultTransitionGroup = true);
        return this;
    }

    public IAIAgentBuilder SetSessionEntity(EntityScope scope, string? entityName = null)
    {
        if (scope is not EntityScope.Parent and not EntityScope.Owner)
            throw new ArgumentOutOfRangeException(nameof(scope), "Session entities must belong to the parent or owner behavior.");
        if (entityName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(entityName);
        var name = entityName ?? Entity<AIAgentSessionEntity>.Name;
        actionBuilder.Configure(agent =>
        {
            agent.SessionEntityScope = scope;
            agent.SessionEntityName = name;
        });
        return this;
    }

    public IAIAgentBuilder SetName(string name)
    {
        actionBuilder.Configure(f => f.Name = name);
        return this;
    }

    public IAIAgentBuilder SetDescription(string description)
    {
        actionBuilder.Configure(f => f.Description = description);
        return this;
    }

    public IAIAgentBuilder SetInitialPrompt(string initialPrompt)
    {
        actionBuilder.Configure(f => f.InitialPrompt = initialPrompt);
        return this;
    }

    public IAIAgentBuilder AddConsumedEvent<TEvent>(Func<IAIAgentContext, TEvent, Task<ChatMessage>> eventFormatterAsync)
    {
        actionBuilder.Configure(f => f.EventFormatters[typeof(TEvent)] = new ChatMessageConverterHolder<TEvent>(new DelegateChatMessageConverter<TEvent>(eventFormatterAsync)));
        actionBuilder.AddConsumedEvent<TEvent>();
        return this;
    }

    public IAIAgentBuilder AddConsumedPayloadEvent(IReadOnlyList<string> eventNames, Func<IAIAgentContext, Payload, Task<ChatMessage>> eventFormatterAsync)
    {
        ArgumentNullException.ThrowIfNull(eventNames);
        ArgumentNullException.ThrowIfNull(eventFormatterAsync);
        var names = eventNames.ToArray();
        actionBuilder.AddConsumedPayloadEvent(names);
        actionBuilder.Configure(f =>
        {
            foreach (var name in names)
                f.PayloadFormatters[name] = new PayloadChatMessageConverterHolder(name, new DelegateChatMessageConverter<Payload>(eventFormatterAsync));
        });
        return this;
    }

    public IAIAgentBuilder AddConsumedToken<TToken>(Func<IAIAgentContext, TToken, Task<ChatMessage>> tokenFormatterAsync)
    {
        actionBuilder.Configure(f => f.TokenFormatters[typeof(TToken)] = new ChatMessageConverterHolder<TToken>(new DelegateChatMessageConverter<TToken>(tokenFormatterAsync)));
        actionBuilder.AddConsumedToken<TToken>();
        return this;
    }
}