using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Engine;
using Stateflows.Common.Context.Classes;
using Stateflows.Entities.Registration;

namespace Stateflows.Entities.Engine
{
    internal class Processor(
        EntitiesRegister register,
        IStateflowsStorage storage,
        IServiceProvider serviceProvider
    ) : IEventProcessor
    {
        public string[] BehaviorTypes => [BehaviorType.Entity];

        public bool RequiresLock => true;

        [DebuggerHidden]
        public Task<EventStatus> ProcessEventAsync<TEvent>(BehaviorId id, EventHolder<TEvent> eventHolder, List<Exception> exceptions)
            => ContextExecution.RunAsync(storage, id, exceptions, async execution =>
            {
                var stateflowsContext = execution.Context;

                if (!BehaviorVersionSelection.TrySelect(eventHolder.Headers, stateflowsContext.Version, out var selectedVersion))
                {
                    execution.Persist = false;
                    return EventStatus.Rejected;
                }

                stateflowsContext.ExecutionTriggerHolder = eventHolder;

                var key = selectedVersion != 0
                    ? $"{id.Name}.{selectedVersion}"
                    : $"{id.Name}.current";

                if (!register.Entities.TryGetValue(key, out var registration))
                {
                    execution.Persist = false;
                    return eventHolder.Headers.ContainsKey(EventHeaderNames.BehaviorVersion) ? EventStatus.Rejected : EventStatus.Undelivered;
                }

                var embedding = EventHeaderValues.Get<BehaviorEmbedding>(eventHolder.Headers, EventHeaderNames.BehaviorEmbedding);
                if (embedding != null)
                {
                    stateflowsContext.ContextOwnerId = embedding.OwnerId;
                    stateflowsContext.ContextParentId = embedding.ParentId;
                }

                using var behaviorContext = new BehaviorContext(stateflowsContext, serviceProvider);
                var inspection = await EntityInspection.CreateAsync(register, registration, behaviorContext);
                var executor = new Executor(registration, stateflowsContext, serviceProvider, inspection);
                var reportedStatus = executor.ReportedStatus;

                var noImplicitInitialization = EventHeaderValues.IsEnabled(
                    eventHolder.Headers, EventHeaderNames.NoImplicitInitialization);

                var commonInterceptor = serviceProvider.GetRequiredService<CommonInterceptor>();
                using var commonEventContext = new EventContext<TEvent>(stateflowsContext, serviceProvider, eventHolder);
                EventStatus result;
                try
                {
                    result = await commonInterceptor.ProcessEventAsync(commonEventContext,
                        () => inspection.ProcessEventAsync(eventHolder, async () =>
                    {
                        if (!await executor.ValidateFieldWriteAsync(eventHolder))
                        {
                            execution.Persist = false;
                            return EventStatus.Invalid;
                        }

                        var status = await executor.TryInitializeAsync(eventHolder.Payload);
                        if (status == EventStatus.Failed)
                        {
                            return status;
                        }

                        if (status != EventStatus.Initialized)
                        {
                            if (!executor.Initialized && !noImplicitInitialization)
                            {
                                await executor.EnsureInitializedAsync();
                            }

                            status = executor.Initialized || Executor.IsProcessedWhenNotInitialized(eventHolder)
                                ? await executor.DoProcessAsync(eventHolder)
                                : EventStatus.NotInitialized;
                        }

                        if (status == EventStatus.Invalid)
                            execution.Persist = false;
                        return status;
                    }));
                }
                finally
                {
                    if (eventHolder.IsRespondedTo())
                    {
                        await commonInterceptor.DoRequestRespondedAsync(
                            stateflowsContext,
                            commonEventContext, eventHolder, eventHolder.GetResponseHolder());
                    }
                }

                if (stateflowsContext.Status == BehaviorStatus.Initialized)
                {
                    stateflowsContext.Version = registration.Version;
                }

                if (executor.ReportedStatus != reportedStatus)
                {
                    var entityInfo = executor.GetEntityInfo();
                    ((IBehaviorContext)behaviorContext).Publish(entityInfo, _ => { });
                    ((IBehaviorContext)behaviorContext).Publish<BehaviorInfo>(entityInfo, _ => { });
                }

                return result;
            });

        public Task CancelProcessingAsync(BehaviorId id)
            => Task.CompletedTask;
    }
}
