using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Engine;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Context.Classes;

namespace Stateflows.StateMachines;

internal class ResetObserver : StateMachineObserver
{
    private readonly ResetMode resetMode;

    public ResetObserver(ResetMode resetMode)
    {
        this.resetMode = resetMode;
    }

    public override async Task OnStateMachineFinalizeAsync(IStateMachineActionContext context, Func<Task> next)
    {
        await next();
        var executor = ((IRootContext)context).Context.Executor;
        var stateflowsContext = executor.Context.Context;
        if (stateflowsContext.Stored)
        {
            await context.Behavior.DispatchAsync(new Reset() { Mode = resetMode });
        }
        else
        {
            await OwnedBehaviorReset.ResetAsync(stateflowsContext, executor.ServiceProvider, resetMode,
                RootContext.GetHostedBehaviorIds(stateflowsContext));
            stateflowsContext.Deleted = true;
        }
    }
}

/// <summary>Resets a machine after successful finalization so its instance can be initialized again.</summary>
/// <remarks>Persisted instances receive a reset event; an instance not yet stored is marked for deletion.
/// Reset waits for known embedded behaviors and entities to reset recursively. Previously created
/// children cannot be recovered if their identities were never recorded or have already been cleared.
/// Child work must have completed before reset; in-flight deliveries are not coordinated. Reset can
/// block if a child waits for its parent or if shared execution resources are exhausted. A child
/// reset failure fails the parent reset; children already reset are not rolled back.</remarks>
public static class FinalizationResetPolicy
{
    /// <summary>Registers the post-finalization reset observer on a fluent definition.</summary>
    /// <param name="builder">The machine builder receiving the observer.</param>
    /// <param name="resetMode">The reset mode sent to a stored instance; defaults to a full reset.</param>
    /// <returns>The original machine builder.</returns>
    public static IStateMachineBuilder AddFinalizationResetPolicy(this IStateMachineBuilder builder, ResetMode resetMode = ResetMode.Full)
        => builder.AddObserver((_, _) => new ResetObserver(resetMode));
    
    /// <summary>Registers the post-finalization reset observer on an already defined machine.</summary>
    /// <param name="builder">The utilities builder receiving the observer.</param>
    /// <param name="resetMode">The reset mode sent to a stored instance; defaults to a full reset.</param>
    /// <returns>The original utilities builder.</returns>
    public static IStateMachineUtilsBuilder AddFinalizationResetPolicy(this IStateMachineUtilsBuilder builder, ResetMode resetMode = ResetMode.Full)
        => builder.AddObserver((_, _) => new ResetObserver(resetMode));
}