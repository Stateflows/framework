using Stateflows.Common.Extensions;
using Stateflows.StateMachines;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal class StateMachineConfigurationVisitor(MinimalAPIsBuilder minimalApisBuilder) : StateMachines.StateMachineVisitor
{
    // private BehaviorClass? OwnerClass = null;
    private bool HasDefaultInstance = false;
    private Type? currentConfiguration;
    private readonly Dictionary<string, Type?> configurations = new();
    
    public override Task StateMachineTypeAddedAsync<TStateMachine>(string id, string stateMachineName, int stateMachineVersion)
    {
        // if (OwnerClass != null)
        // {
        //     return Task.CompletedTask;
        // }
        
        var stateMachineType = typeof(TStateMachine);
        if (typeof(IStateMachineEndpointsConfiguration).IsAssignableFrom(stateMachineType))
        {
            currentConfiguration = stateMachineType;
            if (!configurations.ContainsKey(stateMachineName))
            {
                minimalApisBuilder.CurrentClass = new StateMachineClass(stateMachineName);
                stateMachineType.CallStaticMethod(nameof(IStateMachineEndpointsConfiguration.ConfigureEndpoints), [typeof(IBehaviorClassEndpointsConfiguration)], [minimalApisBuilder]);
                minimalApisBuilder.CurrentClass = null;
            }
        }

        return Task.CompletedTask;
    }

    public override Task StateMachineAddingAsync(string id, string stateMachineName, int stateMachineVersion,
        BehaviorClass? owner, BehaviorClass? parent, bool hasDefaultInstance)
    {
        // OwnerClass = ownerClass;
        HasDefaultInstance = hasDefaultInstance;
        currentConfiguration = null;
        return Task.CompletedTask;
    }

    public override Task StateMachineAddedAsync(string id, string name, int version)
    {
        if (configurations.TryGetValue(name, out var existing) && existing != currentConfiguration)
            throw new InvalidOperationException($"Stateflows Minimal APIs: state machine '{name}' has incompatible endpoint configurations across versions.");
        configurations[name] = currentConfiguration;
        return Task.CompletedTask;
    }

    // public override Task StateMachineAddedAsync(string stateMachineName, int stateMachineVersion)
    // {
    //     // if (OwnerClass != null)
    //     // {
    //     //     minimalApisBuilder.ConfigureStateMachines(b =>
    //     //         b.ConfigureStateMachine(
    //     //             stateMachineName,
    //     //             b => b.Disable()
    //     //         )
    //     //     );
    //     // }
    //     
    //     return base.StateMachineAddedAsync(stateMachineName, stateMachineVersion);
    // }
}