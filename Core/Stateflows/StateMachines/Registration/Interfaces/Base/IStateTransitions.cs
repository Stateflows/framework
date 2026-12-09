using System.Collections.Generic;
using System.Diagnostics;
using Stateflows.Common;
using Stateflows.Payloads;
using Stateflows.StateMachines.Registration.Builders;
using Stateflows.StateMachines.Extensions;
using Stateflows.StateMachines.Registration.Interfaces.Internal;

namespace Stateflows.StateMachines.Registration.Interfaces.Base
{
    /// <summary>Adds triggered, internal, fallback, and completion transitions from the current state.</summary>
    /// <typeparam name="TReturn">The source-state builder returned after configuring each transition.</typeparam>
    /// <remarks>Named overloads match payloads by their registered event name and supply a
    /// <see cref="Payload" /> payload to callbacks. Typed overloads use CLR trigger metadata.
    /// Exception-triggered transitions enable polymorphic matching, so a transition for a base exception can accept a
    /// registered derived exception type. Exception events are processed separately from the failed operation; taking
    /// an exception transition does not resume or commit that failed execution. See
    /// <see href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition">transitions</see>.</remarks>
    /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
    public interface IStateTransitions<out TReturn>
    {

        /// <summary>Adds a transition from the current state triggered by any of the given payload names.</summary>
        /// <param name="eventNames">Registered payload names to match. Must contain at least one name; names must be
        /// distinct and must not be null, empty, or whitespace.</param>
        /// <param name="targetStateName">Registered name of the target vertex.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics. Callbacks receive the payload.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.6.-Payloads" />
        TReturn AddPayloadTransition(IReadOnlyList<string> eventNames, string targetStateName, TransitionBuildAction<Payload> transitionBuildAction = null)
        {
            var names = PayloadNameSet.Validate(eventNames, nameof(eventNames));
            System.ArgumentException.ThrowIfNullOrWhiteSpace(targetStateName);
            new StateBuilder(((IVertexBuilder)this).Vertex)
                .AddTransitionInternal(targetStateName, false, transitionBuildAction, names);
            return (TReturn)this;
        }

        /// <summary>Adds an internal transition triggered by any of the given payload names.</summary>
        /// <param name="eventNames">Registered payload names to match.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards and effects.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.3.-Internal-Transition" />
        TReturn AddInternalPayloadTransition(IReadOnlyList<string> eventNames, InternalTransitionBuildAction<Payload> transitionBuildAction = null)
        {
            var names = PayloadNameSet.Validate(eventNames, nameof(eventNames));
            new StateBuilder(((IVertexBuilder)this).Vertex).AddTransitionInternal<Payload>(
                Constants.DefaultTransitionTarget, false,
                b => transitionBuildAction?.Invoke((IInternalTransitionBuilder<Payload>)b), names);
            return (TReturn)this;
        }

        /// <summary>Adds a fallback transition triggered by any of the given payload names.</summary>
        /// <param name="eventNames">Registered payload names to match.</param>
        /// <param name="targetStateName">Registered name of the target vertex.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        TReturn AddElsePayloadTransition(IReadOnlyList<string> eventNames, string targetStateName, ElseTransitionBuildAction<Payload> transitionBuildAction = null)
        {
            var names = PayloadNameSet.Validate(eventNames, nameof(eventNames));
            System.ArgumentException.ThrowIfNullOrWhiteSpace(targetStateName);
            new StateBuilder(((IVertexBuilder)this).Vertex).AddTransitionInternal<Payload>(
                targetStateName, true, b => transitionBuildAction?.Invoke((IElseTransitionBuilder<Payload>)b), names);
            return (TReturn)this;
        }

