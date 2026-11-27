using System;
using Stateflows.Activities.Context.Classes;
using Stateflows.Common;

namespace Stateflows.Activities.Registration.Interfaces.Base;

/// <summary>Adds caller nodes for registered behaviors to an activity.</summary>
public interface IActivityBehaviorBase<out TReturn> : IActivityActionBase<TReturn>
{
    /// <summary>Invokes an action with this node's input tokens and routes its returned tokens.</summary>
    /// <remarks>Waiting for output permits the calling activity to become idle.</remarks>
    TReturn AddActionBehavior(string nodeName, string actionName, ActionBuildAction buildAction = null)
        => AddBehavior(nodeName, BehaviorType.Action, actionName, buildAction);

    /// <summary>Invokes an activity, receiving its output tokens and completing at its first quiescence.</summary>
    /// <remarks>Waiting for output permits the calling activity to become idle.</remarks>
    TReturn AddActivityBehavior(string nodeName, string activityName, ActionBuildAction buildAction = null)
        => AddBehavior(nodeName, BehaviorType.Activity, activityName, buildAction);

    private TReturn AddBehavior(string nodeName, string behaviorType, string behaviorName, ActionBuildAction buildAction)
    {
        ArgumentException.ThrowIfNullOrEmpty(behaviorName);
        return AddAction(nodeName, context =>
        {
            var actionContext = (ActionContext)context;
            return actionContext.Context.Executor.InvokeBehaviorAsync(actionContext, behaviorType, behaviorName);
        }, builder =>
        {
            var node = ((NodeBuilder)builder).Node;
            node.CallsBehavior = true;
            node.ActualEventTypes = [];
            buildAction?.Invoke(builder);
        });
    }
}
