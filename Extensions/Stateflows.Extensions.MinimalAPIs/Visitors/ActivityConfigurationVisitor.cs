using Stateflows.Activities;
using Stateflows.Common.Extensions;

namespace Stateflows.Extensions.MinimalAPIs;

internal class ActivityConfigurationVisitor(MinimalAPIsBuilder minimalApisBuilder) : Activities.ActivityVisitor
{
    private BehaviorClass? OwnerClass = null;
    private Type? currentConfiguration;
    private readonly Dictionary<string, Type?> configurations = new();
    
    public override Task ActivityAddingAsync(string activityId, string activityName, int activityVersion,
        BehaviorClass? ownerClass = null, BehaviorClass? parentClass = null, bool hasDefaultInstance = false)
    {
        OwnerClass = ownerClass;
        currentConfiguration = null;
        return Task.CompletedTask;
    }

    public override Task ActivityTypeAddedAsync<TActivity>(string activityId, string activityName, int activityVersion)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        var activityType = typeof(TActivity);
        if (typeof(IActivityEndpointsConfiguration).IsAssignableFrom(activityType))
        {
            currentConfiguration = activityType;
            if (!configurations.ContainsKey(activityName))
            {
                minimalApisBuilder.CurrentClass = new ActivityClass(activityName);
                activityType.CallStaticMethod(nameof(IActivityEndpointsConfiguration.ConfigureEndpoints), [typeof(IBehaviorClassEndpointsConfiguration)], [minimalApisBuilder]);
                minimalApisBuilder.CurrentClass = null;
            }
        }

        return Task.CompletedTask;
    }

    public override Task ActivityAddedAsync(string activityId, string activityName, int activityVersion)
    {
        if (OwnerClass != null)
        {
            minimalApisBuilder.ConfigureActivities(b =>
                b.ConfigureActivity(
                    activityName,
                    b => b.Disable()
                )
            );
        }
        else
        {
            if (configurations.TryGetValue(activityName, out var existing) && existing != currentConfiguration)
                throw new InvalidOperationException($"Stateflows Minimal APIs: activity '{activityName}' has incompatible endpoint configurations across versions.");
            configurations[activityName] = currentConfiguration;
        }

        return base.ActivityAddedAsync(activityId, activityName, activityVersion);
    }
}