using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Subscription;
using Stateflows.Common.Engine;
using Stateflows.StateMachines.Extensions;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Context.Classes;

namespace Stateflows.StateMachines.EventHandlers
{
    internal class ResetHandler : IStateMachineEventHandler
    {
        public Type EventType => typeof(Reset);

        public async Task<EventStatus> TryHandleEventAsync<TEvent>(IEventContext<TEvent> context)
        {
            if (context.Event is Reset request)
            {
                var executor = context.Behavior.GetExecutor();
                if (executor.Initialized)
                {
                    await OwnedBehaviorReset.ResetAsync(executor.Context.Context, executor.ServiceProvider, request.Mode,
                        RootContext.GetHostedBehaviorIds(executor.Context.Context));
                    executor.Reset(request.Mode);
                    if (request.Mode == ResetMode.Full)
                        await StateflowsSubscriber.ResetPublisherStateAfterCommitAsync(executor.Context.Context, executor.ServiceProvider);
                    
                    return EventStatus.Consumed;
                }

                return EventStatus.Rejected;
            }

            return EventStatus.NotConsumed;
        }
    }
}
