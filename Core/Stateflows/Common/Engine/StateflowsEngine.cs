using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Classes;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Registration.Builders;
using Stateflows.Common.Utilities;

namespace Stateflows.Common
{
    internal class StateflowsEngine : IStateflowsEngine, IAsyncDisposable
    {
        internal readonly StateflowsBuilder StateflowsBuilder;
        private readonly AsyncServiceScope Scope;
        private IServiceProvider ServiceProvider => Scope.ServiceProvider;
        private readonly IStateflowsLock Lock;
        private readonly CommonInterceptor Interceptor;
        private readonly IStateflowsTenantProvider TenantProvider;
        private readonly ITenantAccessor TenantAccessor;
        private readonly IStateflowsValueStorage ValueStorage;
        private readonly IStateflowsValidator[] Validators;
        private readonly Dictionary<string, IEventProcessor> Processors;
        private readonly ILogger<StateflowsEngine> logger;

        public StateflowsEngine(IServiceProvider serviceProvider, StateflowsBuilder stateflowsBuilder)
        {
            StateflowsBuilder = stateflowsBuilder;
            logger = serviceProvider.GetRequiredService<ILogger<StateflowsEngine>>();
            Scope = serviceProvider.CreateAsyncScope();
            Lock = ServiceProvider.GetRequiredService<IStateflowsLock>();
            Interceptor = ServiceProvider.GetRequiredService<CommonInterceptor>();
            TenantAccessor = ServiceProvider.GetRequiredService<ITenantAccessor>();
            TenantProvider = ServiceProvider.GetRequiredService<IStateflowsTenantProvider>();
            ValueStorage = ServiceProvider.GetRequiredService<IStateflowsValueStorage>();
            Validators = ServiceProvider.GetRequiredService<IEnumerable<IStateflowsValidator>>().ToArray();
            Processors = ServiceProvider.GetRequiredService<IEnumerable<IEventProcessor>>()
                .SelectMany(p => p.BehaviorTypes.Select(t => new { BehaviorTypes = t, Processor = p }))
                .ToDictionary(p => p.BehaviorTypes, p => p.Processor);
        }

        public ValueTask DisposeAsync()
            => Scope.DisposeAsync();

        [DebuggerHidden]
        public async Task HandleEventAsync(ExecutionToken token)
        {
            using var visibility = BehaviorExecutionVisibility.Enter(token.TargetId);
            var previousTenant = TenantAccessor.CurrentTenantId;
            var invoked = false;
            try
            {
                TenantAccessor.CurrentTenantId = token.TenantId;
                await Interceptor.ExecuteAsync(token.TenantId, async () =>
                {
                    invoked = true;
                    if (!string.Equals(token.TenantId, TenantProvider.GetCurrentTenantId(), StringComparison.Ordinal) ||
                        !string.Equals(token.TenantId, TenantAccessor.CurrentTenantId, StringComparison.Ordinal))
                        throw new InvalidOperationException("The tenant interceptor changed the validated tenant.");
                    await HandleTenantEventAsync(token);
                });
                if (!invoked)
                    throw new InvalidOperationException("The tenant interceptor did not execute the event.");
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Tenant-scoped event processing failed for {BehaviorId}.", token.TargetId);
                token.Status = EventStatus.Failed;
                token.Handled.Set();
            }
            finally
            {
                TenantAccessor.CurrentTenantId = previousTenant;
            }
        }

