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
/// <typeparam name="TReturn">The enclosing activity builder returned after configuring the caller node.</typeparam>
/// <remarks> Each caller node registers its own embedded behavior definition. Node callbacks configure the caller's
/// flows and options; behavior callbacks configure the embedded definition. The caller forwards its input tokens to
/// that behavior and routes returned output through its outgoing flows. Instance-ID selectors choose only the variable
/// suffix; the framework retains the embedding prefix.</remarks>
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
public interface IActivityBehaviorBase<out TReturn> : IActivityActionBase<TReturn>
{
    /// <summary>Defines an action behavior for this node and invokes it with the node's input tokens.</summary>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="action">Asynchronous implementation of the embedded action behavior.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the embedded action's execution and
    /// middleware.</param>
    /// <returns>The enclosing activity builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="action" /> is null.</exception>
    TReturn AddActionBehavior(string nodeName, global::Stateflows.Actions.Registration.ActionDelegateAsync action,
        ActionBuildAction buildAction = null, global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction behaviorBuildAction = null)
        => AddActionBehavior(nodeName, action, buildAction, behaviorBuildAction, null);

    /// <summary>Defines an action behavior and selects the variable part of each invoked instance ID.</summary>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="action">Asynchronous implementation of the embedded action behavior.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the embedded action's execution and
    /// middleware.</param>
    /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
    /// selector uses the framework's default suffix; the embedding prefix is preserved.</param>
    /// <returns>The enclosing activity builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="action" /> is null.</exception>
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
    /// <typeparam name="TAction">Implementation of the embedded action behavior.</typeparam>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed embedded action's execution and
    /// middleware.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActionBehavior<TAction>(string nodeName, ActionBuildAction buildAction = null,
        global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction<TAction> behaviorBuildAction = null)
        where TAction : class, IAction
        => AddActionBehavior<TAction>(nodeName, buildAction, behaviorBuildAction, null);

    /// <summary>Defines a typed action behavior using its default caller-node name.</summary>
    /// <typeparam name="TAction">Implementation of the embedded action behavior, also used to derive the node
    /// name.</typeparam>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed embedded action's execution and
    /// middleware.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActionBehavior<TAction>(ActionBuildAction buildAction = null,
        global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction<TAction> behaviorBuildAction = null)
        where TAction : class, IAction
        => AddActionBehavior(ActionBehaviorNode<TAction>.Name, buildAction, behaviorBuildAction, null);

    /// <summary>Defines a typed action behavior and selects the variable part of each invoked instance ID.</summary>
    /// <typeparam name="TAction">Implementation of the embedded action behavior.</typeparam>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed embedded action's execution and
    /// middleware.</param>
    /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
    /// selector uses the framework's default suffix; the embedding prefix is preserved.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActionBehavior<TAction>(string nodeName, ActionBuildAction buildAction,
        global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction<TAction> behaviorBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
        where TAction : class, IAction
        => AddEmbeddedBehavior(nodeName, BehaviorType.Action,
            (graph, name) => graph.StateflowsBuilder.AddActions(
                actions => actions.AddAction<TAction>(name, buildAction: behaviorBuildAction),
                graph.OwnerClass ?? graph.Class, graph.Class),
            buildAction, typeof(TAction), instanceIdSelector);

    /// <summary>Defines a typed action behavior with its default node name and an instance-ID suffix
    /// selector.</summary>
    /// <typeparam name="TAction">Implementation of the embedded action behavior, also used to derive the node
    /// name.</typeparam>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed embedded action's execution and
    /// middleware.</param>
    /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
    /// selector uses the framework's default suffix; the embedding prefix is preserved.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActionBehavior<TAction>(ActionBuildAction buildAction,
        global::Stateflows.Actions.Registration.Interfaces.ActionBuildAction<TAction> behaviorBuildAction,
        BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
        where TAction : class, IAction
        => AddActionBehavior(ActionBehaviorNode<TAction>.Name, buildAction, behaviorBuildAction, instanceIdSelector);

    /// <summary>Defines an activity behavior for this node and routes its output tokens.</summary>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="activityBuildAction">Callback defining the embedded activity's nodes, flows, and lifecycle.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <returns>The enclosing activity builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="activityBuildAction" /> is null.</exception>
    TReturn AddActivityBehavior(string nodeName, ReactiveActivityBuildAction activityBuildAction,
        ActionBuildAction buildAction = null)
        => AddActivityBehavior(nodeName, activityBuildAction, buildAction, null);

    /// <summary>Defines an activity behavior and selects the variable part of each invoked instance ID.</summary>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="activityBuildAction">Callback defining the embedded activity's nodes, flows, and lifecycle.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
    /// selector uses the framework's default suffix; the embedding prefix is preserved.</param>
    /// <returns>The enclosing activity builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="activityBuildAction" /> is null.</exception>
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
    /// <typeparam name="TActivity">Implementation of the embedded activity behavior.</typeparam>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed activity's utilities and middleware,
    /// without redefining its graph.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActivityBehavior<TActivity>(string nodeName, ActionBuildAction buildAction = null,
        ActivityUtilsBuildAction behaviorBuildAction = null)
        where TActivity : class, IActivity
        => AddActivityBehavior<TActivity>(nodeName, buildAction, behaviorBuildAction, null);

    /// <summary>Defines a typed activity behavior using its default caller-node name.</summary>
    /// <typeparam name="TActivity">Implementation of the embedded activity, also used to derive the node
    /// name.</typeparam>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed activity's utilities and middleware,
    /// without redefining its graph.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActivityBehavior<TActivity>(ActionBuildAction buildAction = null,
        ActivityUtilsBuildAction behaviorBuildAction = null)
        where TActivity : class, IActivity
        => AddActivityBehavior<TActivity>(ActivityBehaviorNode<TActivity>.Name, buildAction, behaviorBuildAction, null);

    /// <summary>Defines a typed activity behavior and selects the variable part of each invoked instance ID.</summary>
    /// <typeparam name="TActivity">Implementation of the embedded activity behavior.</typeparam>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed activity's utilities and middleware,
    /// without redefining its graph.</param>
    /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
    /// selector uses the framework's default suffix; the embedding prefix is preserved.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActivityBehavior<TActivity>(string nodeName, ActionBuildAction buildAction,
        ActivityUtilsBuildAction behaviorBuildAction, BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
        where TActivity : class, IActivity
        => AddEmbeddedBehavior(nodeName, BehaviorType.Activity,
            (graph, name) => graph.StateflowsBuilder.AddActivities(
                activities => activities.AddActivity<TActivity>(name, buildAction: behaviorBuildAction),
                graph.OwnerClass ?? graph.Class, graph.Class),
            buildAction, typeof(TActivity), instanceIdSelector);

    /// <summary>Defines a typed activity behavior with its default node name and an instance-ID suffix
    /// selector.</summary>
    /// <typeparam name="TActivity">Implementation of the embedded activity, also used to derive the node
    /// name.</typeparam>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="behaviorBuildAction">Optional callback configuring the typed activity's utilities and middleware,
    /// without redefining its graph.</param>
    /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
    /// selector uses the framework's default suffix; the embedding prefix is preserved.</param>
    /// <returns>The enclosing activity builder.</returns>
    TReturn AddActivityBehavior<TActivity>(ActionBuildAction buildAction,
        ActivityUtilsBuildAction behaviorBuildAction, BehaviorInstanceIdSelectorAsync<IActionContext> instanceIdSelector)
        where TActivity : class, IActivity
        => AddActivityBehavior<TActivity>(ActivityBehaviorNode<TActivity>.Name, buildAction, behaviorBuildAction, instanceIdSelector);

    /// <summary>Registers an embedded definition and adds its caller node to the current graph.</summary>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="behaviorType">Behavior type used to locate the registered definition.</param>
    /// <param name="register">Callback registering the definition under the supplied framework-generated name.</param>
    /// <param name="buildAction">Optional callback configuring the caller node's flows and options.</param>
    /// <param name="implementationType">Optional CLR implementation recorded in the caller node's metadata.</param>
    /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix.</param>
    /// <returns>The enclosing activity builder.</returns>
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

    /// <summary>Adds the caller node that invokes a behavior and routes its output tokens.</summary>
    /// <param name="nodeName">Name of the caller node in the containing activity.</param>
    /// <param name="action">Asynchronous operation invoking the selected behavior for this node.</param>
    /// <param name="buildAction">Callback configuring the caller node's flows and options.</param>
    /// <returns>The enclosing activity builder.</returns>
    internal TReturn AddCallBehavior(string nodeName, Func<IActionContext, Task> action, ActionBuildAction buildAction);
}
