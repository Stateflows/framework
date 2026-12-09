using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Stateflows.Actions;
using Stateflows.Actions.Registration.Interfaces;
using Stateflows.Activities;
using Stateflows.Activities.Registration.Interfaces;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Registration.Builders;
using Stateflows.StateMachines.Context.Classes;
using Stateflows.StateMachines.Models;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Registration.Interfaces.Internal;
using ActionBuildAction = Stateflows.Actions.Registration.Interfaces.ActionBuildAction;
using ActionDelegateAsync = Stateflows.Actions.Registration.ActionDelegateAsync;

namespace Stateflows.StateMachines.Registration.Interfaces.Base
{
    /// <summary>Registers predicates that decide whether an active state defers a candidate event.</summary>
    /// <typeparam name="TEvent">Deferred event payload type.</typeparam>
    /// <typeparam name="TReturn">The fluent deferral builder returned after configuration.</typeparam>
    /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
    public interface IBaseDeferralGuard<TEvent, out TReturn>
    {
        /// <summary>Registers predicates for the current deferral rule.</summary>
        /// <param name="guardAsync">Asynchronous predicate receiving the deferral context. Must return true to permit
        /// deferral.</param>
        /// <returns>The current deferral builder with the predicate registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        TReturn AddGuard(Func<IDeferralContext<TEvent>, Task<bool>> guardAsync)
            => AddGuards(guardAsync);
        
        /// <summary>Registers predicates for the current deferral rule.</summary>
        /// <param name="guardsAsync">Asynchronous predicates receiving the deferral context. Each must return true to
        /// permit deferral.</param>
        /// <returns>The current fluent deferral builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        TReturn AddGuards(params Func<IDeferralContext<TEvent>, Task<bool>>[] guardsAsync);

        /// <summary>Registers predicates for the current deferral rule.</summary>
        /// <param name="guardDelegate">Predicate returning <c>bool</c> or <c>Task&lt;bool&gt;</c>; parameters are resolved
        /// from execution services and supported contexts.</param>
        /// <returns>The current fluent deferral builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        private TReturn AddGuard(Delegate guardDelegate)
            => AddGuard(c => guardDelegate.InvokeDelegatePredicateAsync(
                StateflowsActivator.ResolveParameterValueFactories(
                    c.Behavior.ServiceProvider,
                    null,
                    "deferral guard",
                    guardDelegate.Method.GetParameters()
                )
            ));

        // TReturn AddGuard(Func<TEvent, bool> guard)
        //     => AddGuard(c => guard.Invoke(c.Event));
        //
        // TReturn AddGuard(Func<TEvent, Task<bool>> guardAsync)
        //     => AddGuard(c => guardAsync.Invoke(c.Event));

        /// <summary>Runs a new embedded Activity whenever this guard is evaluated.</summary>
        /// <param name="buildAction">Optional callback configuring the typed embedded Activity's utilities and middleware
        /// without redefining its graph.</param>
        /// <typeparam name="TActivity">Embedded behavior implementation of <see cref="IActivity" />. Its definition is
        /// registered for this embedding site.</typeparam>
        /// <returns>The current deferral builder with the activity guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        [DebuggerHidden]
        public TReturn AddGuardActivity<TActivity>(ActivityUtilsBuildAction buildAction = null)
            where TActivity : class, IActivity
            => AddGuardActivity<TActivity>(buildAction, null);

