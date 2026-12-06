using Microsoft.Extensions.AI;
using Stateflows.Common;
using Stateflows.Common.Attributes;

namespace Stateflows.MAF.AIAgents;

/// <summary>Configures agent metadata, prompts, and event/token formatting for a registered agent action.</summary>
public interface IAIAgentBuilder
{
    /// <summary>Selects an entity owned by the parent or owner behavior for session persistence.</summary>
    /// <param name="scope">The parent or owner behavior.</param>
    /// <param name="entityName">The registered name, or null for the default session entity name.</param>
    /// <returns>This builder for chaining.</returns>
    IAIAgentBuilder SetSessionEntity(EntityScope scope, string? entityName = null);

    /// <summary>Exposes agentic transitions belonging to the named groups as tools.</summary>
    /// <param name="transitionsGroupNames">Names of the agentic transition groups whose transitions are exposed as
    /// agent tools.</param>
    /// <returns>The current builder for continued configuration.</returns>
    IAIAgentBuilder ExposeAgenticTransitionGroup(params string[] transitionsGroupNames);

    /// <summary>Exposes ungrouped agentic transitions as tools.</summary>
    /// <returns>The current builder for continued configuration.</returns>
    IAIAgentBuilder ExposeDefaultAgenticTransitionGroup();

    /// <summary>Sets the name supplied to the framework agent configuration.</summary>
    /// <param name="name">The agent name.</param>
    /// <returns>This builder for chaining.</returns>
    IAIAgentBuilder SetName(string name);
    /// <summary>Sets the description supplied to the framework agent configuration.</summary>
    /// <param name="description">The agent description.</param>
    /// <returns>This builder for chaining.</returns>
    IAIAgentBuilder SetDescription(string description);
    /// <summary>Sets the initial prompt supplied to the framework agent.</summary>
    /// <param name="initialPrompt">The prompt text.</param>
    /// <returns>This builder for chaining.</returns>
    IAIAgentBuilder SetInitialPrompt(string initialPrompt);
    /// <summary>Registers a formatter for consumed events of a CLR event type.</summary>
    /// <typeparam name="TEvent">The event type consumed by the agent.</typeparam>
    /// <param name="eventFormatterAsync">Asynchronously converts the event and agent context to a chat message.</param>
    /// <returns>This builder for chaining.</returns>
    IAIAgentBuilder AddConsumedEvent<TEvent>(Func<IAIAgentContext, TEvent, Task<ChatMessage>> eventFormatterAsync);
    /// <summary>Registers a formatter for each consumed payload name.</summary>
    /// <param name="eventNames">The registered payload names.</param>
    /// <param name="eventFormatterAsync">Asynchronously converts the payload and agent context to a chat message.</param>
    /// <returns>This builder for chaining.</returns>
    IAIAgentBuilder AddConsumedPayloadEvent(IReadOnlyList<string> eventNames, Func<IAIAgentContext, Payload, Task<ChatMessage>> eventFormatterAsync);
    /// <summary>Registers a formatter for consumed tokens of a CLR token type.</summary>
    /// <typeparam name="TToken">The token type consumed by the agent.</typeparam>
    /// <param name="tokenFormatterAsync">Asynchronously converts the token and agent context to a chat message.</param>
    /// <returns>This builder for chaining.</returns>
    IAIAgentBuilder AddConsumedToken<TToken>(Func<IAIAgentContext, TToken, Task<ChatMessage>> tokenFormatterAsync);
}