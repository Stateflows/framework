using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Subscription;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Extensions;

namespace Stateflows.StateMachines.EventHandlers
{
    internal class SubscriptionHandler : IStateMachineEventHandler
    {
        public Type EventType => typeof(Subscribe);

        public async Task<EventStatus> TryHandleEventAsync<TEvent>(IEventContext<TEvent> context)

        {
            if (context.Event is Subscribe request)
            {
                var executor = context.Behavior.GetExecutor();
                var state = executor.Context.Context;
                await StateflowsSubscriber.HandleSubscriptionAsync(state, request, executor.ServiceProvider);

                return EventStatus.Consumed;
            }

            return EventStatus.NotConsumed;
        }
    }
}