        private async Task HandleTenantEventAsync(ExecutionToken token)
        {
            await Task.Delay(1);
            
            var status = EventStatus.Invalid;
            var admittedOutput = false;

            try
            {
                if (token.EventHolder.TimeToLive > 0 &&
                    token.EventHolder.SentAt.ToUniversalTime().AddSeconds(token.EventHolder.TimeToLive) <= DateTime.UtcNow)
                {
                    token.Validation = new EventValidation(false);
                    token.Status = EventStatus.Invalid;
                    token.Handled.Set();
                    return;
                }
                ResponseHolder.SetResponses(token.Responses);
                try
                {
                    token.Validation = await token.EventHolder.ValidateAsync(Validators);
                }
                finally
                {
                    ResponseHolder.ClearResponses();
                }
                if (token.Validation.IsValid)
                {
                    if (!string.Equals(token.TenantId, TenantProvider.GetCurrentTenantId(), StringComparison.Ordinal) ||
                        !string.Equals(token.TenantId, TenantAccessor.CurrentTenantId, StringComparison.Ordinal))
                        throw new InvalidOperationException("Event validation changed the validated tenant.");
                    if (token.EventHolder.BoxedPayload is BehaviorOutput)
                    {
                        admittedOutput = true;
                        token.Status = EventStatus.Accepted;
                        token.Handled.Set();
                    }
                    status = await token.EventHolder.ProcessEventAsync(this, token.TargetId, token.Exceptions, token.Responses);
                }

                if (admittedOutput)
                {
                    if (status != EventStatus.Consumed)
                        logger.LogError("System output processing for {BehaviorId} returned {Status}.", token.TargetId, status);
                    return;
                }
                token.Validation = token.EventHolder.Validation;
                token.Status = status == EventStatus.Failed || token.Validation.IsValid
                    ? status
                    : EventStatus.Invalid;

                token.Handled.Set();
            }
            catch (Exception exception)
            {
                if (admittedOutput)
                {
                    logger.LogError(exception, "System output processing failed for {BehaviorId}.", token.TargetId);
                    return;
                }
                logger.LogError(exception, "Event processing failed for {BehaviorId}.", token.TargetId);
                token.Status = EventStatus.Failed;
                token.Handled.Set();
            }
        }

        [DebuggerHidden]
        async Task<EventStatus> IStateflowsEngine.ProcessEventAsync<TEvent>(BehaviorId id, EventHolder<TEvent> eventHolder, List<Exception> exceptions, Dictionary<object, EventHolder> responses)
        {
            var result = EventStatus.Undelivered;
            var tenantId = TenantAccessor.CurrentTenantId;

            if (!Processors.TryGetValue(id.Type, out var processor) || !Interceptor.BeforeExecute(id, eventHolder))
            {
                return result;
            }

            if (!string.Equals(tenantId, TenantProvider.GetCurrentTenantId(), StringComparison.Ordinal))
            {
                try
                {
                    throw new InvalidOperationException("An execution interceptor changed the validated tenant.");
                }
                finally
                {
                    Interceptor.AfterExecute(id, eventHolder);
                }
            }

            TenantAccessor.CurrentTenantId = tenantId;
            
            if (eventHolder.Payload is Finalize { Mode: FinalizationMode.Immediate })
            {
                await ValueStorage.SetAsync(id, CommonValues.ForceFinalizeKey, true);
                await processor.CancelProcessingAsync(id);
            }

            await using var lockHandle = await (
                eventHolder.Payload is BehaviorOutput ||
                !processor.RequiresLock
                    ? Lock.AquireNoLockAsync(id)
                    : Lock.AquireLockAsync(id)
            );
            using var executionScope = new LegacyExecutionScope(id, eventHolder,
                () =>
                {
                    Interceptor.AfterExecute(id, eventHolder);
                    if (!string.Equals(tenantId, TenantProvider.GetCurrentTenantId(), StringComparison.Ordinal) ||
                        !string.Equals(tenantId, TenantAccessor.CurrentTenantId, StringComparison.Ordinal))
                        throw new InvalidOperationException("An execution interceptor changed the validated tenant during cleanup.");
                })
            {
                LockLost = lockHandle.LockLost
            };

            try
            {
                try
                {
                    ResponseHolder.SetResponses(responses);

                    result = processor is Stateflows.Activities.Engine.Processor activities &&
                        (eventHolder.Payload is BehaviorOutput ||
                         (activities.HasBehaviorCalls(id) &&
                          !EventHeaderValues.IsEnabled(eventHolder.Headers, EventHeaderNames.Stream) &&
                          !EventHeaderValues.IsEnabled(eventHolder.Headers, EventHeaderNames.Checkpoint)))
                        ? await activities.ProcessLocalEventAsync(id, eventHolder, exceptions)
                        : await processor.ProcessEventAsync(id, eventHolder, exceptions);
                    if (executionScope.LockLost.IsCancellationRequested)
                        result = EventStatus.Failed;
                }
                finally
                {
                    var responseHolder = eventHolder.GetResponseHolder();
                    if (responseHolder != null)
                    {
                        responseHolder.Headers[EventHeaderNames.SenderId] = id;
                        responseHolder.Headers[EventHeaderNames.SentAt] = DateTime.Now;
                    }
                }
            }
            finally
            {
                executionScope.AfterExecute();
            }

            return result;
        }
    }
}
