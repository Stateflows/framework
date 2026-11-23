using Stateflows.Actions;
using Stateflows.Common.Extensions;

namespace Stateflows.Extensions.MinimalAPIs;

internal class ActionConfigurationVisitor(MinimalAPIsBuilder minimalApisBuilder)
    : Actions.ActionVisitor
{
    private BehaviorClass? OwnerClass = null;
    private Type? currentConfiguration;
    private readonly Dictionary<(string Type, string Name), Type?> configurations = new();
    private string currentBehaviorType = BehaviorType.Action;

    public override Task ActionAddingAsync(string actionId, string actionName, int actionVersion, string? behaviorClassType = null,
        BehaviorClass? ownerClass = null, BehaviorClass? parentClass = null, bool hasDefaultInstance = false)
    {
        OwnerClass = ownerClass;
        currentConfiguration = null;
        currentBehaviorType = behaviorClassType ?? BehaviorType.Action;
        return Task.CompletedTask;
    }

    public override Task ActionTypeAddedAsync<TAction>(string actionId, string actionName, int actionVersion)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        var actionType = typeof(TAction);
        if (typeof(IActionEndpointsConfiguration).IsAssignableFrom(actionType))
        {
            currentConfiguration = actionType;
            if (!configurations.ContainsKey((currentBehaviorType, actionName)))
            {
                minimalApisBuilder.CurrentClass = new ActionClass(actionName);
                actionType.CallStaticMethod(nameof(IActionEndpointsConfiguration.ConfigureEndpoints), [typeof(IBehaviorClassEndpointsConfiguration)], [minimalApisBuilder]);
                minimalApisBuilder.CurrentClass = null;
            }
        }

        return Task.CompletedTask;
    }

    public override Task ActionAddedAsync(string actionId, string actionName, int actionVersion)
    {
        if (OwnerClass != null)
        {
            minimalApisBuilder.ConfigureActions(b =>
                b.ConfigureAction(
                    actionName,
                    b => b.Disable()
                )
            );
        }
        else
        {
            var key = (currentBehaviorType, actionName);
            if (configurations.TryGetValue(key, out var existing) && existing != currentConfiguration)
                throw new InvalidOperationException($"Stateflows Minimal APIs: action '{actionName}' has incompatible endpoint configurations across versions.");
            configurations[key] = currentConfiguration;
        }

        return base.ActionAddedAsync(actionId, actionName, actionVersion);
    }
}