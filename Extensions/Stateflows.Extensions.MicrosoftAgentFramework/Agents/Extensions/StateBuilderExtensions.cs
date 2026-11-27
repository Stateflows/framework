using System.Reflection;
using Microsoft.Extensions.AI;
using Stateflows.Common;
using Stateflows.Common.Exceptions;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.Extensions.MicrosoftAgentFramework.Agents.Classes;
using Stateflows.MAF.AIAgents.Registration;
using Stateflows.MAF.AIAgents.Classes;
using Stateflows.MAF.AIAgents.Events;
using Stateflows.StateMachines;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Registration.Interfaces;
using Stateflows.StateMachines.Registration.Interfaces.Base;

namespace Stateflows.MAF.AIAgents.Extensions;

/// <summary>Provides agent and agentic-transition operations for state-machine state builders.</summary>
public static class StateBuilderExtensions
{
    public static IBehaviorStateBuilder AddDoAIAgent(this IStateBuilder stateBuilder, AIAgentFactory aiAgentFactory, AIAgentBuildAction? buildAction = null)
        => AddDoAIAgent(stateBuilder, (sp, tools) => Task.FromResult(aiAgentFactory(sp, tools)), buildAction);
    
    public static IBehaviorStateBuilder AddDoAIAgent(this IStateBuilder stateBuilder, AIAgentFactoryAsync aiAgentFactoryAsync, AIAgentBuildAction? buildAction = null)
        => stateBuilder.AddDoAction<AIAgentAction>(b =>
        {
            b.AddConfiguration(aiAgentFactoryAsync);
            b.AddConfiguration((IStateMachineMetadataBuilder)stateBuilder);
            buildAction?.Invoke(new AIAgentBuilder(b));
            b.SetCustomBehaviorClassType(MAFBehaviorType.AIAgent);
        });
    
    private static void AddTypedToken<TAgent, TToken>(IAIAgentBuilder builder)
        where TAgent : class, ITokenConsumerAIAgent<TToken>
        => builder.AddConsumedToken<TToken>(TAgent.FormatTokenAsync);

    private static void AddTypedEvent<TAgent, TEvent>(IAIAgentBuilder builder)
        where TAgent : class, IEventConsumerAIAgent<TEvent>
        => builder.AddConsumedEvent<TEvent>(TAgent.FormatEventAsync);
    
    public static IBehaviorStateBuilder AddDoAIAgent<TAIAgent>(this IStateBuilder stateBuilder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent
        => AddTypedDoAIAgent<TAIAgent, IBehaviorStateBuilder>(stateBuilder, buildAction);

    private static TReturn AddTypedDoAIAgent<TAIAgent, TReturn>(IStateDoAction<TReturn> stateBuilder, AIAgentBuildAction? buildAction)
        where TAIAgent : class, IAIAgent
        => stateBuilder.AddDoAction<AIAgentAction<TAIAgent>>(b =>
        {
            var agentType = typeof(TAIAgent);
            var consumedInterfaces = agentType
                .GetInterfaces()
                .Where(
                    i => i.IsGenericType && (
                        i.GetGenericTypeDefinition() == typeof(ITokenConsumerAIAgent<>) || 
                        i.GetGenericTypeDefinition() == typeof(IEventConsumerAIAgent<>)
                    )
                )
                .ToArray();
    
            b.AddConfiguration((IStateMachineMetadataBuilder)stateBuilder);
            var agentBuilder = new AIAgentBuilder(b);
            buildAction?.Invoke(agentBuilder);
            foreach (var consumedInterface in consumedInterfaces)
            {
                var methodName = consumedInterface.GetGenericTypeDefinition() == typeof(ITokenConsumerAIAgent<>)
                    ? nameof(AddTypedToken)
                    : nameof(AddTypedEvent);
                var method = typeof(StateBuilderExtensions).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic)!;
                method.MakeGenericMethod(typeof(TAIAgent), consumedInterface.GetGenericArguments()[0]).Invoke(null, [agentBuilder]);
            }
            b.SetCustomBehaviorClassType(MAFBehaviorType.AIAgent);
        });

