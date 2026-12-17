using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Subscription;
using Stateflows.Common.Engine;
using Stateflows.Activities.Extensions;
using Stateflows.Activities.Context.Interfaces;

namespace Stateflows.Activities.EventHandlers
{
    internal class ResetHandler : IActivityEventHandler
    {
        public Type EventType => typeof(Reset);

        public async Task<EventStatus> TryHandleEventAsync<TEvent>(IEventContext<TEvent> context)
        {
            if (context.Event is Reset request)
            {
                var executor = context.Behavior.GetExecutor();
                var initialized = executor.Initialized;
                await OwnedBehaviorReset.ResetAsync(executor.Context.Context, executor.NodeScope.ServiceProvider, request.Mode);
                executor.Reset(request.Mode);
                if (initialized && request.Mode != ResetMode.KeepVersionAndSubscriptions)
                    await StateflowsSubscriber.ResetPublisherStateAfterCommitAsync(executor.Context.Context, executor.NodeScope.ServiceProvider);

                return EventStatus.Consumed;
            }

            return EventStatus.NotConsumed;
        }
    }
}