        /// <summary>Adds a fallback internal transition triggered by any of the given payload names.</summary>
        /// <param name="eventNames">Registered payload names to match.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        TReturn AddElseInternalPayloadTransition(IReadOnlyList<string> eventNames, ElseInternalTransitionBuildAction<Payload> transitionBuildAction = null)
        {
            var names = PayloadNameSet.Validate(eventNames, nameof(eventNames));
            new StateBuilder(((IVertexBuilder)this).Vertex).AddTransitionInternal<Payload>(
                Constants.DefaultTransitionTarget, true,
                b => transitionBuildAction?.Invoke((IElseInternalTransitionBuilder<Payload>)b), names);
            return (TReturn)this;
        }

        /// <summary>Adds a payload transition to the vertex identified by its type.</summary>
        /// <typeparam name="TTargetState">Vertex implementation whose registered name identifies the transition
        /// target.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddPayloadTransition<TTargetState>(IReadOnlyList<string> eventNames, TransitionBuildAction<Payload> transitionBuildAction = null)
            where TTargetState : class, IVertex
            => AddPayloadTransition(eventNames, State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds a payload transition using a transition implementation's definition, guard, and effect
        /// hooks.</summary>
        /// <typeparam name="TTransition">Transition implementation providing definition, guard, and effect hooks for
        /// the named payload trigger.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="targetStateName">Registered name of the transition's target vertex.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddPayloadTransition<TTransition>(IReadOnlyList<string> eventNames, string targetStateName,
            TransitionBuildAction<Payload> transitionBuildAction = null)
            where TTransition : class, ITransition<Payload>
            => AddPayloadTransition(eventNames, targetStateName, b =>
            {
                b.AddTransitionEvents<TTransition, Payload>();
                transitionBuildAction?.Invoke(b);
            });

