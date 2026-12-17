using System;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Classes;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Models;
using Stateflows.Common.Utilities;
using Stateflows.StateMachines.Models;
using Stateflows.StateMachines.Context;
using Stateflows.StateMachines.Extensions;
using Stateflows.StateMachines.Registration;
using Stateflows.StateMachines.Context.Classes;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Inspection.Classes;
using Stateflows.StateMachines.Interfaces;
using Stateflows.StateMachines.Exceptions;

namespace Stateflows.StateMachines.Engine
{
    internal sealed class Executor : IAsyncDisposable, IStateflowsExecutor
    {
        public readonly Graph Graph;

        public bool StateHasChanged { get; set; }

        public readonly StateMachinesRegister Register;

        public IServiceProvider ServiceProvider => ScopesStack.Peek().ServiceProvider;
        
        private readonly Stack<StateflowsServiceScope> ScopesStack = new();
        private readonly PendingTasks pendingTasks = PendingTasksScope.RequireCurrent();
        
        public void AddPendingTask(Task task)
        {
            pendingTasks.Add(task);
        }

        private EventStatus EventStatus;
        private bool IsEventStatusOverriden;
        private readonly IStateflowsEventFilter eventFilter;
        private readonly IStateflowsValueStorage valueStorage;
        public Executor(StateMachinesRegister register, Graph graph, IServiceProvider serviceProvider, StateflowsContext stateflowsContext, EventHolder @event)
        {
            Register = register;
            ScopesStack.Push(new StateflowsServiceScope(serviceProvider.CreateAsyncScope()));
            Graph = graph;
            Context = new RootContext(stateflowsContext, this, @event);
            
            var logger = serviceProvider.GetRequiredService<ILogger<Executor>>();
            Inspector = new Inspector(this, logger);
            StateMachinesContextHolder.Inspection.Value = new StateMachineInspection(this, Inspector);

            eventFilter = serviceProvider.GetRequiredService<IStateflowsEventFilter>();
            
            valueStorage = serviceProvider.GetRequiredService<IStateflowsValueStorage>();
        }

        public async ValueTask DisposeAsync()
        {
            while (ScopesStack.Any())
            {
                await EndScopeAsync();
            }
        }

        public void BeginScope()
        {
            ScopesStack.Push(new StateflowsServiceScope(ServiceProvider.CreateAsyncScope()));
        }

        public async Task EndScopeAsync()
        {
            var scope = ScopesStack.Pop();
            await scope.DisposeAsync();
        }

