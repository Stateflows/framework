using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common.Context;
using Stateflows.Entities.Registration;

namespace Stateflows.Common.Engine;

internal static class OwnedBehaviorReset
{
    internal static async Task ResetAsync(StateflowsContext context, IServiceProvider services, ResetMode mode,
        IEnumerable<BehaviorId>? knownChildren = null)
    {
        BehaviorId[] children;
        lock (context.OwnedBehaviors)
            children = context.OwnedBehaviors.ToArray();

        if (knownChildren != null)
            children = children.Concat(knownChildren).Distinct().ToArray();

        var entities = services.GetService<EntitiesRegister>();
        if (entities != null)
            children = children.Concat(entities.Entities.Values
                .Where(registration => registration.ParentClass == context.Id.BehaviorClass)
                .Select(registration => (BehaviorId)new EntityId(registration.Name, context.Id.Instance)))
                .Distinct().ToArray();

        var locator = services.GetRequiredService<IBehaviorLocator>();
        foreach (var child in children)
        {
            if (!locator.TryLocateBehavior(child, out var behavior))
                throw new InvalidOperationException($"Cannot locate embedded behavior '{child}' for reset.");
            using (behavior)
            {
                var result = await behavior.ResetAsync(mode, new Dictionary<string, object>
                {
                    [EventHeaderNames.NoImplicitInitialization] = true
                });
                if (result.Status == EventStatus.Rejected || result.Status == EventStatus.NotInitialized)
                {
                    var status = await behavior.GetStatusAsync(new Dictionary<string, object>
                    {
                        [EventHeaderNames.NoImplicitInitialization] = true
                    });
                    if (status.Status == EventStatus.Consumed &&
                        status.Response?.BehaviorStatus == BehaviorStatus.NotInitialized)
                        continue;
                }
                if (result.Status != EventStatus.Consumed)
                    throw new InvalidOperationException($"Reset of embedded behavior '{child}' returned {result.Status}.");
            }
        }

        lock (context.OwnedBehaviors)
            context.OwnedBehaviors.Clear();
    }
}
