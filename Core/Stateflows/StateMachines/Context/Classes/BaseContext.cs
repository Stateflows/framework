using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;

namespace Stateflows.StateMachines.Context.Classes
{
    internal class BaseContext : IStateflowsContextProvider, IBehaviorLocator
    {
        private readonly CancellationToken cancellationToken;

        public BaseContext(RootContext context)
        {
            Context = context;
            cancellationToken = LegacyExecutionScope.Current?.LockLost ?? CancellationToken.None;
        }

        public RootContext Context { get; }

        public ExecutionMode ExecutionMode => ExecutionMode.Transactional;
        public object? ExecutionTrigger => Context.ExecutionTriggerHolder?.BoxedPayload;
        public Guid? ExecutionTriggerId => Context.ExecutionTriggerHolder?.Id;
        public virtual IDictionary<string, object>? Headers => Context.ExecutionTriggerHolder?.Headers;

        public IEnumerable<IExecutionStep> ExecutionSteps => Context.ExecutionSteps;

        private StateMachineContext? stateMachine;
        public StateMachineContext StateMachine => stateMachine ??= new StateMachineContext(Context);

        private BehaviorContext? behavior;
        internal BehaviorContext Behavior => behavior ??= new BehaviorContext(Context.Context, StateMachine.ServiceProvider);

        private IBehaviorLocator? behaviorLocator;
        private IBehaviorLocator BehaviorLocator => behaviorLocator ??= Context.Executor.ServiceProvider.GetService<IBehaviorLocator>();

        public bool TryLocateBehavior(BehaviorId id, out IBehavior behavior)
            => BehaviorLocator.TryLocateBehavior(id, out behavior);

        StateflowsContext IStateflowsContextProvider.Context => Context.Context;
        
        public CancellationToken CancellationToken => cancellationToken;
    }
}
