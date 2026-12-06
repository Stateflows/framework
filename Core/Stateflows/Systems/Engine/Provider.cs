using System.Collections.Generic;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Subscription;
using Stateflows.Common.Utilities;

namespace Stateflows.Systems.Engine;

internal sealed class Provider(IBehaviorFactory factory) : IBehaviorProvider
{
    internal const string ResourceName = "$stateflows.system";
    internal static readonly BehaviorClass[] Classes =
    [
        new(BehaviorType.System, OpenNotificationRelay.DefinitionName),
        new(BehaviorType.System, PublisherNotificationState.DefinitionName)
    ];

    public bool IsLocal => true;
    public IEnumerable<BehaviorClass> BehaviorClasses => Classes;
    public event ActionAsync<IBehaviorProvider>? BehaviorClassesChanged { add { } remove { } }

    public bool TryProvideBehavior(BehaviorId id, out IBehavior behavior)
    {
        foreach (var definition in Classes)
        {
            if (id.BehaviorClass == definition)
            {
                behavior = factory.CreateBehavior(id);
                return true;
            }
        }
        behavior = null!;
        return false;
    }
}