        /// <summary>Runs a new embedded Activity whenever this guard is evaluated.</summary>
        /// <typeparam name="TActivity">Embedded behavior implementation of <see cref="IActivity" />. Its definition is
        /// registered for this embedding site.</typeparam>
        /// <param name="buildAction">Optional callback configuring the typed embedded Activity's utilities and
        /// middleware without redefining its graph.</param>
        /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
        /// selector uses the default suffix; the framework-owned embedding prefix is preserved.</param>
        /// <returns>The current deferral builder with the activity guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        public TReturn AddGuardActivity<TActivity>(ActivityUtilsBuildAction buildAction, BehaviorInstanceIdSelectorAsync<IDeferralContext<TEvent>> instanceIdSelector)
            where TActivity : class, IActivity
        {
            var deferral = (IDeferralBuilder)this;
            var vertex = deferral.Vertex;
            var guardIndex = vertex.NextGuardDelegationIndex++;
            var activityName = $"{vertex.Graph.Name}.{vertex.Name}.{Event.GetName(deferral.EventType)}.deferral.{deferral.RegistrationAddress}";
            
            vertex.Graph.StateflowsBuilder.AddActivities(b => b.AddActivity<TActivity>(activityName, buildAction: buildAction), vertex.Graph.OwnerClass ?? vertex.Graph.Class, vertex.Graph.Class);
            deferral.RecordGuard(new OperationRegistration { ImplementationType = typeof(TActivity), Behavior = new BehaviorClass(BehaviorType.Activity, activityName) });
            return AddGuard(c => StateMachineActivityExtensions.RunDeferralGuardActivityAsync(guardIndex, c, activityName, instanceIdSelector));
        }

        /// <summary>Runs a new embedded Activity whenever this guard is evaluated.</summary>
        /// <param name="activityBuildAction">Callback configuring the embedded Activity's nodes, flows, and lifecycle.
        /// </param>
        /// <returns>The current deferral builder with the activity guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        public TReturn AddGuardActivity(ReactiveActivityBuildAction activityBuildAction)
            => AddGuardActivity(activityBuildAction, null);

        /// <summary>Runs a new embedded Activity whenever this guard is evaluated.</summary>
        /// <param name="activityBuildAction">Callback configuring the embedded Activity's nodes, flows, and
        /// lifecycle.</param>
        /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
        /// selector uses the default suffix; the framework-owned embedding prefix is preserved.</param>
        /// <returns>The current deferral builder with the activity guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        public TReturn AddGuardActivity(ReactiveActivityBuildAction activityBuildAction, BehaviorInstanceIdSelectorAsync<IDeferralContext<TEvent>> instanceIdSelector)
        {
            var deferral = (IDeferralBuilder)this;
            var vertex = deferral.Vertex;
            var guardIndex = vertex.NextGuardDelegationIndex++;
            var activityName = $"{vertex.Graph.Name}.{vertex.Name}.{Event.GetName(deferral.EventType)}.deferral.{deferral.RegistrationAddress}";
            
            vertex.Graph.StateflowsBuilder.AddActivities(b => b.AddActivity(activityName, activityBuildAction), vertex.Graph.OwnerClass ?? vertex.Graph.Class, vertex.Graph.Class);
            deferral.RecordGuard(new OperationRegistration { ImplementationType = null, Behavior = new BehaviorClass(BehaviorType.Activity, activityName) });
            return AddGuard(c => StateMachineActivityExtensions.RunDeferralGuardActivityAsync(guardIndex, c, activityName, instanceIdSelector));
        }

        /// <summary>Runs a new embedded Action whenever this guard is evaluated.</summary>
        /// <typeparam name="TAction">Embedded behavior implementation of <see cref="IAction" />. Its definition is
        /// registered for this embedding site.</typeparam>
        /// <param name="buildAction">Optional callback configuring the embedded Action's execution and middleware options.
        /// </param>
        /// <returns>The current deferral builder with the action guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        [DebuggerHidden]
        public TReturn AddGuardAction<TAction>(ActionBuildAction<TAction> buildAction = null)
            where TAction : class, IAction
            => AddGuardAction<TAction>(buildAction, null);

