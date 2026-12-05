using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Subscription;
using Stateflows.Activities.Extensions;
using Stateflows.Activities.Context.Interfaces;

namespace Stateflows.Activities.EventHandlers
{
    internal class SubscriptionHandler : IActivityEventHandler
    {
        public Type EventType => typeof(Subscribe);

        public async Task<EventStatus> TryHandleEventAsync<TEvent>(IEventContext<TEvent> context)
        {
            if (context.Event is Subscribe request)
            {
                var executor = context.Behavior.GetExecutor();
                var state = executor.Context.Context;
                await StateflowsSubscriber.HandleSubscriptionAsync(state, request, executor.NodeScope.ServiceProvider);
                return EventStatus.Consumed;
            }

            return EventStatus.NotConsumed;
        }
    }
}
