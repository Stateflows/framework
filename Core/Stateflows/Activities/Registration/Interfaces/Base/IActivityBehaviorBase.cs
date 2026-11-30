using System;
using System.Threading.Tasks;
using Stateflows.Actions;
using Stateflows.Activities.Models;
using Stateflows.Activities.Context.Classes;
using IActionContext = Stateflows.Activities.Context.Interfaces.IActionContext;
using Stateflows.Activities.Registration.Interfaces.Internal;
using Stateflows.Common;

namespace Stateflows.Activities.Registration.Interfaces.Base;

/// <summary>Adds caller nodes for behaviors defined within an activity.</summary>
public interface IActivityBehaviorBase<out TReturn> : IActivityActionBase<TReturn>
{
    /// <summary>Defines an action behavior for this node and invokes it with the node's input tokens.</summary>
    TReturn AddActionBehavior(string nodeName, global::Stateflows.Actions.Registration.ActionDelegateAsync action,
        ActionBuildAction buildAction = null, global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction behaviorBuildAction = null)
        => AddActionBehavior(nodeName, action, buildAction, behaviorBuildAction, null);

    /// <summary>Defines an action behavior and selects the variable part of each invoked instance ID.</summary>
    TReturn AddActionBehavior(string nodeName, global::Stateflows.Actions.Registration.ActionDelegateAsync action,
        ActionBuildAction buildAction, global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction behaviorBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
    {
        ArgumentNullException.ThrowIfNull(action);
        return AddEmbeddedBehavior(nodeName, BehaviorType.Action,
            (graph, name) => graph.StateflowsBuilder.AddActions(
                actions => actions.AddAction(name, action, behaviorBuildAction),
                graph.OwnerClass ?? graph.Class, graph.Class),
            buildAction, instanceIdSelector: instanceIdSelector);
    }

    /// <summary>Defines a typed action behavior for this node.</summary>
    TReturn AddActionBehavior<TAction>(string nodeName, ActionBuildAction buildAction = null,
        global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction<TAction> behaviorBuildAction = null)
        where TAction : class, IAction
        => AddActionBehavior<TAction>(nodeName, buildAction, behaviorBuildAction, null);

    /// <summary>Defines a typed action behavior and selects the variable part of each invoked instance ID.</summary>
    TReturn AddActionBehavior<TAction>(string nodeName, ActionBuildAction buildAction,
        global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction<TAction> behaviorBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
        where TAction : class, IAction
        => AddEmbeddedBehavior(nodeName, BehaviorType.Action,
            (graph, name) => graph.StateflowsBuilder.AddActions(
                actions => actions.AddAction<TAction>(name, buildAction: behaviorBuildAction),
                graph.OwnerClass ?? graph.Class, graph.Class),
            buildAction, typeof(TAction), instanceIdSelector);

    /// <summary>Defines an activity behavior for this node and routes its output tokens.</summary>
    TReturn AddActivityBehavior(string nodeName, ReactiveActivityBuildAction activityBuildAction,
        ActionBuildAction buildAction = null)
        => AddActivityBehavior(nodeName, activityBuildAction, buildAction, null);

    /// <summary>Defines an activity behavior and selects the variable part of each invoked instance ID.</summary>
    TReturn AddActivityBehavior(string nodeName, ReactiveActivityBuildAction activityBuildAction,
        ActionBuildAction buildAction, BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
    {
        ArgumentNullException.ThrowIfNull(activityBuildAction);
        return AddEmbeddedBehavior(nodeName, BehaviorType.Activity,
            (graph, name) => graph.StateflowsBuilder.AddActivities(
                activities => activities.AddActivity(name, activityBuildAction),
                graph.OwnerClass ?? graph.Class, graph.Class),
            buildAction, instanceIdSelector: instanceIdSelector);
    }

    /// <summary>Defines a typed activity behavior for this node.</summary>
    TReturn AddActivityBehavior<TActivity>(string nodeName, ActionBuildAction buildAction = null,
        ActivityUtilsBuildAction behaviorBuildAction = null)
        where TActivity : class, IActivity
        => AddActivityBehavior<TActivity>(nodeName, buildAction, behaviorBuildAction, null);

    /// <summary>Defines a typed activity behavior and selects the variable part of each invoked instance ID.</summary>
    TReturn AddActivityBehavior<TActivity>(string nodeName, ActionBuildAction buildAction,
        ActivityUtilsBuildAction behaviorBuildAction, BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
        where TActivity : class, IActivity
        => AddEmbeddedBehavior(nodeName, BehaviorType.Activity,
            (graph, name) => graph.StateflowsBuilder.AddActivities(
                activities => activities.AddActivity<TActivity>(name, buildAction: behaviorBuildAction),
                graph.OwnerClass ?? graph.Class, graph.Class),
            buildAction, typeof(TActivity), instanceIdSelector);

    internal TReturn AddEmbeddedBehavior(string nodeName, string behaviorType,
        Action<Graph, string> register, ActionBuildAction buildAction, Type implementationType = null,
        BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(nodeName);
        var graph = ((IGraphBuilder)this).Graph;
        var name = $"embedded.{Node.EncodeDefinitionComponent(graph.Name)}.{graph.Version}.{Node.EncodeDefinitionComponent(nodeName)}";
        return AddBehavior(nodeName, behaviorType, name, instanceIdSelector, builder =>
        {
            register(graph, name);
            var node = ((NodeBuilder)builder).Node;
            if (behaviorType == BehaviorType.Action)
                node.EmbeddedBehaviorClass = new BehaviorClass(
                    graph.StateflowsBuilder.EnsureActionsServices().Actions[$"{name}.current"].BehaviorClassType, name);
            node.RegisteredForEmbedding = true;
            node.EmbeddedBehaviorImplementationType = implementationType;
            buildAction?.Invoke(builder);
        });
    }

    private TReturn AddBehavior(string nodeName, string behaviorType, string behaviorName,
        BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector, ActionBuildAction buildAction)
    {
        ArgumentException.ThrowIfNullOrEmpty(behaviorName);
        return AddCallBehavior(nodeName, context =>
        {
            var actionContext = (ActionContext)context;
            var target = actionContext.NodeScope.Node.EmbeddedBehaviorClass.Value;
            return actionContext.Context.Executor.InvokeBehaviorAsync(actionContext, target.Type, target.Name, instanceIdSelector);
        }, builder =>
        {
            var node = ((NodeBuilder)builder).Node;
            node.EmbeddedBehaviorClass = new BehaviorClass(behaviorType, behaviorName);
            node.ActualEventTypes = [];
            buildAction?.Invoke(builder);
        });
    }

    internal TReturn AddCallBehavior(string nodeName, Func<IActionContext, Task> action, ActionBuildAction buildAction);
}
