using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Subscription;
using Stateflows.StateMachines.Extensions;
using Stateflows.StateMachines.Context.Interfaces;

namespace Stateflows.StateMachines.EventHandlers
{
    internal class UnsubscriptionHandler : IStateMachineEventHandler
    {
        public Type EventType => typeof(Unsubscribe);

        public async Task<EventStatus> TryHandleEventAsync<TEvent>(IEventContext<TEvent> context)

        {
            if (context.Event is Unsubscribe request)
            {
                var executor = context.Behavior.GetExecutor();
                await StateflowsSubscriber.HandleUnsubscriptionAsync(executor.Context.Context, request, executor.ServiceProvider);
                return EventStatus.Consumed;
            }

            return EventStatus.NotConsumed;
        }
    }
}
