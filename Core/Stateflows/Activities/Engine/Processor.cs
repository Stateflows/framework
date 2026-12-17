using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Subscription;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Activities.Registration;
using Stateflows.Activities.Context.Classes;
using Stateflows.Activities.Streams;
using System.Collections.Concurrent;
using System.Threading;
using Stateflows.Common.Context;
using Stateflows.Common.Engine;
using Stateflows.Common.Utilities;

namespace Stateflows.Activities.Engine
{
    internal class Processor(
        ActivitiesRegister register,
        IEnumerable<IActivityEventHandler> eventHandlers,
        IStateflowsStorage storage,
        IStateflowsValueStorage valueStorage,
        IServiceProvider provider
    ) : IEventProcessor, IStateflowsProcessor, IActivityStreamAdmissionPolicy, IActivityStreamSessionProcessor
    {
        private readonly ConcurrentDictionary<BehaviorId, ActivitySession> activitySessions = new();
        private readonly ConcurrentDictionary<BehaviorId, SemaphoreSlim> sessionCreationGates = new();
        private readonly ConcurrentDictionary<(string TenantId, BehaviorId Id), LocalSession> localSessions = new();

        private sealed class LocalSession
        {
            public SemaphoreSlim Gate { get; } = new(1, 1);
            public Processor Processor { get; set; }
            public int Invocations { get; set; }
            public bool Retired { get; set; }
            public bool Persist { get; set; } = true;
            public TaskCompletionSource Drained { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        internal bool HasBehaviorCalls(BehaviorId id)
            => register.Activities.Values.Any(graph => graph.Name == id.Name &&
                graph.AllNodes.Values.Any(node => node.Type == NodeType.CallBehaviorAction));

        internal async Task<EventStatus> ProcessLocalEventAsync<TEvent>(
            BehaviorId id, EventHolder<TEvent> eventHolder, List<Exception> exceptions)
        {
            if (eventHolder.Payload is BehaviorOutput)
            {
                var result = await ProcessLocalEventCoreAsync(id, eventHolder, exceptions, null);
                if (result != EventStatus.Undelivered)
                    return result;

                await using var lockHandle = await provider.GetRequiredService<IStateflowsLock>().AquireLockAsync(id);
                if (LegacyExecutionScope.Current is { } scope)
                    scope.LockLost = lockHandle.LockLost;
                return await ContextExecution.RunAsync(storage, id, exceptions,
                    execution => ProcessLocalEventCoreAsync(id, eventHolder, exceptions, execution),
                    deduplicate: false);
            }

            return await ContextExecution.RunAsync(storage, id, exceptions,
                execution => ProcessLocalEventCoreAsync(id, eventHolder, exceptions, execution));
        }

        private async Task<EventStatus> ProcessLocalEventCoreAsync<TEvent>(
            BehaviorId id, EventHolder<TEvent> eventHolder, List<Exception> exceptions, ContextExecution execution)
        {
            var tenant = provider.GetRequiredService<ITenantAccessor>().CurrentTenantId;
            var key = (tenant, id);
            LocalSession local;
            while (true)
            {
                if (execution == null)
                {
                    if (!localSessions.TryGetValue(key, out local))
                        return EventStatus.Undelivered;
                }
                else
                    local = localSessions.GetOrAdd(key, _ => new LocalSession());
                await local.Gate.WaitAsync();
                try
                {
                    if (local.Retired)
                    {
                        if (execution == null)
                            return EventStatus.Undelivered;
                        continue;
                    }
                    local.Processor ??= new Processor(register, eventHandlers, storage, valueStorage, provider);
                    local.Invocations++;
                    break;
                }
                finally
                {
                    local.Gate.Release();
                }
            }
            var result = EventStatus.Failed;
            try
            {
                result = await local.Processor.ExecuteInActivitySessionAsync(id, eventHolder,
                    eventHolder.Payload is BehaviorOutput, exceptions);
            }
            finally
            {
                await local.Gate.WaitAsync();
                try
                {
                    if (result == EventStatus.Failed)
                        local.Persist = false;
                    --local.Invocations;
                    if (execution == null)
                    {
                        if (local.Invocations == 0)
                            local.Drained.TrySetResult();
                    }
                    else
                    {
                        if (local.Invocations != 0)
                        {
                            local.Gate.Release();
                            try { await local.Drained.Task; }
                            finally { await local.Gate.WaitAsync(); }
                        }
                        local.Retired = true;
                        localSessions.TryRemove(key, out _);
                        execution.Context = local.Processor.GetActivitySessionContext(id) ?? execution.Context;
                        await local.Processor.EndActivitySessionAsync(id, persist: false);
                    }
                }
                finally
                {
                    local.Gate.Release();
                }
            }
            return local.Persist ? result : EventStatus.Failed;
        }

        public string[] BehaviorTypes => [BehaviorType.Activity];

        public bool RequiresLock => true;

        public bool CanAdmitStream(BehaviorId id, StateflowsContext context)
            => CanAdmitStream(id, context, null);

        public bool CanAdmitStream(BehaviorId id, StateflowsContext context, EventHolder eventHolder)
        {
            if (eventHolder != null && !BehaviorVersionSelection.TrySelect(eventHolder.Headers, context.Version, out _))
                return false;
            if (activitySessions.TryGetValue(id, out var session) &&
                (!session.InitializationCompletion.Task.IsCompleted || session.Executor.Initialized))
                return eventHolder == null || BehaviorVersionSelection.TrySelect(eventHolder.Headers, session.Executor.Graph.Version, out _);

            var version = context.Version;
            if (eventHolder != null && !BehaviorVersionSelection.TrySelect(eventHolder.Headers, version, out version))
                return false;
            var key = version != 0 ? $"{id.Name}.{version}" : $"{id.Name}.current";
            return register.Activities.TryGetValue(key, out var graph) &&
                (context.Status == BehaviorStatus.Initialized || !graph.Initializers.Any());
        }

        public bool AcceptsInput(BehaviorId id, StateflowsContext context, TokensInputEvent input)
            => AcceptsInput(id, context, input, null);

        public bool AcceptsInput(BehaviorId id, StateflowsContext context, TokensInputEvent input, EventHolder eventHolder)
        {
            var version = context.Version;
            if (eventHolder != null && !BehaviorVersionSelection.TrySelect(eventHolder.Headers, version, out version))
                return false;
            var graph = activitySessions.TryGetValue(id, out var session) ? session.Executor.Graph
                : register.Activities.GetValueOrDefault(version != 0 ? $"{id.Name}.{version}" : $"{id.Name}.current");
            if (eventHolder != null && graph != null && !BehaviorVersionSelection.TrySelect(eventHolder.Headers, graph.Version, out _))
                return false;
            var endpointVersions = eventHolder == null ? null :
                EventHeaderValues.Get<int[]>(eventHolder.Headers, EventHeaderNames.EndpointDefinitionVersions);
            if (endpointVersions != null && graph != null && !endpointVersions.Contains(graph.Version))
                return false;
            return graph != null && graph.AcceptsInput(input.Tokens);
        }

        public Task<EventStatus> ProcessEventAsync<TEvent>(
            BehaviorId id,
            EventHolder<TEvent> eventHolder,
            List<Exception> exceptions)
        {
            if (EventHeaderValues.IsEnabled(eventHolder.Headers, EventHeaderNames.Stream) ||
                EventHeaderValues.IsEnabled(eventHolder.Headers, EventHeaderNames.Checkpoint))
            {
                return Task.FromResult(EventStatus.Rejected);
            }

            var streamedActivityExecution = EventHeaderValues.Get<StreamedActivityExecution>(
                eventHolder.Headers, EventHeaderNames.StreamedActivityExecution);
            var activitySessionExecution = EventHeaderValues.Get<ActivitySessionExecution>(
                eventHolder.Headers, EventHeaderNames.ActivitySessionExecution);
            if (streamedActivityExecution != null || activitySessionExecution != null)
            {
                if (streamedActivityExecution == null && !activitySessions.ContainsKey(id) &&
                    EventHeaderValues.IsEnabled(eventHolder.Headers, EventHeaderNames.NoImplicitInitialization))
                    return ProcessRegularEventAsync(id, eventHolder, exceptions);

                // Provenance classifies the source of the event, not its delivery: events delivered by the live stream
                // pump with a transactional source (live time events) run as transactional invocations.
                var streamed = streamedActivityExecution is { TransactionalSource: false };
                return ExecuteInActivitySessionAsync(id, eventHolder, streamed, exceptions);
            }

            if (eventHolder.Payload is ActivityCheckpoint)
                return Task.FromResult(EventStatus.Rejected);

            return ProcessRegularEventAsync(id, eventHolder, exceptions);
        }

        public async Task<EventStatus> ExecuteInActivitySessionAsync(
            BehaviorId id,
            EventHolder eventHolder,
            bool streamed,
            List<Exception> exceptions)
        {
            var (session, rejected) = await GetOrCreateSessionAsync(id, streamed, eventHolder);
            if (session == null)
                return rejected ? EventStatus.Rejected : streamed ? EventStatus.Failed : EventStatus.Undelivered;

            if (!BehaviorVersionSelection.TrySelect(eventHolder.Headers, session.Executor.Graph.Version, out _))
                return EventStatus.Rejected;

            using var inspection = session.Executor.BindInspection();
            if (eventHolder.BoxedPayload is TokensInputEvent input && !session.Executor.Graph.AcceptsInput(input.Tokens))
                return EventStatus.Rejected;

            if (streamed)
                session.BeginStreaming();
            var wasInitialized = session.Executor.Initialized;
            if (session.Executor.Initialized)
            {
                session.Context.IsStreamingExecution = streamed;
            }

            if (!streamed && EventHeaderValues.Get<BehaviorEmbedding>(
                    eventHolder.Headers, EventHeaderNames.BehaviorEmbedding) is { } embedding)
            {
                session.Context.Context.ContextOwnerId = embedding.OwnerId;
                session.Context.Context.ContextParentId = embedding.ParentId;
            }

            var exceptionCount = exceptions.Count;
            using var pendingTasks = new PendingTasksScope();
            using var executionTrigger = session.Context.Context.PushExecutionTriggerHolder(eventHolder);
            using var invocationProvenance = session.Context.BeginInvocationProvenance(streamed, trackTransactionalInvocation: true, callRoot: true);
            try
            {
                EventStatus result;
                try
                {
                    result = await ExecuteTypedSessionEventAsync(session, eventHolder, !streamed);
                }
                catch (ActivityCheckpointPauseException)
                {
                    result = EventStatus.Consumed;
                }
                catch (Exception exception) when (!streamed)
                {
                    exceptions.Add(exception);
                    result = EventStatus.Failed;
                }
                await pendingTasks.Tasks.DrainAsync();
                foreach (var exception in pendingTasks.Tasks.Exceptions)
                    exceptions.Add(exception);
                foreach (var exception in invocationProvenance.Exceptions)
                {
                    if (!exceptions.Any(existing => ReferenceEquals(existing, exception)))
                        exceptions.Add(exception);
                }

                var failed = result == EventStatus.Failed || exceptions.Count > exceptionCount;
                session.Context.Context.Status = session.Executor.BehaviorStatus;
                if (session.Context.Context.Status == BehaviorStatus.Initialized)
                    session.Context.Context.Version = session.Executor.Graph.Version;
                if (!streamed && !failed && result != EventStatus.Undelivered)
                    session.Context.Context.LastExecutedAt = DateTime.Now;
                if (LegacyExecutionScope.Current == null &&
                    (streamed || session.Context.IsStreamingBusyPeriod || (!failed && result != EventStatus.Undelivered)))
                    await storage.DehydrateAsync(session.Context.Context);
                if (session.Executor.Initialized)
                    session.InitializationCompletion.TrySetResult(true);
                else if (!wasInitialized && session.InitializationCompletion.TrySetResult(false))
                    await EndActivitySessionAsync(id, persist: false);
                if (failed)
                    return EventStatus.Failed;
                return result == EventStatus.Undelivered && streamed ? EventStatus.Failed : result;
            }
            catch
            {
                if (!wasInitialized && session.InitializationCompletion.TrySetResult(false))
                    await EndActivitySessionAsync(id, persist: false);
                throw;
            }
        }
        private async Task<(ActivitySession Session, bool Rejected)> GetOrCreateSessionAsync(BehaviorId id, bool streamed, EventHolder eventHolder = null)
        {
            if (activitySessions.TryGetValue(id, out var existing))
                return (existing, false);

            var gate = sessionCreationGates.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                if (activitySessions.TryGetValue(id, out existing))
                    return (existing, false);

                var storedContext = await storage.HydrateAsync(id);
                var stateflowsContext = StateflowsJsonConverter.Clone(storedContext);
                stateflowsContext.Stored = storedContext.Stored && !storedContext.ReceiptOnly;
                stateflowsContext.Deleted = storedContext.Deleted;
                var selectedVersion = stateflowsContext.Version;
                if (eventHolder != null && !BehaviorVersionSelection.TrySelect(eventHolder.Headers, selectedVersion, out selectedVersion))
                    return (null, true);
                var key = selectedVersion != 0
                    ? $"{id.Name}.{selectedVersion}"
                    : $"{id.Name}.current";
                if (!register.Activities.TryGetValue(key, out var graph))
                    return (null, eventHolder?.Headers.ContainsKey(EventHeaderNames.BehaviorVersion) == true);
                if (eventHolder?.BoxedPayload is TokensInputEvent input && !graph.AcceptsInput(input.Tokens))
                    return (null, true);

                var serviceScope = new StateflowsServiceScope(provider.CreateAsyncScope());
                try
                {
                    using var pendingTasks = new PendingTasksScope();
                    var executor = new Executor(register, graph, serviceScope.ServiceProvider) { SessionOwned = true };
                    using var inspection = executor.BindInspection();
                    var rootContext = new RootContext(stateflowsContext) { IsStreamingExecution = streamed };
                    await executor.HydrateAsync(rootContext);
                    var created = new ActivitySession(serviceScope, executor, rootContext, streamed);
                    executor.StreamedWorkHost = work => HostStreamedSessionWork(id, created, work);
                    activitySessions[id] = created;
                    return (created, false);
                }
                catch
                {
                    await serviceScope.DisposeAsync();
                    throw;
                }
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task<EventStatus> ExecuteTypedSessionEventAsync<TEvent>(ActivitySession session, EventHolder<TEvent> eventHolder, bool regular)
        {
            var id = session.Context.Context.Id;
            if (regular && await TryCancelAsync(id, eventHolder, EventStatus.Undelivered, session.Executor))
                return EventStatus.Cancelled;

            var result = await ExecuteBehaviorAsync(eventHolder, EventStatus.Undelivered, session.Executor);

            if (regular && await TryCancelAsync(id, eventHolder, result, session.Executor))
                result = EventStatus.Cancelled;

            return result;
        }

        private Task<EventStatus> ExecuteTypedSessionEventAsync(ActivitySession session, EventHolder eventHolder, bool regular)
        {
            var method = typeof(Processor).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                .SingleOrDefault(candidate =>
                    candidate.Name == nameof(ExecuteTypedSessionEventAsync) &&
                    candidate.IsGenericMethodDefinition)
                ?.MakeGenericMethod(eventHolder.PayloadType);
            if (method == null)
                throw new InvalidOperationException($"No Activity event executor exists for {eventHolder.PayloadType}.");

            return (Task<EventStatus>)method.Invoke(this, [session, eventHolder, regular])!;
        }

        public async Task EndActivitySessionAsync(BehaviorId id, bool persist = true)
        {
            if (activitySessions.TryRemove(id, out var session))
            {
                using var inspection = session.Executor.BindInspection();
                session.Context.EndStreamingBusyPeriod();
                if (persist)
                    await storage.DehydrateAsync(session.Context.Context);
                await session.Executor.DisposeAsync();
                await session.ServiceScope.DisposeAsync();
            }
        }

        private sealed class ActivitySession
        {
            private int streaming;
            public StateflowsServiceScope ServiceScope { get; }
            public Executor Executor { get; }
            public RootContext Context { get; }
            public TaskCompletionSource<bool> InitializationCompletion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public ActivitySession(StateflowsServiceScope serviceScope, Executor executor, RootContext context, bool streamed)
            {
                ServiceScope = serviceScope;
                Executor = executor;
                Context = context;
                if (streamed)
                    BeginStreaming();
                if (executor.Initialized)
                    InitializationCompletion.TrySetResult(true);
            }

            public void BeginStreaming()
            {
                if (Interlocked.Exchange(ref streaming, 1) == 0)
                    Context.BeginStreamingBusyPeriod();
            }
        }

        private readonly ConcurrentDictionary<BehaviorId, Func<Func<Task>, bool>> sessionWorkHosts = new();

        public void SetActivitySessionWorkHost(BehaviorId id, Func<Func<Task>, bool> host)
        {
            if (host == null)
                sessionWorkHosts.TryRemove(id, out _);
            else
                sessionWorkHosts[id] = host;
        }

        /// <summary>
        /// Hands a firing that a transactional invocation routed into streamed (mixed) work to the runtime, so the
        /// transactional invocation closes without awaiting it. The work runs with streamed provenance and its own
        /// pending-task ownership; the live marking is dehydrated to the runtime after it completes.
        /// </summary>
        private bool HostStreamedSessionWork(BehaviorId id, ActivitySession session, Func<Task> work)
        {
            if (!sessionWorkHosts.TryGetValue(id, out var host) ||
                !activitySessions.TryGetValue(id, out var current) ||
                !ReferenceEquals(current, session))
                return false;

            return host(async () =>
            {
                using var inspection = session.Executor.BindInspection();
                using var observation = BehaviorObservation.Enter(id, session.ServiceScope.ServiceProvider, session.Context.Context);
                using var pendingTasks = new PendingTasksScope();
                using var invocationProvenance = session.Context.BeginInvocationProvenance(streamed: true, callRoot: true);
                session.Context.IsStreamingExecution = true;
                var exceptions = new List<Exception>();
                try
                {
                    await work();
                }
                catch (ActivityCheckpointPauseException)
                {
                }
                catch (Exception exception)
                {
                    exceptions.Add(exception);
                }
                await pendingTasks.Tasks.DrainAsync();
                exceptions.AddRange(pendingTasks.Tasks.Exceptions);
                if (activitySessions.TryGetValue(id, out current) && ReferenceEquals(current, session))
                {
                    session.Context.Context.Status = session.Executor.BehaviorStatus;
                    await storage.DehydrateAsync(session.Context.Context);
                }
                if (exceptions.Count > 0)
                    throw new AggregateException(exceptions);
            });
        }

        public Task<TimeEvent[]> GetActivitySessionTimeEventsAsync(BehaviorId id)
            => Task.FromResult(activitySessions.TryGetValue(id, out var session)
                ? session.Context.Context.PendingTimeEvents.Values.ToArray()
                : []);

        public StateflowsContext? GetActivitySessionContext(BehaviorId id)
            => activitySessions.TryGetValue(id, out var session) ? session.Context.Context : null;

        public BehaviorInfo? GetActivitySessionDefinitionInfo(BehaviorId id)
            => activitySessions.TryGetValue(id, out var session)
                ? new BehaviorInfo
                {
                    Id = id,
                    DefinitionVersion = session.Executor.Graph.Version,
                    BehaviorStatus = session.Executor.BehaviorStatus
                }
                : null;

        public async Task<bool?> WaitForActivitySessionInitializationAsync(BehaviorId id)
        {
            if (!activitySessions.TryGetValue(id, out var session))
                return null;

            return await session.InitializationCompletion.Task;
        }

        public bool IsCurrentActivityInvocationStreamed(BehaviorId id)
            => activitySessions.TryGetValue(id, out var session) &&
                (session.Context.IsStreamingExecution || session.Context.IsCurrentInvocationStreamed);

        public async Task RequestActivitySessionCheckpointPauseAsync(BehaviorId id)
        {
            if (activitySessions.TryGetValue(id, out var session))
                await session.Executor.RequestCheckpointPauseAsync();
        }

        public async Task<bool> ResumeCheckpointedActivityAsync(BehaviorId id)
        {
            using var pendingTasks = new PendingTasksScope();
            var (session, _) = await GetOrCreateSessionAsync(id, streamed: false);
            if (session == null)
                return false;
            using var inspection = session.Executor.BindInspection();
            if (!session.Context.HasReadyFirings)
            {
                await EndActivitySessionAsync(id, persist: false);
                return false;
            }

            using var provenance = session.Context.BeginInvocationProvenance(streamed: true, callRoot: true);
            try
            {
                await session.Executor.ResumeReadyFiringsAsync();
                await pendingTasks.Tasks.DrainAsync();
                foreach (var exception in pendingTasks.Tasks.Exceptions)
                    session.Context.Context.ExecutionExceptions.Enqueue(exception);
                session.Context.Context.Status = session.Executor.BehaviorStatus;
                await storage.DehydrateAsync(session.Context.Context);
                return true;
            }
            catch
            {
                await EndActivitySessionAsync(id, persist: false);
                throw;
            }
        }

        private Task<EventStatus> TryHandleEventAsync<TEvent>(EventContext<TEvent> context)
        {
            var eventHandler = eventHandlers.FirstOrDefault(h =>
                h.EventType.IsGenericType && (context.Event?.GetType().IsGenericType ?? false)
                    ? context.Event.GetType().GetGenericTypeDefinition() == h.EventType
                    : h.EventType.IsInstanceOfType(context.Event)
            );

            return eventHandler != null
                ? eventHandler.TryHandleEventAsync(context)
                : Task.FromResult(EventStatus.NotConsumed);
        }

        private Task<EventStatus> ProcessRegularEventAsync<TEvent>(BehaviorId id, EventHolder<TEvent> eventHolder, List<Exception> exceptions)
        {
            var streamedExecution = EventHeaderValues.Get<StreamedActivityExecution>(
                eventHolder.Headers, EventHeaderNames.StreamedActivityExecution) != null;
            return ContextExecution.RunAsync(storage, id, exceptions, async execution =>
        {
            var result = EventStatus.Undelivered;

            await using var serviceScope = new StateflowsServiceScope(provider.CreateAsyncScope());
            var serviceProvider = serviceScope.ServiceProvider;

            if (!BehaviorVersionSelection.TrySelect(eventHolder.Headers, execution.Context.Version, out var selectedVersion))
            {
                execution.Persist = false;
                return EventStatus.Rejected;
            }

            var forcedReset = EventHeaderValues.IsEnabled(eventHolder.Headers, EventHeaderNames.ForcedReset);
            if (forcedReset && !eventHolder.Headers.ContainsKey(EventHeaderNames.BehaviorVersion))
                selectedVersion = 0;
            var originalContext = execution.Context;
            var stateflowsContext = forcedReset
                ? new StateflowsContext(id)
                : execution.Context;
            execution.Context = stateflowsContext;

            stateflowsContext.ExecutionTriggerHolder = eventHolder;

            var key = selectedVersion != 0
                ? $"{id.Name}.{selectedVersion}"
                : $"{id.Name}.current";

            if (!register.Activities.TryGetValue(key, out var graph))
            {
                execution.Persist = false;
                return eventHolder.Headers.ContainsKey(EventHeaderNames.BehaviorVersion) ? EventStatus.Rejected : result;
            }

            if (forcedReset)
            {
                await OwnedBehaviorReset.ResetAsync(originalContext, serviceProvider, ResetMode.Full);
                await StateflowsSubscriber.ResetPublisherStateAfterCommitAsync(stateflowsContext, serviceProvider);
            }

            var embedding = EventHeaderValues.Get<BehaviorEmbedding>(eventHolder.Headers, EventHeaderNames.BehaviorEmbedding);
            if (embedding != null)
            {
                stateflowsContext.ContextOwnerId = embedding.OwnerId;
                stateflowsContext.ContextParentId = embedding.ParentId;
            }

            await using var executor = new Executor(register, graph, serviceProvider);
            using var inspection = executor.BindInspection();

            var context = new RootContext(stateflowsContext);

            await executor.HydrateAsync(context);
            context.IsStreamingExecution = streamedExecution;
            if (streamedExecution)
            {
                context.RecolorMarkingAsStreamed();
            }
            try
            {
                result = await TryCancelAsync(id, eventHolder, result, executor)
                    ? EventStatus.Cancelled
                    : await ExecuteBehaviorAsync(eventHolder, result, executor);

                if (await TryCancelAsync(id, eventHolder, result, executor))
                {
                    result = EventStatus.Cancelled;
                }
            }
            finally
            {
                stateflowsContext.Status = executor.BehaviorStatus;

                if (stateflowsContext.Status == BehaviorStatus.Initialized)
                {
                    stateflowsContext.Version = graph.Version;
                }

                exceptions.AddRange(context.Exceptions);

                stateflowsContext = (await executor.DehydrateAsync()).Context;

                execution.Context = stateflowsContext;
            }

            return result;
        }, streamedExecution);
        }

        public Task CancelProcessingAsync(BehaviorId id)
        {
            lock (Common.Context.Classes.BaseContext.Instances)
            {
                if (Common.Context.Classes.BaseContext.Instances.TryGetValue(id, out var contextList))
                {
                    var tenantAccessor = provider.GetRequiredService<ITenantAccessor>();
                    foreach (var context in contextList.Where(context => context.BelongsTo(tenantAccessor)))
                    {
                        context.CancellationTokenSource.Cancel();
                    }
                }
            }

            return Task.CompletedTask;
        }

        private async Task<bool> TryCancelAsync<TEvent>(BehaviorId id, EventHolder<TEvent> eventHolder, EventStatus result, Executor executor)
        {
            if (eventHolder.Payload is Finalize)
            {
                return false;
            }

            var forceFinalize = await valueStorage.GetOrDefaultAsync(id, CommonValues.ForceFinalizeKey, false);
            if (forceFinalize)
            {
                await valueStorage.RemoveAsync(id, CommonValues.ForceFinalizeKey);

                try
                {
                    var finalize = new Finalize().ToEventHolder();
                    executor.Context.SetEvent(finalize);
                    _ = await executor.CancelAsync();
                }
                finally
                {
                    executor.Context.ClearEvent();
                }

                return true;
            }

            return false;
        }

        Task<EventStatus> IStateflowsProcessor.ExecuteBehaviorAsync<TEvent>(EventHolder<TEvent> eventHolder, EventStatus result, IStateflowsExecutor stateflowsExecutor)
            => ExecuteBehaviorAsync(eventHolder, result, stateflowsExecutor as Executor);

        private async Task<EventStatus> ExecuteBehaviorAsync<TEvent>(
            EventHolder<TEvent> eventHolder,
            EventStatus result,
            Executor executor
        )
        {
            using var executionScope = executor.Context.BeginEventExecution();
            executor.Context.SetEvent(eventHolder);
            var caller = EventHeaderValues.Get<BehaviorCall>(eventHolder.Headers, BehaviorCall.HeaderName);
            var callerAcquired = false;
            var keepCaller = false;
            var streamedExecution = EventHeaderValues.Get<StreamedActivityExecution>(
                eventHolder.Headers, EventHeaderNames.StreamedActivityExecution) != null;
            try
            {
                var eventContext = new EventContext<TEvent>(executor.Context, executor.NodeScope);

                var status = await executor.Inspector.ProcessEventAsync(eventContext, async () =>
                {
                    var inputConsumedDuringInitialization = false;
                    var noImplicitInitialization = EventHeaderValues.IsEnabled(
                        eventHolder.Headers, EventHeaderNames.NoImplicitInitialization);

                    if (eventHolder.Payload is TokensInputEvent inputEvent && !executor.Graph.AcceptsInput(inputEvent.Tokens))
                        return EventStatus.Rejected;

                    if (caller != null)
                    {
                        if (executor.Context.Finalized)
                            return EventStatus.Rejected;
                        if (!executor.Context.TrySetCaller(caller))
                            return EventStatus.Rejected;
                        callerAcquired = true;
                    }

                    if (!executor.Initialized && !noImplicitInitialization)
                    {
                        Func<Task> onInitialized = null;
                        if (activitySessions.TryGetValue(executor.Context.Id, out var activitySession))
                        {
                            onInitialized = async () =>
                            {
                                activitySession.InitializationCompletion.TrySetResult(true);
                                if (streamedExecution)
                                    await storage.DehydrateAsync(executor.Context.Context);
                            };
                        }
                        else if (streamedExecution)
                        {
                            onInitialized = () => storage.DehydrateAsync(executor.Context.Context);
                        }
                        result = await executor.InitializeAsync(
                            eventHolder,
                            eventHolder.Payload is TokensInputEvent tokensEvent
                                ? tokensEvent.Tokens
                                : null,
                            onInitialized
                        );
                        inputConsumedDuringInitialization =
                            eventHolder.Payload is TokensInputEvent && result == EventStatus.Consumed;
                    }

                    if (result != EventStatus.Initialized && !inputConsumedDuringInitialization)
                    {
                        var handlingResult = await TryHandleEventAsync(eventContext);

                        if (executor.Initialized)
                        {
                            if (
                                handlingResult != EventStatus.Consumed &&
                                handlingResult != EventStatus.Rejected &&
                                handlingResult != EventStatus.NotInitialized
                            )
                            {
                                result = await executor.ProcessAsync(eventHolder);
                            }
                            else
                            {
                                result = handlingResult;
                            }
                        }
                        else
                        {
                            result = result == EventStatus.NotInitialized
                                ? EventStatus.NotInitialized
                                : noImplicitInitialization
                                    ? handlingResult
                                    : EventStatus.Rejected;
                        }
                    }

                    return result == EventStatus.Undelivered ? EventStatus.Failed : result;
                });
                keepCaller = status is EventStatus.Consumed or EventStatus.Initialized;
                return status;
            }
            catch (ActivityCheckpointPauseException)
            {
                keepCaller = true;
                throw;
            }
            finally
            {
                if (callerAcquired && !keepCaller)
                    executor.Context.ClearCaller(caller);
                executor.Context.ClearEvent();
            }
        }
    }
}
