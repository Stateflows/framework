using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;

namespace Stateflows.Systems.Engine;

internal sealed class Processor(IStateflowsStorage storage, IServiceProvider services) : IEventProcessor
{
    public string[] BehaviorTypes => [BehaviorType.System];

    public bool RequiresLock => true;

    public Task<EventStatus> ProcessEventAsync<TEvent>(BehaviorId id, EventHolder<TEvent> holder, List<Exception> exceptions)
        => ContextExecution.RunAsync(storage, id, exceptions, async execution =>
        {
            using var observation = BehaviorObservation.Enter(id, services);
            if (Array.IndexOf(Provider.Classes, id.BehaviorClass) < 0)
            {
                execution.Persist = false;
                return EventStatus.Undelivered;
            }
            if (!BehaviorVersionSelection.TrySelect(holder.Headers, execution.Context.Version, out var version) ||
                version is not 0 and not 1)
            {
                execution.Persist = false;
                return EventStatus.Rejected;
            }
            execution.Context.Status = BehaviorStatus.Initialized;
            execution.Context.Version = 1;
            execution.Context.ExecutionTriggerHolder = holder;
            var executor = new Executor(execution.Context, services);
            var result = await executor.ProcessAsync(holder);
            execution.Persist = result == EventStatus.Consumed;
            return result;
        });

    public Task CancelProcessingAsync(BehaviorId id) => Task.CompletedTask;
}
