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
            await Task.Delay(1);
            
            var status = EventStatus.Invalid;
            var admittedOutput = false;

            try
            {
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

            if (!Processors.TryGetValue(id.Type, out var processor) || !Interceptor.BeforeExecute(id, eventHolder))
            {
                return result;
            }
            
            TenantAccessor.CurrentTenantId = TenantProvider.GetCurrentTenantId();
            
            if (eventHolder.Payload is Finalize { Mode: FinalizationMode.Immediate })
            {
                await ValueStorage.SetAsync(id, CommonValues.ForceFinalizeKey, true);
                await processor.CancelProcessingAsync(id);
            }

            await using var lockHandle = await (
                eventHolder.Payload is BehaviorOutput ||
                id.Type is not BehaviorType.Activity and not BehaviorType.Entity and not BehaviorType.StateMachine
                    ? Lock.AquireNoLockAsync(id)
                    : Lock.AquireLockAsync(id)
            );

            try
            {
                try
                {
                    ResponseHolder.SetResponses(responses);

                    result = processor is Stateflows.Activities.Engine.Processor activities &&
                        (eventHolder.Payload is BehaviorOutput || activities.HasBehaviorCalls(id))
                        ? await activities.ProcessLocalEventAsync(id, eventHolder, exceptions)
                        : await processor.ProcessEventAsync(id, eventHolder, exceptions);
                }
                finally
                {
                    var responseHolder = eventHolder.GetResponseHolder();
                    if (responseHolder != null)
                    {
                        responseHolder.SenderId = id;
                        responseHolder.SentAt = DateTime.Now;
                    }
                }
            }
            finally
            {
                Interceptor.AfterExecute(id, eventHolder);
            }

            return result;
        }
    }
}