        /// <summary>Adds a typed payload transition to the vertex identified by its type.</summary>
        /// <typeparam name="TTransition">Transition implementation providing definition, guard, and effect hooks for
        /// the named payload trigger.</typeparam>
        /// <typeparam name="TTargetState">Vertex implementation whose registered name identifies the transition
        /// target.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddPayloadTransition<TTransition, TTargetState>(IReadOnlyList<string> eventNames, TransitionBuildAction<Payload> transitionBuildAction = null)
            where TTransition : class, ITransition<Payload>
            where TTargetState : class, IVertex
            => AddPayloadTransition<TTransition>(eventNames, State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds an internal payload transition using a transition implementation's hooks.</summary>
        /// <typeparam name="TTransition">Transition implementation providing definition, guard, and effect hooks for
        /// the named payload trigger.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddInternalPayloadTransition<TTransition>(IReadOnlyList<string> eventNames, InternalTransitionBuildAction<Payload> transitionBuildAction = null)
            where TTransition : class, ITransition<Payload>
            => AddInternalPayloadTransition(eventNames, b =>
            {
                ((ITransitionBuilder<Payload>)b).AddTransitionEvents<TTransition, Payload>();
                transitionBuildAction?.Invoke(b);
            });

        /// <summary>Adds a fallback payload transition to the vertex identified by its type.</summary>
        /// <typeparam name="TTargetState">Vertex implementation whose registered name identifies the transition
        /// target.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddElsePayloadTransition<TTargetState>(IReadOnlyList<string> eventNames, ElseTransitionBuildAction<Payload> transitionBuildAction = null)
            where TTargetState : class, IVertex
            => AddElsePayloadTransition(eventNames, State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds a fallback payload transition using an effect implementation.</summary>
        /// <typeparam name="TTransition">Transition implementation providing the fallback effect for the named payload
        /// trigger.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="targetStateName">Registered name of the transition's target vertex.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddElsePayloadTransition<TTransition>(IReadOnlyList<string> eventNames, string targetStateName,
            ElseTransitionBuildAction<Payload> transitionBuildAction = null)
            where TTransition : class, ITransitionEffect<Payload>
            => AddElsePayloadTransition(eventNames, targetStateName, b =>
            {
                b.AddElseTransitionEvents<TTransition, Payload>();
                transitionBuildAction?.Invoke(b);
            });

        /// <summary>Adds a typed fallback payload transition to the vertex identified by its type.</summary>
        /// <typeparam name="TTransition">Transition implementation providing the fallback effect for the named payload
        /// trigger.</typeparam>
        /// <typeparam name="TTargetState">Vertex implementation whose registered name identifies the transition
        /// target.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddElsePayloadTransition<TTransition, TTargetState>(IReadOnlyList<string> eventNames, ElseTransitionBuildAction<Payload> transitionBuildAction = null)
            where TTransition : class, ITransitionEffect<Payload>
            where TTargetState : class, IVertex
            => AddElsePayloadTransition<TTransition>(eventNames, State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds an internal fallback payload transition using an effect implementation.</summary>
        /// <typeparam name="TTransition">Transition implementation providing the fallback effect for the named payload
        /// trigger.</typeparam>
        /// <param name="eventNames">Registered payload event names to match. The set must be nonempty, contain distinct
        /// names, and contain no null, empty, or whitespace names.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the selected transition's guards and
        /// effects where supported.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        TReturn AddElseInternalPayloadTransition<TTransition>(IReadOnlyList<string> eventNames, ElseInternalTransitionBuildAction<Payload> transitionBuildAction = null)
            where TTransition : class, ITransitionEffect<Payload>
            => AddElseInternalPayloadTransition(eventNames, b =>
            {
                ((IElseTransitionBuilder<Payload>)b).AddElseTransitionEvents<TTransition, Payload>();
                transitionBuildAction?.Invoke(b);
            });

        #region AddTransition
        /// <summary>Adds an event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        TReturn AddTransition<TEvent>(string targetStateName, TransitionBuildAction<TEvent> transitionBuildAction = null);

        /// <summary>Adds an event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TTransition">Typed transition implementation of <see cref="ITransition&lt;TEvent&gt;" /> whose
        /// supported definition, guard, and effect hooks are applied before the configuration callback.</typeparam>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        [DebuggerHidden]
        public TReturn AddTransition<TEvent, TTransition, TTargetState>(TransitionBuildAction<TEvent> transitionBuildAction = null)
            where TTransition : class, ITransition<TEvent>
            where TTargetState : class, IVertex
            => AddTransition<TEvent, TTransition>(State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds an event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TTransition">Typed transition implementation of <see cref="ITransition&lt;TEvent&gt;" /> whose
        /// supported definition, guard, and effect hooks are applied before the configuration callback.</typeparam>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        [DebuggerHidden]
        public TReturn AddTransition<TEvent, TTransition>(string targetStateName,
            TransitionBuildAction<TEvent> transitionBuildAction = null)
            where TTransition : class, ITransition<TEvent>
        {
            var result = AddTransition<TEvent>(
                targetStateName,
                b =>
                {
                    b.AddTransitionEvents<TTransition, TEvent>();
                    transitionBuildAction?.Invoke(b);
                }
            );

            return result;
        }

        /// <summary>Adds an event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        [DebuggerHidden]
        public TReturn AddTransition<TEvent, TTargetState>(TransitionBuildAction<TEvent> transitionBuildAction = null)
            where TTargetState : class, IVertex
            => AddTransition(State<TTargetState>.Name, transitionBuildAction);
        #endregion
        
        #region AddDefaultTransition

        /// <summary>Adds a completion transition from the current state.</summary>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        TReturn AddDefaultTransition(string targetStateName, DefaultTransitionBuildAction transitionBuildAction = null);

        /// <summary>Adds a completion transition from the current state.</summary>
        /// <typeparam name="TTransition">Typed transition implementation of <see cref="IDefaultTransition" /> whose
        /// supported definition, guard, and effect hooks are applied before the configuration callback.</typeparam>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        [DebuggerHidden]
        public TReturn AddDefaultTransition<TTransition, TTargetState>(DefaultTransitionBuildAction transitionBuildAction = null)
            where TTransition : class, IDefaultTransition
            where TTargetState : class, IVertex
            => AddDefaultTransition<TTransition>(State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds a completion transition from the current state.</summary>
        /// <typeparam name="TTransition">Typed transition implementation of <see cref="IDefaultTransition" /> whose
        /// supported definition, guard, and effect hooks are applied before the configuration callback.</typeparam>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        [DebuggerHidden]
        public TReturn AddDefaultTransition<TTransition>(string targetStateName, DefaultTransitionBuildAction transitionBuildAction = null)
            where TTransition : class, IDefaultTransition
        {
            var result = AddDefaultTransition(
                targetStateName,
                b =>
                {
                    b.AddDefaultTransitionEvents<TTransition>();
                    transitionBuildAction?.Invoke(b);
                }
            );

            return result;
        }

        /// <summary>Adds a completion transition from the current state.</summary>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards, effects, and
        /// local/external target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        [DebuggerHidden]
        public TReturn AddDefaultTransition<TTargetState>(DefaultTransitionBuildAction transitionBuildAction = null)
            where TTargetState : class, IVertex
            => AddDefaultTransition(State<TTargetState>.Name, transitionBuildAction);
        #endregion
        
        #region AddInternalTransition
        /// <summary>Adds an internal transition without exiting or re-entering the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <param name="transitionBuildAction">Callback configuring the transition's guards and effects.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.3.-Internal-Transition" />
        TReturn AddInternalTransition<TEvent>(InternalTransitionBuildAction<TEvent> transitionBuildAction);

        /// <summary>Adds an internal transition without exiting or re-entering the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TTransition">Typed transition implementation of <see cref="ITransition&lt;TEvent&gt;" /> whose
        /// supported definition, guard, and effect hooks are applied before the configuration callback.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's guards and effects. Runs
        /// after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.3.-Internal-Transition" />
        [DebuggerHidden]
        public TReturn AddInternalTransition<TEvent, TTransition>(InternalTransitionBuildAction<TEvent> transitionBuildAction = null)
            where TTransition : class, ITransition<TEvent>
        {
            var result = AddInternalTransition<TEvent>(b =>
            {
                ((ITransitionBuilder<TEvent>)b).AddTransitionEvents<TTransition, TEvent>();
                transitionBuildAction?.Invoke(b);
            });
            return result;
        }
        #endregion

        #region AddElseTransition
        /// <summary>Adds a fallback event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        TReturn AddElseTransition<TEvent>(string targetStateName, ElseTransitionBuildAction<TEvent> transitionBuildAction = null);

        /// <summary>Adds a fallback event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TElseTransition">Typed effect implementation of <see cref="ITransitionEffect&lt;TEvent&gt;" />
        /// for the fallback path; no guard is added.</typeparam>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        [DebuggerHidden]
        public TReturn AddElseTransition<TEvent, TElseTransition, TTargetState>(ElseTransitionBuildAction<TEvent> transitionBuildAction = null)
            where TElseTransition : class, ITransitionEffect<TEvent>
            where TTargetState : class, IVertex
            => AddElseTransition<TEvent, TElseTransition>(State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds a fallback event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TElseTransition">Typed effect implementation of <see cref="ITransitionEffect&lt;TEvent&gt;" />
        /// for the fallback path; no guard is added.</typeparam>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        [DebuggerHidden]
        public TReturn AddElseTransition<TEvent, TElseTransition>(string targetStateName, ElseTransitionBuildAction<TEvent> transitionBuildAction = null)
            where TElseTransition : class, ITransitionEffect<TEvent>
        {
            var result = AddElseTransition<TEvent>(
                targetStateName,
                b =>
                {
                    b.AddElseTransitionEvents<TElseTransition, TEvent>();
                    transitionBuildAction?.Invoke(b);
                }
            );

            return result;
        }

        /// <summary>Adds a fallback event-triggered transition from the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.1.-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        [DebuggerHidden]
        public TReturn AddElseTransition<TEvent, TTargetState>(ElseTransitionBuildAction<TEvent> transitionBuildAction = null)
            where TTargetState : class, IVertex
            => AddElseTransition(State<TTargetState>.Name, transitionBuildAction);
        #endregion
        
        #region AddElseDefaultTransition
        /// <summary>Adds a fallback completion transition from the current state.</summary>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        TReturn AddElseDefaultTransition(string targetStateName, ElseDefaultTransitionBuildAction transitionBuildAction = null);

        /// <summary>Adds a fallback completion transition from the current state.</summary>
        /// <typeparam name="TElseTransition">Typed effect implementation of <see cref="IDefaultTransitionEffect" /> for the
        /// fallback path; no guard is added.</typeparam>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        [DebuggerHidden]
        public TReturn AddElseDefaultTransition<TElseTransition, TTargetState>(ElseDefaultTransitionBuildAction transitionBuildAction = null)
            where TElseTransition : class, IDefaultTransitionEffect
            where TTargetState : class, IVertex
            => AddElseDefaultTransition<TElseTransition>(State<TTargetState>.Name, transitionBuildAction);

        /// <summary>Adds a fallback completion transition from the current state.</summary>
        /// <typeparam name="TElseTransition">Typed effect implementation of <see cref="IDefaultTransitionEffect" /> for the
        /// fallback path; no guard is added.</typeparam>
        /// <param name="targetStateName">Registered name of the target vertex. The target must be defined in the machine;
        /// this method does not create it.</param>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics. Runs after the typed transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        [DebuggerHidden]
        public TReturn AddElseDefaultTransition<TElseTransition>(string targetStateName, ElseDefaultTransitionBuildAction transitionBuildAction = null)
            where TElseTransition : class, IDefaultTransitionEffect
        {
            var result = AddElseDefaultTransition(
            targetStateName,
                b =>
                {
                    b.AddElseDefaultTransitionEvents<TElseTransition>();
                    transitionBuildAction?.Invoke(b);
                }
            );

            return result;
        }

        /// <summary>Adds a fallback completion transition from the current state.</summary>
        /// <typeparam name="TTargetState">Target vertex type. Its resolved state name identifies an already registered
        /// vertex; this overload does not register the target.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects and local/external
        /// target semantics.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.2.-Default-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        [DebuggerHidden]
        public TReturn AddElseDefaultTransition<TTargetState>(ElseDefaultTransitionBuildAction transitionBuildAction = null)
            where TTargetState : class, IVertex
            => AddElseDefaultTransition(State<TTargetState>.Name, transitionBuildAction);
        #endregion
        
        #region AddElseInternalTransition
        /// <summary>Adds a fallback internal transition without exiting or re-entering the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <param name="transitionBuildAction">Callback configuring the transition's effects.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.3.-Internal-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        TReturn AddElseInternalTransition<TEvent>(ElseInternalTransitionBuildAction<TEvent> transitionBuildAction);

        /// <summary>Adds a fallback internal transition without exiting or re-entering the current state.</summary>
        /// <typeparam name="TEvent">Trigger event payload type. Exception triggers also match derived exception types;
        /// ordinary event triggers use exact matching.</typeparam>
        /// <typeparam name="TElseTransition">Typed effect implementation of <see cref="ITransitionEffect&lt;TEvent&gt;" />
        /// for the fallback path; no guard is added.</typeparam>
        /// <param name="transitionBuildAction">Optional callback configuring the transition's effects. Runs after the typed
        /// transition's hooks have been registered.</param>
        /// <returns>The source-state builder for continued configuration.</returns>
        /// <remarks>The fallback is considered when ordinary matching transitions reject their paths. It has effects but no
        /// guard of its own.</remarks>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.2.4.3.-Internal-Transition" />
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.4.1.3.-Evaluation-of-Transitions#else-transitions" />
        [DebuggerHidden]
        public TReturn AddElseInternalTransition<TEvent, TElseTransition>(ElseInternalTransitionBuildAction<TEvent> transitionBuildAction = null)
            where TElseTransition : class, ITransitionEffect<TEvent>
        {
            var result = AddElseInternalTransition<TEvent>(b =>
            {
                ((IElseTransitionBuilder<TEvent>)b).AddElseTransitionEvents<TElseTransition, TEvent>();
                transitionBuildAction?.Invoke(b);
            });
            return result;
        }
        #endregion
    }
}