    /// <summary>Adds an agent do-behavior to a composite state.</summary>
    public static IBehaviorCompositeStateBuilder AddDoAIAgent<TAIAgent>(this ICompositeStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorCompositeStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to an initialized composite state.</summary>
    public static IBehaviorInitializedCompositeStateBuilder AddDoAIAgent<TAIAgent>(this IInitializedCompositeStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorInitializedCompositeStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to a finalized composite state.</summary>
    public static IBehaviorFinalizedCompositeStateBuilder AddDoAIAgent<TAIAgent>(this IFinalizedCompositeStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorFinalizedCompositeStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to an orthogonal state.</summary>
    public static IBehaviorOrthogonalStateBuilder AddDoAIAgent<TAIAgent>(this IOrthogonalStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorOrthogonalStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to an inherited state.</summary>
    public static IBehaviorOverridenStateBuilder AddDoAIAgent<TAIAgent>(this IOverridenStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorOverridenStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to an inherited regionalized state.</summary>
    public static IBehaviorOverridenRegionalizedStateBuilder AddDoAIAgent<TAIAgent>(this IOverridenRegionalizedStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorOverridenRegionalizedStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to an inherited composite state.</summary>
    public static IBehaviorOverridenCompositeStateBuilder AddDoAIAgent<TAIAgent>(this IOverridenCompositeStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorOverridenCompositeStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to an inherited regionalized composite state.</summary>
    public static IBehaviorOverridenRegionalizedCompositeStateBuilder AddDoAIAgent<TAIAgent>(this IOverridenRegionalizedCompositeStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorOverridenRegionalizedCompositeStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to a finalized inherited composite state.</summary>
    public static IBehaviorFinalizedOverridenCompositeStateBuilder AddDoAIAgent<TAIAgent>(this IFinalizedOverridenCompositeStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorFinalizedOverridenCompositeStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to a finalized inherited regionalized composite state.</summary>
    public static IBehaviorFinalizedOverridenRegionalizedCompositeStateBuilder AddDoAIAgent<TAIAgent>(this IFinalizedOverridenRegionalizedCompositeStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorFinalizedOverridenRegionalizedCompositeStateBuilder>(builder, buildAction);

    /// <summary>Adds an agent do-behavior to an inherited orthogonal state.</summary>
    public static IBehaviorOverridenOrthogonalStateBuilder AddDoAIAgent<TAIAgent>(this IOverridenOrthogonalStateBuilder builder, AIAgentBuildAction? buildAction = null)
        where TAIAgent : class, IAIAgent => AddTypedDoAIAgent<TAIAgent, IBehaviorOverridenOrthogonalStateBuilder>(builder, buildAction);

    /// <summary>Adds a factory-created agent do-behavior to a state builder.</summary>
    public static TReturn AddDoAIAgent<TReturn>(this IStateDoAction<TReturn> builder, AIAgentFactoryAsync factory, AIAgentBuildAction? buildAction = null)
        => builder.AddDoAction<AIAgentAction>(b =>
        {
            b.AddConfiguration(factory);
            b.AddConfiguration((IStateMachineMetadataBuilder)builder);
            buildAction?.Invoke(new AIAgentBuilder(b));
            b.SetCustomBehaviorClassType(MAFBehaviorType.AIAgent);
        });

    /// <summary>Adds a factory-created agent do-behavior to a state builder.</summary>
    public static TReturn AddDoAIAgent<TReturn>(this IStateDoAction<TReturn> builder, AIAgentFactory factory, AIAgentBuildAction? buildAction = null)
        => builder.AddDoAIAgent((services, tools) => Task.FromResult(factory(services, tools)), buildAction);
    
    private static TransitionBuildAction<AgenticTransition> PrepareAgenticTransition(string targetStateName, string description, DefaultTransitionBuildAction? buildAction = null)
        => b =>
        {
            var stateMetadata = ((IStateMachineMetadataBuilder)b).StateMachineMetadata;
            var transitionMetadata = ((IMetadataBuilder)b).Metadata;
            
            List<Dictionary<string, object>>? agenticTransitions;
            if (!stateMetadata.TryGetValue(AIAgentConstants.Transitions, out var agenticTransitionsObj))
            {
                agenticTransitions = [];
                stateMetadata[AIAgentConstants.Transitions] = agenticTransitions;
            }
            else
            {
                agenticTransitions = (List<Dictionary<string, object>>)agenticTransitionsObj;
            }
            
            agenticTransitions.Add(transitionMetadata);
            
            var marker = Guid.NewGuid().ToString();
            b
                .AddMetadata(AIAgentConstants.ExtensionMode, AIAgentConstants.AgenticTransition)
                .AddMetadata(AIAgentConstants.TransitionName, $"transition_{Guid.NewGuid():N}")
                .AddMetadata(AIAgentConstants.TransitionDescription, description)
                .AddMetadata(AIAgentConstants.GuardValue, marker)
                .AddGuard(c => c.Event.TransitionMarker == marker);
            // .AddGuard(Guards.Global.Value(AIAgentConstants.GuardKey).IsEqualTo(marker));

            buildAction?.Invoke(b as IDefaultTransitionBuilder);
        };
    
    // private static TransitionBuildAction<AgenticHandoff> PrepareAgenticHandoff(string targetStateName, string description, DefaultTransitionBuildAction? buildAction = null)
    //     => b =>
    //     {
    //         var stateMetadata = ((IParentMetadataBuilder)b).ParentMetadata;
    //         var transitionMetadata = ((IMetadataBuilder)b).Metadata;
    //         
    //         List<Dictionary<string, object>>? agenticTransitions;
    //         if (!stateMetadata.TryGetValue(AIAgentConstants.Transitions, out var agenticTransitionsObj))
    //         {
    //             agenticTransitions = [];
    //             stateMetadata[AIAgentConstants.Transitions] = agenticTransitions;
    //         }
    //         else
    //         {
    //             agenticTransitions = (List<Dictionary<string, object>>)agenticTransitionsObj;
    //         }
    //         
    //         agenticTransitions.Add(transitionMetadata);
    //         
    //         var marker = Guid.NewGuid().ToString();
    //         b
    //             .AddMetadata(AIAgentConstants.ExtensionMode, AIAgentConstants.AgenticTransition)
    //             .AddMetadata(AIAgentConstants.TransitionName, $"handoff_to_{targetStateName.Split('.').Last().ToSnakeCase().Replace('<', '_').Replace('>', '_')}_{Random.Shared.Next(1000, 9999)}")
    //             .AddMetadata(AIAgentConstants.TransitionDescription, description)
    //             .AddMetadata(AIAgentConstants.GuardValue, marker)
    //             .AddGuard(c => c.Event.HandoffMarker == marker);
    //         // .AddGuard(Guards.Global.Value(AIAgentConstants.GuardKey).IsEqualTo(marker));
    //
    //         buildAction?.Invoke(b as IDefaultTransitionBuilder);
    //     };

    /// <summary>Adds a transition that can be invoked as a tool by an agent exposing its group.</summary>
    /// <param name="stateBuilder">The source state builder.</param>
    /// <param name="targetStateName">The target state.</param>
    /// <param name="prompt">The description of the transition tool.</param>
    /// <param name="transitionBuildAction">Optional configuration for the generated default transition.</param>
    /// <returns>The source state builder for further configuration.</returns>
    public static TReturn AddAgenticTransition<TReturn>(this IStateTransitions<TReturn> stateBuilder, string targetStateName, string prompt, DefaultTransitionBuildAction? transitionBuildAction = null)
        => stateBuilder.AddTransition<AgenticTransition>(targetStateName, PrepareAgenticTransition(targetStateName, prompt, transitionBuildAction));
    
    /// <summary>Adds an agent-callable transition to a typed target state.</summary>
    /// <typeparam name="TTargetState">The target state vertex type.</typeparam>
    /// <param name="stateBuilder">The agentic state builder receiving the transition.</param>
    /// <param name="prompt">The prompt presented to the agent to evaluate this transition.</param>
    /// <param name="transitionBuildAction">Optional configuration for the generated default transition.</param>
    /// <returns>The agentic state builder for further configuration.</returns>
    public static IStateBuilder AddAgenticTransition<TTargetState>(this IStateBuilder stateBuilder, string prompt, DefaultTransitionBuildAction? transitionBuildAction = null)
        where TTargetState : class, IVertex
        => stateBuilder.AddAgenticTransition(State<TTargetState>.Name, prompt, transitionBuildAction);

    /// <summary>Assigns an agentic transition to a named exposure group.</summary>
    public static IDefaultTransitionBuilder SetAgenticTransitionGroup(this IDefaultTransitionBuilder builder, string groupName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupName);
        return builder.AddMetadata(AIAgentConstants.TransitionGroup, groupName);
    }
    
    // public static IAgenticStateBuilder AddAgenticHandoff<TTargetAgent>(this IAgenticStateBuilder stateBuilder, string prompt, DefaultTransitionBuildAction? transitionBuildAction = null)
    //     where TTargetAgent : class, IAIAgent
    //     => new AgenticStateBuilder(stateBuilder.AddTransition<AgenticHandoff, AgenticState<TTargetAgent>>(PrepareAgenticHandoff(State<AgenticState<TTargetAgent>>.Name, prompt, transitionBuildAction)));

    /// <summary>Adds an internal transition that sends a message generated from an event to the current agent behavior.</summary>
    /// <typeparam name="TEvent">The event type that triggers the internal transition.</typeparam>
    /// <param name="stateBuilder">The agentic state builder receiving the transition.</param>
    /// <param name="agenticMessageFactory">Creates the message sent to the agent from the transition event context.</param>
    /// <param name="transitionBuildAction">Optional configuration for the internal transition.</param>
    /// <returns>The agentic state builder for further configuration.</returns>
    public static IStateBuilder AddAgenticReaction<TEvent>(this IStateBuilder stateBuilder, Func<IEventContext<TEvent>, AgenticMessage> agenticMessageFactory, InternalTransitionBuildAction<TEvent>? transitionBuildAction = null)
        => stateBuilder.AddInternalTransition<TEvent>(b =>
        {
            b.AddEffect(c => c.Behavior.DispatchAsync(agenticMessageFactory(c)));
            
            transitionBuildAction?.Invoke(b);
        });
        
    // public static IAgenticStateBuilder AddAgentGuardedTransition<TEvent>(this IAgenticStateBuilder stateBuilder, string targetStateName, string prompt, DefaultTransitionBuildAction? transitionBuildAction = null)
    //     => new AgenticStateBuilder(stateBuilder.AddTransition<TEvent>(targetStateName, PrepareAgenticTransition(targetStateName, prompt, transitionBuildAction)));
    //
    // public static IAgenticStateBuilder AddAgentGuardedTransition<TEvent, TTargetState>(this IAgenticStateBuilder stateBuilder, string prompt, DefaultTransitionBuildAction? transitionBuildAction = null)
    //     where TTargetState : class
    // {
    //     if (!typeof(TTargetState).GetInterfaces().Any(i => i == typeof(IVertex) || i == typeof(IAIAgent)))
    //     {
    //         throw new StateflowsDefinitionException($"Type {typeof(TTargetState).FullName} must implement either {nameof(IVertex)} or {nameof(IAIAgent)} to be used as a target state in an agentic transition.");
    //     }
    //     
    //     var stateName = typeof(TTargetState).GetReadableName(TypedElements.StateMachineStates);
    //     return new AgenticStateBuilder(stateBuilder.AddTransition<TEvent>(stateName, PrepareAgenticTransition(stateName, prompt, transitionBuildAction)));
    // }
}