using System;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.StateMachines.Context.Interfaces;

namespace Stateflows.StateMachines
{
    internal abstract class StateMachinePlugin : global::Stateflows.Common.Classes.BehaviorInterceptor, IStateMachinePlugin
    {
        protected Engine.Executor Executor { get; private set; } = null!;

        public void BindExecutor(Engine.Executor executor)
        {
            if (Executor != null && !ReferenceEquals(Executor, executor))
                throw new InvalidOperationException("A state machine plugin cannot be shared between executors.");
            Executor = executor;
        }

        public virtual Task OnActionAsync(IStateMachineActionObservationContext context, Func<Task> next) => next();
        public virtual Task OnPredicateAsync(IStateMachinePredicateObservationContext predicateContext, Func<Task<bool>> next) => next();
        public virtual Task OnHostedBehaviorInitializeAsync(IHostedBehaviorObservationContext context, Func<Task> next) => next();
        public virtual Task OnHostedBehaviorFinalizeAsync(IHostedBehaviorObservationContext context, Func<Task> next) => next();
        public virtual Task OnHostedBehaviorEventForwardAsync(IHostedBehaviorObservationContext context, Func<Task> next) => next();

        public virtual Task OnDeferralGuardAsync(IDeferralObservationContext context, Func<Task<bool>> next)
            => next();

        public virtual Task OnEventDeferredAsync(IDeferralObservationContext context, Func<Task> next)
            => next();

        public override Task<EventStatus> ProcessEventAsync<TEvent>(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, Func<Task<EventStatus>> next)
            => next();

        public virtual Task OnStateMachineInitializeAsync(IStateMachineInitializationContext context, bool implicitInitialization, Func<Task<bool>> next)
            => next();

        public virtual Task OnStateMachineFinalizeAsync(IStateMachineActionContext context, Func<Task> next)
            => next();

        public virtual Task OnStateInitializeAsync(IStateActionContext context, Func<Task> next)
            => next();

        public virtual Task OnStateFinalizeAsync(IStateActionContext context, Func<Task> next)
            => next();

        public virtual Task OnStateEntryAsync(IStateActionContext context, Func<Task> next)
            => next();

        public virtual Task OnStateExitAsync(IStateActionContext context, Func<Task> next)
            => next();

        public virtual Task OnTransitionGuardAsync<TEvent>(ITransitionContext<TEvent> context, Func<Task<bool>> next)
            => next();

        public virtual Task OnTransitionEffectAsync<TEvent>(ITransitionContext<TEvent> context, Func<Task> next)
            => next();

        public virtual Task<bool> OnStateMachineInitializationExceptionAsync(IStateMachineInitializationContext context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnStateMachineFinalizationExceptionAsync(IStateMachineActionContext context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnDeferralGuardExceptionAsync(IDeferralObservationContext context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnTransitionGuardExceptionAsync<TEvent>(ITransitionContext<TEvent> context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnTransitionEffectExceptionAsync<TEvent>(ITransitionContext<TEvent> context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnStateInitializationExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnStateFinalizationExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnStateEntryExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(false);

        public virtual Task<bool> OnStateExitExceptionAsync(IStateActionContext context, Exception exception)
            => Task.FromResult(false);
    }
}