        public async Task RunInScopeAsync(Func<Task> handler)
        {
            BeginScope();
            try
            {
                await handler();
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        public async Task<T> RunInScopeAsync<T>(Func<Task<T>> handler)
        {
            BeginScope();
            try
            {
                return await handler();
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        public readonly RootContext Context;

        public readonly Inspector Inspector;

        private (Vertex Vertex, string Trigger, Logic<StateMachinePredicateAsync> Guards)[] GetDeferrals()
            => VerticesTree.GetAllNodes_FromTheTop().SelectMany(node => node.Value.Deferrals
                .Select(rule => (node.Value, rule.Key, rule.Value))).ToArray();

        public Tree<Vertex> VerticesTree { get; private set; } = null;

        private void RebuildVerticesTree()
        {
            VerticesTree = Context.StatesTree.Translate(
                vertexName => Graph.AllVertices[vertexName],
                vertexName => Graph.AllVertices.ContainsKey(vertexName)
            );
        }

        public IReadOnlyTree<string> GetStatesTree()
            => VerticesTree.Translate(vertex => vertex.Name);

        public async Task HydrateAsync()
        {
            RebuildVerticesTree();

            var context = new StateMachineActionContext(Context);

            await Inspector.BuildAsync(context);
        }

        public void Dehydrate()
        { }

        public bool Initialized
            => VerticesTree.HasValue || Context.Finalized;

        private bool Finalized
            => VerticesTree.Value?.Type == VertexType.FinalState || Context.Finalized;

        public BehaviorStatus BehaviorStatus =>
            (Initialized, Finalized) switch
            {
                (false, false) => BehaviorStatus.NotInitialized,
                (true, false) => BehaviorStatus.Initialized,
                (true, true) => BehaviorStatus.Finalized,
                _ => BehaviorStatus.NotInitialized
            };

        [DebuggerHidden]
        public async Task<EventStatus> InitializeAsync<TEvent>(EventHolder<TEvent> eventHolder, bool noImplicitInitialization)
        {
            Debug.Assert(Context != null, $"Context is unavailable. Is state machine '{Graph.Name}' hydrated?");

            if (!Initialized)
            {
                var result = await DoInitializeStateMachineAsync(eventHolder, noImplicitInitialization);

                if (
                    result == InitializationStatus.InitializedImplicitly ||
                    result == InitializationStatus.InitializedExplicitly
                )
                {
                    await DoInitializeCascadeAsync(Graph.InitialVertex);

                    await DoCompletionAsync();

                    if (result == InitializationStatus.InitializedExplicitly)
                    {
                        return EventStatus.Initialized;
                    }
                    else
                    {
                        if (eventHolder.Payload is Initialize)
                        {
                            return EventStatus.Initialized;
                        }
                        else
                        {
                            return EventStatus.Consumed;
                        }
                    }
                }
                else
                {
                    return result == InitializationStatus.NoSuitableInitializer
                        ? EventStatus.Rejected
                        : EventStatus.NotInitialized;
                }
            }

            return EventStatus.NotInitialized;
        }

        [DebuggerHidden]
        public async Task<bool> ExitAsync()
        {
            Debug.Assert(Context != null, $"Context is unavailable. Is state machine '{Graph.Name}' hydrated?");

            if (!Initialized) return false;
            
            if (Finalized) return false;
            
            foreach (var vertex in VerticesTree.GetAllNodes_ChildrenFirst().Select(node => node.Value))
            {
                await DoExitAsync(vertex);
            }

            await DoFinalizeStateMachineAsync();

            Context.StatesTree.Root = null;
            Context.Finalized = true;
            StateHasChanged = true;

            return true;
        }

        [DebuggerHidden]
        public void Reset(ResetMode resetMode)
        {
            Debug.Assert(Context != null, $"Context is unavailable. Is state machine '{Graph.Name}' hydrated?");

            if (Initialized)
            {
                Context.Context.Values.Clear();
                lock (Context.Context.GlobalValues)
                    Context.Context.GlobalValues.Clear();
                Context.StatesTree.Root = null;
                RebuildVerticesTree();

                if (resetMode != ResetMode.KeepVersionAndSubscriptions) // KeepSubscriptions || Full
                {
                    Context.Context.Version = 0;

                    if (resetMode != ResetMode.KeepSubscriptions) // Full
                    {
                        Context.Context.Deleted = true;
                    }
                }
                
                StateHasChanged = true;
            }
        }

        [DebuggerHidden]
        private async Task DoInitializeCascadeAsync(Vertex vertex, bool omitRoot = false)
        {
            if (!Context.StatesTree.Contains(vertex.Identifier))
            {
                if (!omitRoot)
                {
                    await DoEntryAsync(vertex);
                }

                Context.StatesTree.AddTo(vertex.Identifier, vertex?.ParentRegion?.ParentVertex?.Identifier);

                StateHasChanged = true;

                if (vertex.Regions.Any() && !omitRoot)
                {
                    await DoInitializeStateAsync(vertex);
                }
            }

            var regionInitializationTasks = vertex
                .Regions
                .Where(region => VerticesTree.GetAllNodes_ParentsFirst().All(v => v.Value.ParentRegion != region))
                .Where(region => region.InitialVertex != null)
                .Select(region => DoInitializeCascadeAsync(region.InitialVertex))
                .ToArray()
            ;

            foreach (var task in regionInitializationTasks)
            {
                await task;
            }

            Context.StatesTree.Sort((v1, v2) =>
            {
                var region1 = Graph.AllVertices[v1]?.ParentRegion;
                var index1 = region1?.ParentVertex.Regions.IndexOf(region1) ?? -1;
                var region2 = Graph.AllVertices[v2]?.ParentRegion;
                var index2 = region2?.ParentVertex.Regions.IndexOf(region2) ?? -1;

                if (index1 < index2)
                {
                    return -1;
                }
                else
                {
                    return index1 > index2 ? 1 : 0;
                }
            });
        }

        public IEnumerable<string> GetExpectedEventNames()
            => GetExpectedEvents()
                .Where(type => !typeof(SystemEvent).IsAssignableFrom(type))
                .Where(type => !typeof(Exception).IsAssignableFrom(type))
                .Where(type => !typeof(Payload).IsAssignableFrom(type))
                .Select(type => type.GetEventName())
                .Concat(BehaviorStatus == BehaviorStatus.Initialized
                    ? VerticesTree.GetAllNodes_FromTheTop().SelectMany(node => node.Value.Edges.Values)
                        .Where(edge => edge.PayloadNames != null).SelectMany(edge => edge.PayloadNames!)
                    : [])
                .Concat(BehaviorStatus == BehaviorStatus.Initialized
                    ? VerticesTree.GetAllNodes_FromTheTop().SelectMany(node => node.Value.BehaviorPayloads)
                    : [])
                .Concat(BehaviorStatus == BehaviorStatus.NotInitialized
                    ? Graph.PayloadInitializerDeclarations.Values.SelectMany(declaration => declaration.Names)
                    : [])
                .Distinct()
                .ToArray();

        private IEnumerable<Type> GetExpectedEvents()
        {
            var currentStack = VerticesTree.GetAllNodes_FromTheTop().Select(node => node.Value).ToArray();

            return BehaviorStatus switch
                {
                    BehaviorStatus.Initialized => currentStack
                        .SelectMany(vertex => vertex.Edges.Values)
                        .SelectMany(edge => edge.ActualTriggerTypes)
                        .Distinct()
                        .ToArray(),
                    
                    BehaviorStatus.NotInitialized => Graph.Initializers.Any()
                        ? Graph.InitializerTypes.SelectMany(Graph.StateflowsBuilder.TypeMapper.GetMappedTypes).Distinct().ToArray()
                        : [ typeof(Initialize) ],
                    
                    _ => []
                };
        }

        [DebuggerHidden]
        public async Task<EventStatus> ProcessAsync<TEvent>(EventHolder<TEvent> eventHolder)
        {
            var result = EventStatus.Rejected;

            if (Initialized)
            {
                result = await DoProcessAsync(eventHolder);
            }

            if (IsEventStatusOverriden)
            {
                result = EventStatus;
            }

            return result;
        }

        [DebuggerHidden]
        private async Task<bool> TryDeferEventAsync((Vertex Vertex, string Trigger, Logic<StateMachinePredicateAsync> Guards)[] deferrals, EventHolder eventHolder, bool isReevaluation = false)
        {
            Context.SetEvent(eventHolder);
            try
            {
                var matchingDeferrals = deferrals.Where(deferral => deferral.Trigger == eventHolder.Name);
                foreach (var deferral in matchingDeferrals)
                {
                    var context = new DeferralObservationContext(Context, deferral.Vertex, eventHolder, isReevaluation);
                    if (await DoDeferralGuardAsync(context, deferral.Guards))
                    {
                        if (!isReevaluation)
                        {
                            await Inspector.OnEventDeferredAsync(context, () =>
                            {
                                Context.DeferredEvents.Add(eventHolder);
                                return Task.CompletedTask;
                            });
                        }
                        return true;
                    }
                }
                return false;
            }
            finally
            {
                Context.ClearEvent();
            }
        }

        private async Task<bool> DoDeferralGuardAsync(DeferralObservationContext context, Logic<StateMachinePredicateAsync> guards)
        {
            try
            {
                BeginScope();
                return await Inspector.OnDeferralGuardAsync(context, () => guards.IterateOverAsync(Context));
            }
            catch (Exception exception)
            {
                StateHasChanged = false;
                await Inspector.OnDeferralGuardExceptionAsync(context, exception);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        [DebuggerHidden]
        private async Task DispatchNextDeferredEvent()
        {
            var deferrals = GetDeferrals();
            foreach (var eventHolder in Context.DeferredEvents)
            {
                if (await TryDeferEventAsync(deferrals, eventHolder, isReevaluation: true))
                {
                    continue;
                }
                
                Context.DeferredEvents.Remove(eventHolder);

                Context.SetEvent(eventHolder);

                RebuildVerticesTree();

                await eventHolder.ExecuteAsync(this);

                Context.ClearEvent();

                break;
            }
        }

        [DebuggerHidden]
        Task<EventStatus> IStateflowsExecutor.DoProcessAsync<TEvent>(EventHolder<TEvent> eventHolder)
            => DoProcessAsync(eventHolder);

        [DebuggerHidden]
        private async Task<EventStatus> DoProcessAsync<TEvent>(EventHolder<TEvent> eventHolder)
        {
            Debug.Assert(Context != null, $"Context is not available. Is state machine '{Graph.Name}' hydrated?");

            // if (Context.Context.StateflowsValues != null)
            // {
            //     await SaveValuesAsync();
            // // }
            //
            // await LoadValuesAsync();
            
            await SaveLoadValuesAsync();
            
            var currentStack = VerticesTree.GetAllNodes_FromTheTop().Select(node => node.Value).ToArray();

            var deferred = true;

            var result = EventStatus.NotConsumed;

            var deferrals = GetDeferrals();
            if (!await TryDeferEventAsync(deferrals, eventHolder))
            {
                deferred = false;

                var activatedEdges = new List<TransitionRoute>();
                TransitionRoute lastActivatedEdge = null;

                foreach (var vertex in currentStack)
                {
                    if (
                        (vertex.BehaviorEventTypes.Contains(eventHolder.PayloadType) ||
                         vertex.BehaviorPayloads.Contains(eventHolder.Name)) &&
                        !EventHeaderValues.IsEnabled(eventHolder.Headers, EventHeaderNames.NoForwarding)
                    )
                    {
                        var locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
                        var behaviorId = vertex.GetBehaviorId(Context.Id);
                        {
                            var headers = eventHolder.Headers.ToDictionary();
                            headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding
                            {
                                OwnerId = Context.Context.ContextOwnerId ?? Context.Context.Id,
                                ParentId = Context.Context.Id,
                            };
                            var delivery = eventHolder.Payload.ToTypedEventHolder();
                            delivery.Headers[EventHeaderNames.EventId] = eventHolder.Id;
                            delivery.Headers = headers;
                            await Inspector.OnHostedBehaviorEventForwardAsync(
                                new HostedBehaviorObservationContext(Context, vertex, behaviorId, delivery), () =>
                                {
                                    if (!locator.TryLocateBehavior(behaviorId, out var behavior))
                                        throw new StateDefinitionException(vertex.Name,
                                            $"Embedded {vertex.BehaviorType} '{vertex.BehaviorName}' not found", Graph.Class);
                                    Common.Engine.BehaviorObservation.Dispatch(behaviorId, delivery,
                                        () => _ = delivery.SendAsync(behavior, headers));
                                    return Task.CompletedTask;
                                });

                            return EventStatus.Forwarded;
                        }
                    }
                    
                    var edges = vertex.OrderedEdges
                        .SelectMany(edge => edge.GetRoutes())
                        .ToArray();

                    if (vertex.Type == VertexType.Fork)
                    {
                        activatedEdges.AddRange(edges);
                    }
                    else
                    {
                        foreach (var edge in edges)
                        {
                            if (!eventHolder.Triggers(edge.TriggerEdge) ||
                                (
                                    lastActivatedEdge != null &&
                                    !edge.Source.IsOrthogonalTo(lastActivatedEdge.Source)
                                ) ||
                                !await DoRouteGuardAsync<TEvent>(edge)
                            )
                            {
                                continue;
                            }
                            activatedEdges.Add(edge);

                            lastActivatedEdge = edge;
                        }
                    }
                }

                var joins = new Dictionary<Vertex, List<TransitionRoute>>();
                foreach (var edge in activatedEdges)
                {
                    if (
                        !Context.StatesTree.Contains(edge.Source.Identifier) &&
                        edge.Source.Type != VertexType.Fork
                    )
                    {
                        continue;
                    }
                    
                    if (edge.Target?.Type == VertexType.Join)
                    {
                        if (!joins.TryGetValue(edge.Target, out var edges))
                        {
                            edges = new List<TransitionRoute>();
                            joins[edge.Target] = edges;
                        }
                        
                        edges.Add(edge);
                    
                        if (edges.Count == edge.Target.IncomingEdges.Count())
                        {
                            // complete join
                    
                            await DoJoinAsync(edges, edge.Target);
                            
                            result = EventStatus.Consumed;
                        }
                    }
                    else
                    {
                        Context.AddExecutionStep(
                            edge.SourceName,
                            edge.TargetName == string.Empty
                                ? null
                                : edge.TargetName,
                            eventHolder.Payload
                        );

                        var regionsToOmit = edge.Source.Type == VertexType.Fork
                            ? edge.Source.Edges.Values.SelectMany(e => e.Target.GetParentRegions()).ToArray()
                            : [];

                        await DoConsumeAsync<TEvent>(edge, regionsToOmit);
                        
                        result = EventStatus.Consumed;
                    }
                }

                // await valueStorage.SaveAsync(Context.Context.ContextOwnerId ?? Context.Context.Id, Context.Context.StateflowsValues);
                
                if (result == EventStatus.Consumed)
                {
                    await DoCompletionAsync();
                }
            }

            if (deferred)
            {
                return EventStatus.Deferred;
            }
            
            if (EventHeaderValues.Get<TransitionGuardDelegation>(
                    Context.EventHolder.Headers, EventHeaderNames.TransitionGuardDelegation) != null)
            {
                return EventStatus.Forwarded;
            }
            
            RebuildVerticesTree();

            await DispatchNextDeferredEvent();

            return result;
        }

        private async Task LoadValuesAsync()
        {
            // Context.Context.StateflowsValues = (await valueStorage.LoadAsync(Context.Context.ContextOwnerId ?? Context.Context.Id)).ToDictionary();
        }

        private async Task SaveValuesAsync()
        {
            // await valueStorage.SaveAsync(Context.Context.ContextOwnerId ?? Context.Context.Id, Context.Context.StateflowsValues);
        }

        private async Task SaveLoadValuesAsync()
        {
            await SaveValuesAsync();
            await LoadValuesAsync();
        }

        [DebuggerHidden]
        private async Task<bool> DoRouteGuardAsync<TEvent>(TransitionRoute route)
        {
            if (!await DoGuardAsync<TEvent>(route.TriggerEdge, route, 0)) return false;
            for (var index = 1; index < route.Segments.Count; index++)
            {
                Context.SetEvent(new Completion().ToEventHolder());
                try
                {
                    if (!await DoGuardAsync<Completion>(route.Segments[index], route, index)) return false;
                }
                finally { Context.ClearEvent(); }
            }
            return true;
        }

        private async Task DoRouteEffectAsync<TEvent>(TransitionRoute route)
        {
            await DoEffectAsync<TEvent>(route.TriggerEdge, route, 0);
            for (var index = 1; index < route.Segments.Count; index++)
            {
                Context.SetEvent(new Completion().ToEventHolder());
                try { await DoEffectAsync<Completion>(route.Segments[index], route, index); }
                finally { Context.ClearEvent(); }
            }
        }

        private async Task<bool> DoGuardAsync<TEvent>(Edge edge, TransitionRoute? route = null, int routeIndex = 0)
        {
            GuardContext<TEvent> context = null;
            try
            {
                BeginScope();

                context = new GuardContext<TEvent>(Context, edge, route, routeIndex);

                var result = await Inspector.OnTransitionGuardAsync(context, () => edge.Guards.IterateOverAsync(Context));
                
                return result;
            }
            catch (Exception e)
            {
                StateHasChanged = false; // exception, rolling back
                await Inspector.OnTransitionGuardExceptionAsync(context, e);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        [DebuggerHidden]
        private async Task DoEffectAsync<TEvent>(Edge edge, TransitionRoute? route = null, int routeIndex = 0)
        {
            TransitionContext<TEvent> context = null;
            try
            {
                BeginScope();

                context = new TransitionContext<TEvent>(Context, edge, route, routeIndex);

                await Inspector.OnTransitionEffectAsync(context, () => edge.Effects.IterateOverAsync(Context));
            }
            catch (Exception e)
            {
                StateHasChanged = false; // exception, rolling back
                await Inspector.OnTransitionEffectExceptionAsync(context, e);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        [DebuggerHidden]
        private async Task<InitializationStatus> DoInitializeStateMachineAsync(EventHolder eventHolder, bool noImplicitInitialization)
        {
            InitializationStatus result = InitializationStatus.NotInitialized;

            var initializer = Graph.Initializers.TryGetValue(eventHolder.Name, out var graphInitializer)
                ? graphInitializer
                : noImplicitInitialization
                    ? null
                    : Graph.DefaultInitializer;

            if (initializer != null)
            {
                BeginScope();
                
                var context = new StateMachineInitializationContext(Context);
                
                try
                {
                    result = await Inspector.OnStateMachineInitializeAsync(
                        context,
                        initializer == Graph.DefaultInitializer && eventHolder.Name != Event<Initialize>.Name,
                        () => initializer.IterateOverAsync(Context))
                        ? initializer == Graph.DefaultInitializer
                            ? InitializationStatus.InitializedImplicitly
                            : InitializationStatus.InitializedExplicitly
                        : InitializationStatus.NotInitialized;
                    
                }
                catch (Exception e)
                {
                    StateHasChanged = false; // exception, rolling back
                    Trace.WriteLine($"⦗→s⦘ State Machine '{Context.Id.Name}:{Context.Id.Instance}': exception '{e.GetType().FullName}' thrown with message '{e.Message}'");
                    StateHasChanged = false;
                    await Inspector.OnStateMachineInitializationExceptionAsync(context, e);
                    throw;
                }
                finally
                {
                    await EndScopeAsync();
                }
            }
            else
            {
                result = Graph.Initializers.Any()
                    ? InitializationStatus.NoSuitableInitializer
                    : noImplicitInitialization
                        ? InitializationStatus.NotInitialized
                        : InitializationStatus.InitializedImplicitly;

                if (!noImplicitInitialization)
                {
                    var context = new StateMachineInitializationContext(Context);
                    var implicitInitialization = eventHolder.Name != Event<Initialize>.Name;
                    await Inspector.OnStateMachineInitializeAsync(context, implicitInitialization,
                        () => Task.FromResult(result == InitializationStatus.InitializedImplicitly));
                }
            }

            return result;
        }

        [DebuggerHidden]
        private async Task DoFinalizeStateMachineAsync()
        {
            BeginScope();
            
            var context = new StateMachineActionContext(Context);


            try
            {
                await Inspector.OnStateMachineFinalizeAsync(context, () => Graph.Finalize.IterateOverAsync(Context));

            }
            catch (Exception e)
            {
                StateHasChanged = false; // exception, rolling back
                Trace.WriteLine($"⦗→s⦘ State Machine '{Context.Id.Name}:{Context.Id.Instance}': exception '{e.GetType().FullName}' thrown with message '{e.Message}'");
                StateHasChanged = false;
                await Inspector.OnStateMachineFinalizationExceptionAsync(context, e);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        [DebuggerHidden]
        private async Task DoInitializeStateAsync(Vertex vertex)
        {
            StateActionContext context = null;
            try
            {
                BeginScope();

                context = new StateActionContext(Context, vertex, Constants.Initialize);
                await Inspector.OnStateInitializeAsync(context, () => vertex.Initialize.IterateOverAsync(Context));
            }
            catch (Exception e)
            {
                StateHasChanged = false; // exception, rolling back
                await Inspector.OnStateInitializeExceptionAsync(context, e);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        [DebuggerHidden]
        private async Task DoFinalizeStateAsync(Vertex vertex)
        {
            StateActionContext context = null;
            try
            {
                BeginScope();

                context = new StateActionContext(Context, vertex, Constants.Finalize);
                await Inspector.OnStateFinalizeAsync(context, () => vertex.Finalize.IterateOverAsync(Context));
            }
            catch (Exception e)
            {
                StateHasChanged = false; // exception, rolling back
                await Inspector.OnStateFinalizeExceptionAsync(context, e);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }
        
        [DebuggerHidden]
        private async Task DoEntryAsync(Vertex vertex)
        {
            StateActionContext context = null;
            try
            {
                BeginScope();

                context = new StateActionContext(Context, vertex, Constants.Entry);
                await Inspector.OnStateEntryAsync(context, () => vertex.Entry.IterateOverAsync(Context));
            }
            catch (Exception e)
            {
                StateHasChanged = false; // exception, rolling back
                await Inspector.OnStateEntryExceptionAsync(context, e);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        [DebuggerHidden]
        private async Task DoExitAsync(Vertex vertex)
        {
            StateActionContext context = null;
            try
            {
                BeginScope();

                context = new StateActionContext(Context, vertex, Constants.Exit);
                await Inspector.OnStateExitAsync(context, () => vertex.Exit.IterateOverAsync(Context));
            }
            catch (Exception e)
            {
                StateHasChanged = false; // exception, rolling back
                await Inspector.OnStateExitExceptionAsync(context, e);
                throw;
            }
            finally
            {
                await EndScopeAsync();
            }
        }

        [DebuggerHidden]
        private Task DoConsumeAsync<TEvent>(Edge edge, Region[] regionsToOmit = null)
            => DoConsumeAsync<TEvent>(new TransitionRoute(new[] { edge }), regionsToOmit);

        private async Task DoConsumeAsync<TEvent>(TransitionRoute edge, Region[] regionsToOmit = null)
        {
            regionsToOmit ??= [];
            var exitingVertices = new List<Vertex>();
            var enteringVertices = new List<Vertex>();

            { // collecting parent vertices
                var currentExitingVertex = edge.IsLocal
                    ? edge.Source?.ParentRegion?.ParentVertex
                    : edge.Source;
                
                while (currentExitingVertex != null)
                {
                    if (currentExitingVertex == edge.Target && edge.IsLocal)
                    {
                        break;
                    }
                    
                    exitingVertices.Insert(0, currentExitingVertex);
                    currentExitingVertex = currentExitingVertex.ParentRegion?.ParentVertex;
                }

                if (VerticesTree.TryFind(edge.Source, out var node))
                {
                    exitingVertices.AddRange(node.GetAllNodes_FromTheBottom().Select(n => n.Value));
                }
            }

            var vertex = edge.Target;
            while (vertex != null)
            {
                enteringVertices.Insert(0, vertex);
                vertex = vertex.ParentRegion?.ParentVertex;
            }

            if (enteringVertices.Any() && exitingVertices.Any())
            {
                while (
                    enteringVertices.Any() &&
                    exitingVertices.Any() &&
                    enteringVertices[0] == exitingVertices[0] &&
                    enteringVertices[0] != edge.Target &&
                    !(
                        !edge.IsLocal &&
                        edge.Source == exitingVertices[0]
                    )
                )
                {
                    enteringVertices.RemoveAt(0);
                    exitingVertices.RemoveAt(0);
                }
                
                exitingVertices.Reverse();

                // exit non-exited regions of exited orthogonal states
                exitingVertices = exitingVertices.SelectMany(exitingVertex => exitingVertex.GetBranch().Reverse()).Distinct().ToList();
                
                // cleanup of non-active states
                exitingVertices = exitingVertices.Where(exitingVertex => Context.StatesTree.TryFind(exitingVertex.Identifier, out var _)).ToList();

                foreach (var exitingVertex in exitingVertices.Where(exitingVertex => exitingVertex.ParentRegion?.HasHistory ?? false))
                {
                    if (Context.StatesTree.TryFind(exitingVertex.Identifier, out var node))
                    {
                        var region = exitingVertex.ParentRegion;
                        var stateValues = Context.GetStateValues(region.ParentVertex.Name);
                        stateValues.RegionHistory[region.ParentVertex.Regions.IndexOf(region)] = node.Clone();
                    }
                }

                foreach (var exitingVertex in exitingVertices)
                {
                    await DoExitAsync(exitingVertex);

                    Context.StatesTree.Remove(exitingVertex.Identifier);

                    StateHasChanged = true;
                }
            }
            
            RebuildVerticesTree();
            
            await DoRouteEffectAsync<TEvent>(edge);

            var regions = new List<Region>();

            for (var i = 0; i < enteringVertices.Count; i++)
            {
                var enteringVertex = enteringVertices[i];

                if (!Context.StatesTree.Contains(enteringVertex.Identifier) && enteringVertex.Type != VertexType.History)
                {
                    await DoEntryAsync(enteringVertex);

                    if (enteringVertex.Regions.Any() && edge.Target.Type != VertexType.History)
                    {
                        await DoInitializeStateAsync(enteringVertex);
                    }
                }

                if (enteringVertex.Regions.Count > 1 && i < enteringVertices.Count - 1)
                {
                    var enteredRegion = enteringVertices[i + 1].ParentRegion;

                    var initializing = true;
                    foreach (var region in enteringVertex.Regions)
                    {
                        if (region == enteredRegion || VerticesTree.GetAllNodes_ParentsFirst().Any(v => v.Value.ParentRegion == region))
                        {
                            initializing = false;
                            continue;
                        }

                        if (initializing)
                        {
                            if (region.InitialVertex != null)
                            {
                                await DoInitializeCascadeAsync(region.InitialVertex);
                            }
                        }
                        else
                        {
                            if (!regionsToOmit.Contains(region))
                            {
                                regions.Add(region);
                            }
                        }
                    }
                }

                if (enteringVertex != enteringVertices.Last())
                {
                    Context.StatesTree.AddTo(enteringVertex.Identifier, enteringVertex?.ParentRegion?.ParentVertex?.Identifier);

                    StateHasChanged = true;
                }
            }

            if (edge.Target != null && enteringVertices.Any())
            {
                var topVertex = enteringVertices.Last();

                var handled = false;
                if (topVertex.Type == VertexType.History)
                {
                    var region = topVertex.HistoricalRegion;
                    var historyValues = Context.GetStateValues(region.ParentVertex.Name);
                    if (historyValues.RegionHistory.TryGetValue(region.ParentVertex.Regions.IndexOf(region), out var rememberedTree))
                    {
                        var historyTree = rememberedTree.Clone();
                        var parentIdentifier = topVertex.HistoricalRegion.ParentVertex?.Identifier;
                        if (parentIdentifier != null)
                        {
                            if (Context.StatesTree.TryFind(parentIdentifier, out var parent))
                            {
                                parent.Attach(historyTree);
                            }
                        }
                        else
                        {
                            Context.StatesTree.Root = historyTree;
                        }
                        
                        RebuildVerticesTree();

                        var historyList = historyTree.GetAllNodes_ParentsFirst().Select(n => n.Value);
                        foreach (var vertexName in historyList)
                        {
                            await DoEntryAsync(Graph.AllVertices[vertexName]);
                        }

                        handled = true;
                    }
                    else
                    {
                        // default history
                        if (topVertex.Edges.Any())
                        {
                            Context.SetEvent(new Completion().ToEventHolder());
                            
                            if (await DoGuardAsync<Completion>(topVertex.Edges.Values.First()))
                            {
                                await DoConsumeAsync<Completion>(topVertex.Edges.Values.First());
                            
                                handled = true;
                            }
                            
                            Context.ClearEvent();
                        }
                    }
                    
                    topVertex = topVertex.HistoricalRegion.ParentVertex;
                }
                
                if (!handled)
                {
                    await DoInitializeCascadeAsync(topVertex, true);

                    if (topVertex.Type == VertexType.FinalState)
                    {
                        if (topVertex.ParentRegion is null)
                        {
                            await DoFinalizeStateMachineAsync();
                        }
                        else
                        {
                            await DoFinalizeStateAsync(topVertex.ParentRegion.ParentVertex);
                        }
                    }
                }
            }
            
            var regionInitializationTasks = regions
                .Where(region => region.InitialVertex != null)
                .Select(region => DoInitializeCascadeAsync(region.InitialVertex))
                .ToArray();

            foreach (var task in regionInitializationTasks)
            {
                await task;
            }
        }
        
        [DebuggerHidden]
        private async Task DoJoinAsync(IEnumerable<TransitionRoute> edges, Vertex join)
        {
            var enteringVertices = new List<Vertex>();
            while (join != null)
            {
                enteringVertices.Insert(0, join);
                join = join.ParentRegion?.ParentVertex;
            }

            var commonAncestorCount = enteringVertices.Count;
            foreach (var edge in edges)
            {
                var exitingVertices = new List<Vertex>();

                var vertex = edge.Source?.ParentRegion?.ParentVertex;
                while (vertex != null)
                {
                    exitingVertices.Insert(0, vertex);
                    vertex = vertex.ParentRegion?.ParentVertex;
                }

                if (VerticesTree.TryFind(edge.Source, out var node))
                {
                    exitingVertices.AddRange(node.GetAllNodes_FromTheBottom().Select(n => n.Value));
                }

                if (enteringVertices.Any() && exitingVertices.Any())
                {
                    var edgeCommonAncestorCount = 0;
                    while (
                        edgeCommonAncestorCount < enteringVertices.Count &&
                        exitingVertices.Any() &&
                        enteringVertices[edgeCommonAncestorCount] == exitingVertices[0] &&
                        enteringVertices[edgeCommonAncestorCount] != edge.Target
                    )
                    {
                        edgeCommonAncestorCount++;
                        exitingVertices.RemoveAt(0);
                    }

                    commonAncestorCount = Math.Min(commonAncestorCount, edgeCommonAncestorCount);
                    exitingVertices.Reverse();

                    foreach (var exitingVertex in exitingVertices)
                    {
                        if (Context.StatesTree.TryFind(exitingVertex.Identifier, out var treeNode) && treeNode.Nodes.Any())
                        {
                            continue;
                        }
                        
                        await DoExitAsync(exitingVertex);

                        Context.StatesTree.Remove(exitingVertex.Identifier);

                        StateHasChanged = true;
                    }
                }

                await DoRouteEffectAsync<Completion>(edge);
            }

            enteringVertices.RemoveRange(0, commonAncestorCount);
            var regions = new List<Region>();

            for (var i = 0; i < enteringVertices.Count; i++)
            {
                var enteringVertex = enteringVertices[i];

                if (!Context.StatesTree.Contains(enteringVertex.Identifier))
                {
                    await DoEntryAsync(enteringVertex);

                    if (enteringVertex.Regions.Any())
                    {
                        await DoInitializeStateAsync(enteringVertex);
                    }
                }

                if (enteringVertex.Regions.Count > 1 && i < enteringVertices.Count - 1)
                {
                    var enteredRegion = enteringVertices[i + 1].ParentRegion;

                    var initializing = true;
                    foreach (var region in enteringVertex.Regions)
                    {
                        if (region == enteredRegion)
                        {
                            initializing = false;
                            continue;
                        }

                        if (initializing)
                        {
                            if (region.InitialVertex != null)
                            {
                                await DoInitializeCascadeAsync(region.InitialVertex);
                            }
                        }
                        else
                        {
                            regions.Add(region);
                        }
                    }
                }

                if (!enteringVertex.Regions.Any() || enteringVertex != enteringVertices.Last())
                {
                    Context.StatesTree.AddTo(enteringVertex.Identifier, enteringVertex?.ParentRegion?.ParentVertex?.Identifier);

                    StateHasChanged = true;
                }
            }
            
            var regionInitializationTask = regions
                .Where(region => region.InitialVertex != null)
                .Select(region => DoInitializeCascadeAsync(region.InitialVertex))
                .ToArray();

            foreach (var task in regionInitializationTask)
            {
                await task;
            }
        }
        
        [DebuggerHidden]
        private async Task<bool> DoCompletionAsync()
        {
            var completionEventHolder = new Completion().ToEventHolder();
            Context.SetEvent(completionEventHolder);

            RebuildVerticesTree();

            var result = await DoProcessAsync(completionEventHolder);

            Context.ClearEvent();

            return result == EventStatus.Consumed;
        }

        [DebuggerHidden]
        public Task<TDefaultInitializer> GetDefaultInitializerAsync<TDefaultInitializer>(IStateMachineInitializationContext context)
            where TDefaultInitializer : class, IDefaultInitializer
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = null;
            ContextValues.SourceStateValuesHolder.Value = null;
            ContextValues.TargetStateValuesHolder.Value = null;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = null;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TDefaultInitializer>(serviceProvider, "default initializer");
        }

        [DebuggerHidden]
        public Task<TInitializer> GetInitializerAsync<TInitializer, TInitializationEvent>(IStateMachineInitializationContext<TInitializationEvent> context)
            where TInitializer : class, IInitializer<TInitializationEvent>
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;
            
            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = null;
            ContextValues.SourceStateValuesHolder.Value = null;
            ContextValues.TargetStateValuesHolder.Value = null;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = null;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TInitializer>(serviceProvider, "initializer");
        }

        [DebuggerHidden]
        public Task<TFinalizer> GetFinalizerAsync<TFinalizer>(IStateMachineActionContext context)
            where TFinalizer : class, IFinalizer
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = null;
            ContextValues.SourceStateValuesHolder.Value = null;
            ContextValues.TargetStateValuesHolder.Value = null;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = null;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TFinalizer>(serviceProvider, "finalizer");
        }

        [DebuggerHidden]
        public Task<TState> GetStateAsync<TState>(IStateActionContext context)
            where TState : class, IState
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = context.State.Values;
            ContextValues.ParentStateValuesHolder.Value = context.State.TryGetParent(out var parent) ? parent.Values : null;
            ContextValues.SourceStateValuesHolder.Value = null;
            ContextValues.TargetStateValuesHolder.Value = null;

            StateMachinesContextHolder.StateContext.Value = context.State;
            StateMachinesContextHolder.TransitionContext.Value = null;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TState>(serviceProvider, "state");
        }

        [DebuggerHidden]
        public Task<TTransition> GetTransitionAsync<TTransition, TEvent>(ITransitionContext<TEvent> context)
            where TTransition : class, ITransition<TEvent>
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = context.Source.TryGetParent(out var parent) ? parent.Values : null;
            ContextValues.SourceStateValuesHolder.Value = context.Source.Values;
            ContextValues.TargetStateValuesHolder.Value = context.Target?.Values;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = context;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TTransition>(serviceProvider, "transition");
        }

        [DebuggerHidden]
        public Task<TTransitionGuard> GetTransitionGuardAsync<TTransitionGuard, TEvent>(ITransitionContext<TEvent> context)
            where TTransitionGuard : class, ITransitionGuard<TEvent>
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = context.Source.TryGetParent(out var parent) ? parent.Values : null;
            ContextValues.SourceStateValuesHolder.Value = context.Source.Values;
            ContextValues.TargetStateValuesHolder.Value = context.Target?.Values;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = context;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TTransitionGuard>(serviceProvider, "transition guard");
        }

        [DebuggerHidden]
        public Task<TTransitionGuard> GetDeferralGuardAsync<TTransitionGuard, TEvent>(IDeferralContext<TEvent> context)
            where TTransitionGuard : class, IDeferralGuard<TEvent>
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = context.State.Values;

            StateMachinesContextHolder.StateContext.Value = context.State;
            StateMachinesContextHolder.TransitionContext.Value = null;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TTransitionGuard>(serviceProvider, "deferral guard");
        }

        [DebuggerHidden]
        public Task<TTransitionEffect> GetTransitionEffectAsync<TTransitionEffect, TEvent>(ITransitionContext<TEvent> context)
            where TTransitionEffect : class, ITransitionEffect<TEvent>
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = context.Source.TryGetParent(out var parent) ? parent.Values : null;
            ContextValues.SourceStateValuesHolder.Value = context.Source.Values;
            ContextValues.TargetStateValuesHolder.Value = context.Target?.Values;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = context;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TTransitionEffect>(serviceProvider, "transition effect");
        }

        [DebuggerHidden]
        public Task<TDefaultTransition> GetDefaultTransitionAsync<TDefaultTransition>(ITransitionContext<Completion> context)
            where TDefaultTransition : class, IDefaultTransition
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = context.Source.TryGetParent(out var parent) ? parent.Values : null;
            ContextValues.SourceStateValuesHolder.Value = context.Source.Values;
            ContextValues.TargetStateValuesHolder.Value = context.Target?.Values;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = context;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TDefaultTransition>(serviceProvider, "default transition");
        }

        [DebuggerHidden]
        public Task<TDefaultTransitionGuard> GetDefaultTransitionGuardAsync<TDefaultTransitionGuard>(ITransitionContext<Completion> context)
            where TDefaultTransitionGuard : class, IDefaultTransitionGuard
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = context.Source.TryGetParent(out var parent) ? parent.Values : null;
            ContextValues.SourceStateValuesHolder.Value = context.Source.Values;
            ContextValues.TargetStateValuesHolder.Value = context.Target?.Values;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = context;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TDefaultTransitionGuard>(serviceProvider, "default transition guard");
        }

        [DebuggerHidden]
        public Task<TDefaultTransitionEffect> GetDefaultTransitionEffectAsync<TDefaultTransitionEffect>(ITransitionContext<Completion> context)
            where TDefaultTransitionEffect : class, IDefaultTransitionEffect
        {
            var serviceProvider = ScopesStack.Peek().CreateChildScope().ServiceProvider;
            ((BaseContext)context).StateMachine.serviceProvider = serviceProvider;

            ContextValues.GlobalValuesHolder.Value = context.Behavior.Values;
            ContextValues.StateValuesHolder.Value = null;
            ContextValues.ParentStateValuesHolder.Value = context.Source.TryGetParent(out var parent) ? parent.Values : null;
            ContextValues.SourceStateValuesHolder.Value = context.Source.Values;
            ContextValues.TargetStateValuesHolder.Value = context.Target?.Values;

            StateMachinesContextHolder.StateContext.Value = null;
            StateMachinesContextHolder.TransitionContext.Value = context;
            StateMachinesContextHolder.BehaviorContext.Value = context.Behavior;
            StateMachinesContextHolder.ParentBehaviorContext.Value = context.TryGetParentBehaviorContext(out var parentBehaviorContext)
                ? parentBehaviorContext
                : null;
            StateMachinesContextHolder.OwnerBehaviorContext.Value = context.TryGetOwnerBehaviorContext(out var ownerBehaviorContext)
                ? ownerBehaviorContext
                : null;
            StateMachinesContextHolder.StateMachineContext.Value = ((BaseContext)context).StateMachine;
            StateMachinesContextHolder.ExecutionContext.Value = context;
            StateMachinesContextHolder.CommonExecutionContext.Value = context;

            ((BaseContext)context).StateMachine.serviceProvider = null;
            
            return StateflowsActivator.CreateModelElementInstanceAsync<TDefaultTransitionEffect>(serviceProvider, "default transition effect");
        }
    }
}
