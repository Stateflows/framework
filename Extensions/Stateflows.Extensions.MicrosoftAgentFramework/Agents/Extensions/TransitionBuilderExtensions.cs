using Microsoft.Extensions.AI;
using Stateflows.Common;
using Stateflows.Common.Utilities;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Registration.Interfaces;

namespace Stateflows.MAF.AIAgents.Extensions;

/// <summary>Provides effects and guards that dispatch messages to active agents.</summary>
public static class TransitionBuilderExtensions
{
    /// <summary>Dispatches a message to the state machine's active do-behaviors.</summary>
    public static ITransitionBuilder<TEvent> AddAgentEffect<TEvent>(
        this ITransitionBuilder<TEvent> builder, Func<TEvent, AIContent> contentFactory)
        => builder.AddEffect(c => c.Behavior.DispatchAsync(CreateMessage(contentFactory(c.Event))));

    /// <summary>Dispatches a message from an internal transition to active do-behaviors.</summary>
    public static IInternalTransitionBuilder<TEvent> AddAgentEffect<TEvent>(
        this IInternalTransitionBuilder<TEvent> builder, Func<TEvent, AIContent> contentFactory)
        => builder.AddEffect(c => c.Behavior.DispatchAsync(CreateMessage(contentFactory(c.Event))));

    /// <summary>Asks an agent to evaluate a transition guard.</summary>
    public static ITransitionBuilder<TEvent> AddAgentGuard<TEvent>(
        this ITransitionBuilder<TEvent> builder, Func<TEvent, AIContent> contentFactory)
    {
        var guardId = Guid.NewGuid().ToString("N");
        return builder.AddGuard(c => EvaluateGuardAsync(c, contentFactory, guardId));
    }

    /// <summary>Asks an agent to evaluate an internal transition guard.</summary>
    public static IInternalTransitionBuilder<TEvent> AddAgentGuard<TEvent>(
        this IInternalTransitionBuilder<TEvent> builder, Func<TEvent, AIContent> contentFactory)
    {
        var guardId = Guid.NewGuid().ToString("N");
        return builder.AddGuard(c => EvaluateGuardAsync(c, contentFactory, guardId));
    }

    private static AgenticMessage CreateMessage(AIContent content)
        => AgenticMessage.FromChatMessage(new ChatMessage(ChatRole.System, [content]));

    private static async Task<bool> EvaluateGuardAsync<TEvent>(
        ITransitionContext<TEvent> context, Func<TEvent, AIContent> contentFactory, string guardId)
    {
        if (context.Headers.TryGetValue(EventHeaderNames.TransitionGuardInquiryAcceptance, out var accepted))
        {
            if (accepted is string acceptedGuard && acceptedGuard == guardId)
                return true;
            if (accepted is string[] acceptedGuards && acceptedGuards.Contains(guardId, StringComparer.Ordinal))
                return true;
        }

        var continuation = context.Event.ToEventHolder(context.Headers);
        // The accepted continuation is a new delivery; repeated acceptance of this inquiry shares its ID.
        continuation.Headers[EventHeaderNames.EventId] = Guid.NewGuid();
        await context.Behavior.DispatchAsync(new AgenticChatInquiry
        {
            Message = new ChatMessage(ChatRole.System, [contentFactory(context.Event)]),
            GuardTriggerHolder = continuation,
            GuardIdentifier = guardId
        });
        return false;
    }
}