        /// <summary>Runs a new embedded Action whenever this guard is evaluated.</summary>
        /// <typeparam name="TAction">Embedded behavior implementation of <see cref="IAction" />. Its definition is
        /// registered for this embedding site.</typeparam>
        /// <param name="buildAction">Optional callback configuring the embedded Action's execution and middleware
        /// options.</param>
        /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
        /// selector uses the default suffix; the framework-owned embedding prefix is preserved.</param>
        /// <returns>The current deferral builder with the action guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        public TReturn AddGuardAction<TAction>(ActionBuildAction<TAction> buildAction, BehaviorInstanceIdSelectorAsync<IDeferralContext<TEvent>> instanceIdSelector)
            where TAction : class, IAction
        {
            var deferral = (IDeferralBuilder)this;
            var vertex = deferral.Vertex;
            var guardIndex = vertex.NextGuardDelegationIndex++;
            var actionName = $"{vertex.Graph.Name}.{vertex.Name}.{Event.GetName(deferral.EventType)}.deferral.{deferral.RegistrationAddress}";
            
            vertex.Graph.StateflowsBuilder.AddActions(b => b.AddAction<TAction>(actionName, buildAction: buildAction), vertex.Graph.OwnerClass ?? vertex.Graph.Class, vertex.Graph.Class);
            deferral.RecordGuard(new OperationRegistration { ImplementationType = typeof(TAction), Behavior = new BehaviorClass(BehaviorType.Action, actionName) });
            return AddGuard(c => StateMachineActionExtensions.RunDeferralGuardActionAsync(guardIndex, c, actionName, instanceIdSelector));
        }

        /// <summary>Runs a new embedded Action whenever this guard is evaluated.</summary>
        /// <param name="actionDelegate">Asynchronous implementation receiving the embedded Action's execution context.
        /// </param>
        /// <param name="buildAction">Optional callback configuring the embedded Action's execution and middleware options.
        /// </param>
        /// <returns>The current deferral builder with the action guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        public TReturn AddGuardAction(ActionDelegateAsync actionDelegate, ActionBuildAction buildAction = null)
            => AddGuardAction(actionDelegate, buildAction, null);

        /// <summary>Runs a new embedded Action whenever this guard is evaluated.</summary>
        /// <param name="actionDelegate">Asynchronous implementation receiving the embedded Action's execution
        /// context.</param>
        /// <param name="buildAction">Optional callback configuring the embedded Action's execution and middleware
        /// options.</param>
        /// <param name="instanceIdSelector">Optional asynchronous selector for the variable instance-ID suffix. A null
        /// selector uses the default suffix; the framework-owned embedding prefix is preserved.</param>
        /// <returns>The current deferral builder with the action guard registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups" />
        public TReturn AddGuardAction(ActionDelegateAsync actionDelegate, ActionBuildAction buildAction, BehaviorInstanceIdSelectorAsync<IDeferralContext<TEvent>> instanceIdSelector)
        {
            var deferral = (IDeferralBuilder)this;
            var vertex = deferral.Vertex;
            var guardIndex = vertex.NextGuardDelegationIndex++;
            var actionName = $"{vertex.Graph.Name}.{vertex.Name}.{Event.GetName(deferral.EventType)}.deferral.{deferral.RegistrationAddress}";
            
            vertex.Graph.StateflowsBuilder.AddActions(b => b.AddAction(actionName, actionDelegate, buildAction), vertex.Graph.OwnerClass ?? vertex.Graph.Class, vertex.Graph.Class);
            deferral.RecordGuard(new OperationRegistration { ImplementationType = null, Behavior = new BehaviorClass(BehaviorType.Action, actionName) });
            return AddGuard(c => StateMachineActionExtensions.RunDeferralGuardActionAsync(guardIndex, c, actionName, instanceIdSelector));
        }

        /// <summary>Registers predicates for the current deferral rule.</summary>
        /// <param name="guard">Synchronous predicate receiving the deferral context. Must return true to permit deferral.
        /// </param>
        /// <returns>The current deferral builder with the predicate registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        [DebuggerHidden]
        public TReturn AddGuard(Func<IDeferralContext<TEvent>, bool> guard)
            => AddGuards(guard);
        
        /// <summary>Registers predicates for the current deferral rule.</summary>
        /// <param name="guards">Synchronous predicates receiving the deferral context. Each must return true to permit
        /// deferral.</param>
        /// <returns>The current fluent deferral builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        public TReturn AddGuards(params Func<IDeferralContext<TEvent>, bool>[] guards)
            => AddGuards(guards.Select(guard => guard.ToAsync()).ToArray());

