using System;
using System.Threading.Tasks;
using System.Linq;
using System.Reflection;
using Stateflows.Common;
using Stateflows.Common.Engine;
using Stateflows.Activities.Context.Interfaces;

namespace Stateflows.Activities.Engine;

internal class Behaviors : ActivityPlugin
{
    public override async Task<EventStatus> ProcessEventAsync<TEvent>(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, Func<Task<EventStatus>> next)
    {
        var status = EventStatus.Failed;
        try
        {
            return status = await next();
        }
        finally
        {
            if (context.Behavior.IsEmbedded)
            {
                if (status == EventStatus.NotConsumed)
                {
                    var headers = context.Headers
                        .Where(p => p.Key != EventHeaderNames.BehaviorEmbedding)
                        .ToDictionary();

                    if (!EventHeaderValues.IsEnabled(headers, EventHeaderNames.NoBubbling))
                    {
                        headers[EventHeaderNames.NoForwarding] = true;
                        if (LegacyExecutionScope.Current != null)
                            headers[EventHeaderNames.EventId] = Guid.NewGuid();

                        if (context.TryGetParentBehaviorContext(out var parentBehaviorContext))
                        {
                            await parentBehaviorContext.DispatchAsync(context.Event, headers);
                        }
                    }
                }
            }
        }

    }
}