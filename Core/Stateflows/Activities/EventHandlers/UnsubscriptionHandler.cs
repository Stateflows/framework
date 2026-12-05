using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Subscription;
using Stateflows.Activities.Extensions;
using Stateflows.Activities.Context.Interfaces;

namespace Stateflows.Activities.EventHandlers
{
    internal class UnsubscriptionHandler : IActivityEventHandler
    {
        public Type EventType => typeof(Unsubscribe);

        public async Task<EventStatus> TryHandleEventAsync<TEvent>(IEventContext<TEvent> context)

        {
            if (context.Event is Unsubscribe request)
            {
                var executor = context.Behavior.GetExecutor();
                await StateflowsSubscriber.HandleUnsubscriptionAsync(executor.Context.Context, request, executor.NodeScope.ServiceProvider);
                return EventStatus.Consumed;
            }

            return EventStatus.NotConsumed;
        }
    }
}
