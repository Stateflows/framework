using Stateflows.Activities;
using Stateflows.Activities.Registration.Interfaces;
using Stateflows.Activities.Registration.Interfaces.Base;
using Stateflows.Actions;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Extensions.MicrosoftAgentFramework;
using Stateflows.MAF.AIAgents.Classes;
using Stateflows.MAF.AIAgents.Registration;
using IActionContext = Stateflows.Activities.Context.Interfaces.IActionContext;

namespace Stateflows.MAF.AIAgents.Extensions;

/// <summary>Registers activity nodes that invoke agent behaviors.</summary>
public static class ActivityBuilderAIAgentBehaviorExtensions
{
    /// <summary>Defines an agent behavior for this node using an asynchronous factory.</summary>
    public static TReturn AddAIAgentBehavior<TReturn>(this IActivityBehaviorBase<TReturn> builder,
        string nodeName, AIAgentFactoryAsync factory, ActionBuildAction? buildAction = null,
        AIAgentBuildAction? agentBuildAction = null)
        => builder.AddAIAgentBehavior(nodeName, factory, buildAction, agentBuildAction, null);

    /// <summary>Defines an agent and selects the variable part of each invoked instance ID.</summary>
    public static TReturn AddAIAgentBehavior<TReturn>(this IActivityBehaviorBase<TReturn> builder,
        string nodeName, AIAgentFactoryAsync factory, ActionBuildAction? buildAction,
        AIAgentBuildAction? agentBuildAction, BehaviorInstanceIdSelectorAsync<IActionContext>? instanceIdSelector)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return builder.AddEmbeddedBehavior(nodeName, MAFBehaviorType.AIAgent, (graph, name) =>
        {
            graph.StateflowsBuilder.AddAIAgents();
            graph.StateflowsBuilder.AddActions(actions => actions.AddAction<AIAgentAction>(name, buildAction: action =>
            {
                action.AddConfiguration(factory);
                agentBuildAction?.Invoke(new AIAgentBuilder(action));
                action.SetCustomBehaviorClassType(MAFBehaviorType.AIAgent);
            }), graph.OwnerClass ?? graph.Class, graph.Class);
        }, buildAction, instanceIdSelector: instanceIdSelector);
    }

    /// <summary>Defines an agent behavior for this node using a synchronous factory.</summary>
    public static TReturn AddAIAgentBehavior<TReturn>(this IActivityBehaviorBase<TReturn> builder,
        string nodeName, AIAgentFactory factory, ActionBuildAction? buildAction = null,
        AIAgentBuildAction? agentBuildAction = null)
        => builder.AddAIAgentBehavior(nodeName, factory, buildAction, agentBuildAction, null);

    /// <summary>Defines an agent using a synchronous factory and selects its instance ID suffix.</summary>
    public static TReturn AddAIAgentBehavior<TReturn>(this IActivityBehaviorBase<TReturn> builder,
        string nodeName, AIAgentFactory factory, ActionBuildAction? buildAction,
        AIAgentBuildAction? agentBuildAction, BehaviorInstanceIdSelectorAsync<IActionContext>? instanceIdSelector)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return builder.AddAIAgentBehavior(nodeName, (services, tools) => Task.FromResult(factory(services, tools)),
            buildAction, agentBuildAction, instanceIdSelector);
    }

    /// <summary>Defines an agent behavior for this node using its implementation type.</summary>
    public static IActivityBuilder AddAIAgentBehavior<TAIAgent>(this IActivityBuilder builder,
        string nodeName, ActionBuildAction? buildAction = null, AIAgentBuildAction? agentBuildAction = null)
        where TAIAgent : class, IAIAgent
        => AddTypedAIAgentBehavior<TAIAgent, IActivityBuilder>(builder, nodeName, buildAction, agentBuildAction, null);

    public static IActivityBuilder AddAIAgentBehavior<TAIAgent>(this IActivityBuilder builder,
        ActionBuildAction? buildAction = null, AIAgentBuildAction? agentBuildAction = null)
        where TAIAgent : class, IAIAgent
        => AddTypedAIAgentBehavior<TAIAgent, IActivityBuilder>(builder, AIAgentBehaviorNode<TAIAgent>.Name, buildAction, agentBuildAction, null);

    /// <summary>Defines a typed agent and selects its instance ID suffix.</summary>
    public static IActivityBuilder AddAIAgentBehavior<TAIAgent>(this IActivityBuilder builder,
        string nodeName, ActionBuildAction? buildAction, AIAgentBuildAction? agentBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext>? instanceIdSelector)
        where TAIAgent : class, IAIAgent
        => AddTypedAIAgentBehavior<TAIAgent, IActivityBuilder>(builder, nodeName, buildAction, agentBuildAction, instanceIdSelector);

    public static IActivityBuilder AddAIAgentBehavior<TAIAgent>(this IActivityBuilder builder,
        ActionBuildAction? buildAction, AIAgentBuildAction? agentBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext>? instanceIdSelector)
        where TAIAgent : class, IAIAgent
        => AddAIAgentBehavior<TAIAgent>(builder, AIAgentBehaviorNode<TAIAgent>.Name, buildAction, agentBuildAction, instanceIdSelector);

    /// <summary>Defines a typed agent behavior for this node in an activity override.</summary>
    public static IOverridenActivityBuilder AddAIAgentBehavior<TAIAgent>(this IOverridenActivityBuilder builder,
        string nodeName, ActionBuildAction? buildAction = null, AIAgentBuildAction? agentBuildAction = null)
        where TAIAgent : class, IAIAgent
        => AddTypedAIAgentBehavior<TAIAgent, IOverridenActivityBuilder>(builder, nodeName, buildAction, agentBuildAction, null);

    public static IOverridenActivityBuilder AddAIAgentBehavior<TAIAgent>(this IOverridenActivityBuilder builder,
        ActionBuildAction? buildAction = null, AIAgentBuildAction? agentBuildAction = null)
        where TAIAgent : class, IAIAgent
        => AddAIAgentBehavior<TAIAgent>(builder, AIAgentBehaviorNode<TAIAgent>.Name, buildAction, agentBuildAction);

    /// <summary>Defines a typed agent in an activity override and selects its instance ID suffix.</summary>
    public static IOverridenActivityBuilder AddAIAgentBehavior<TAIAgent>(this IOverridenActivityBuilder builder,
        string nodeName, ActionBuildAction? buildAction, AIAgentBuildAction? agentBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext>? instanceIdSelector)
        where TAIAgent : class, IAIAgent
        => AddTypedAIAgentBehavior<TAIAgent, IOverridenActivityBuilder>(builder, nodeName, buildAction, agentBuildAction, instanceIdSelector);

    public static IOverridenActivityBuilder AddAIAgentBehavior<TAIAgent>(this IOverridenActivityBuilder builder,
        ActionBuildAction? buildAction, AIAgentBuildAction? agentBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext>? instanceIdSelector)
        where TAIAgent : class, IAIAgent
        => AddAIAgentBehavior<TAIAgent>(builder, AIAgentBehaviorNode<TAIAgent>.Name, buildAction, agentBuildAction, instanceIdSelector);

    private static TReturn AddTypedAIAgentBehavior<TAIAgent, TReturn>(IActivityBehaviorBase<TReturn> builder,
        string nodeName, ActionBuildAction? buildAction, AIAgentBuildAction? agentBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext>? instanceIdSelector)
        where TAIAgent : class, IAIAgent
        => builder.AddEmbeddedBehavior(nodeName, MAFBehaviorType.AIAgent, (graph, name) =>
        {
            graph.StateflowsBuilder.AddAIAgents();
            graph.StateflowsBuilder.AddActions(actions => actions.AddAction<AIAgentAction<TAIAgent>>(name, buildAction: action =>
            {
                var agentBuilder = new AIAgentBuilder(action);
                agentBuildAction?.Invoke(agentBuilder);
                StateBuilderExtensions.ConfigureTypedAgent<TAIAgent>(agentBuilder);
                action.SetCustomBehaviorClassType(MAFBehaviorType.AIAgent);
            }), graph.OwnerClass ?? graph.Class, graph.Class);
        }, buildAction, typeof(TAIAgent), instanceIdSelector);
}
