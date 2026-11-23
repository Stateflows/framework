using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using Stateflows.Common;
using Stateflows.StateMachines.Context.Classes;
using Stateflows.StateMachines.Context.Interfaces;

namespace Stateflows.StateMachines.Engine
{
    internal class Exceptions : StateMachinePlugin
    {
        private readonly IStateMachineLocator locator;
        public Exceptions(IStateMachineLocator locator)
        {
            this.locator = locator;
        }
        
        private bool HandleException(IStateMachineActionContext context, Exception exception)
        {
            if (locator.TryLocateStateMachine(context.Behavior.Id, out var stateMachine))
            {
                var exceptionHeaders = context is IDeferralObservationContext deferralContext
                    ? deferralContext.objects.ToDictionary()
                    : context.Headers?.ToDictionary() ?? new Dictionary<string, object>();
                exceptionHeaders.Remove(EventHeaderNames.EventId);
                if (context is BaseContext baseContext &&
                    baseContext.Context.ExecutionTriggerHolder is { } originalExecutionTrigger)
                {
                    exceptionHeaders[EventHeaderNames.OriginalExecutionTrigger] = originalExecutionTrigger;
                }

                _ = stateMachine.SendAsync(exception, exceptionHeaders);
            }

            return true;
        }
        
        public override Task<bool> OnStateMachineInitializationExceptionAsync(IStateMachineInitializationContext context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnStateMachineFinalizationExceptionAsync(IStateMachineActionContext context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnDeferralGuardExceptionAsync(IDeferralObservationContext context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnTransitionGuardExceptionAsync<TEvent>(ITransitionContext<TEvent> context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnTransitionEffectExceptionAsync<TEvent>(ITransitionContext<TEvent> context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnStateInitializationExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnStateFinalizationExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnStateEntryExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(HandleException(context, exception));

        public override Task<bool> OnStateExitExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(HandleException(context, exception));
    }
}