        /// <summary>Registers typed predicates for the current deferral rule.</summary>
        /// <typeparam name="TGuard">Typed guard implementing <see cref="IDeferralGuard&lt;TEvent&gt;" />. Its result must
        /// be true for this predicate to accept.</typeparam>
        /// <param name="buildAction">Optional callback configuring the activated typed handler before its handler method is
        /// invoked.</param>
        /// <returns>The current deferral builder with the typed predicate registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        [DebuggerHidden]
        TReturn AddGuard<TGuard>(ElementBuildAction<TGuard> buildAction = null)
            where TGuard : class, IDeferralGuard<TEvent>
        {
            ((IDeferralBuilder)this).RecordGuard(OperationRegistration.Leaf(typeof(TGuard)));
            return AddGuard(async c =>
            {
                var transition = await ((BaseContext)c).Context.Executor.GetDeferralGuardAsync<TGuard, TEvent>(c);
                buildAction?.Invoke(new ElementBuilder<TGuard>(transition));
                return await transition.GuardAsync(c.Event);
            });
        }

        /// <summary>Registers negated predicates for the current deferral rule.</summary>
        /// <param name="guardAsync">Asynchronous predicate receiving the deferral context. Must return false for the
        /// negated guard to permit deferral.</param>
        /// <returns>The current deferral builder with the inverted predicate registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        [DebuggerHidden]
        TReturn AddNegatedGuard(Func<IDeferralContext<TEvent>, Task<bool>> guardAsync)
            => AddNegatedGuards(guardAsync);
        
        /// <summary>Registers negated predicates for the current deferral rule.</summary>
        /// <param name="guardsAsync">Asynchronous predicates receiving the deferral context. Each must return false for the
        /// negated guard to permit deferral.</param>
        /// <returns>The current fluent deferral builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        TReturn AddNegatedGuards(params Func<IDeferralContext<TEvent>, Task<bool>>[] guardsAsync)
        {
            foreach (var guardAsync in guardsAsync)
            {
                ((IDeferralBuilder)this).RecordGuard(OperationRegistration.Leaf(null, true));
                AddGuard(async c => !await guardAsync.Invoke(c));
            }
            return (TReturn)this;
        }

        /// <summary>Registers negated predicates for the current deferral rule.</summary>
        /// <param name="guard">Synchronous predicate receiving the deferral context. Must return false for the negated
        /// guard to permit deferral.</param>
        /// <returns>The current deferral builder with the inverted predicate registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        [DebuggerHidden]
        public TReturn AddNegatedGuard(Func<IDeferralContext<TEvent>, bool> guard)
            => AddNegatedGuards(guard);
        
        /// <summary>Registers negated predicates for the current deferral rule.</summary>
        /// <param name="guards">Synchronous predicates receiving the deferral context. Each must return false for the
        /// negated guard to permit deferral.</param>
        /// <returns>The current fluent deferral builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        public TReturn AddNegatedGuards(params Func<IDeferralContext<TEvent>, bool>[] guards)
            => AddNegatedGuards(guards.Select(guard => guard.ToAsync()).ToArray());
        
        /// <summary>Registers negated typed predicates for the current deferral rule.</summary>
        /// <typeparam name="TGuard">Typed guard implementing <see cref="IDeferralGuard&lt;TEvent&gt;" />. Its result must
        /// be false for this predicate to accept.</typeparam>
        /// <param name="buildAction">Optional callback configuring the activated typed handler before its handler method is
        /// invoked.</param>
        /// <returns>The current deferral builder with the inverted typed predicate registered.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.2.-In-State-Event-Deferrals" />
        [DebuggerHidden]
        TReturn AddNegatedGuard<TGuard>(ElementBuildAction<TGuard> buildAction = null)
            where TGuard : class, IDeferralGuard<TEvent>
        {
            ((IDeferralBuilder)this).RecordGuard(OperationRegistration.Leaf(typeof(TGuard), true));
            return AddGuard(async c =>
            {
                var transition = await ((BaseContext)c).Context.Executor.GetDeferralGuardAsync<TGuard, TEvent>(c);
                buildAction?.Invoke(new ElementBuilder<TGuard>(transition));
                return !await transition.GuardAsync(c.Event);
            });
        }
    }
}
