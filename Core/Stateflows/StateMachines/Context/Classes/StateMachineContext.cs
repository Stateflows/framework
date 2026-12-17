using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Utilities;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Entities;

namespace Stateflows.StateMachines.Context.Classes
{
    internal class StateMachineContext(RootContext context) :
        BaseContext(context),
        IStateMachineContext,
        IParentBehaviorContext,
        IOwnerBehaviorContext
    {
        BehaviorId IBehaviorContext.Id => Context.Id;

        public StateMachineId Id => Context.Id;
        
        private IStateflowsSubscriber? subscriber;
        private IStateflowsSubscriber Subscriber
            => subscriber ??= ServiceProvider.GetRequiredService<IStateflowsSubscriber>();

        // Values = new ValuesStorage(
        //     string.Empty,
        //     Context.Id,
        //     Context.Executor.ServiceProvider.GetRequiredService<IStateflowsLock>(),
        //     Context.Executor.ServiceProvider.GetRequiredService<IStateflowsValueStorage>()
        // );

        // public Task<IStateMachineInspection> GetInspectionAsync()
        //     => Task.FromResult(Context.Executor.Inspector.Inspection);

        public IContextValues Values { get; } = new ContextValuesCollection(context.Context.GlobalValues);

        private IReadOnlyTree<IStateContext>? currentStates;
        public IReadOnlyTree<IStateContext> CurrentStates
            => currentStates ??= Context.Executor.VerticesTree.Translate<IStateContext>(vertex => new StateContext(Context.Executor.Graph.AllVertices.GetValueOrDefault(vertex.Identifier)!, Context));

        public bool TryGetStateContext(string stateName, out IStateContext stateContext)
        {
            stateContext = null;
            if (Context.Executor.Graph.AllVertices.TryGetValue(stateName, out var vertex))
            {
                stateContext = new StateContext(vertex, Context);

                return true;
            }
            
            return false;
        }

        // private void Publish<TNotification>(BehaviorId behaviorId, TNotification notification, IDictionary<string, object> headers = null)
        // {
        //     Subscriber.PublishAsync(behaviorId, notification, Context.Context, headers).GetAwaiter().GetResult();
        // }

        public bool IsEmbedded => Context.Context.ContextOwnerId != null;

        public IServiceProvider? serviceProvider = null;
        public IServiceProvider ServiceProvider => serviceProvider ?? Context.Executor.ServiceProvider;

        // public Task SubscribeAsync<TNotification>(BehaviorId behaviorId)
        //     => Subscriber.SubscribeAsync<TNotification>(Context.Context.ContextParentId ?? Context.Context.Id, behaviorId);
        //
        // public Task UnsubscribeAsync<TNotification>(BehaviorId behaviorId)
        //     => Subscriber.UnsubscribeAsync<TNotification>(Context.Context.ContextParentId ?? Context.Context.Id, behaviorId);
        // void IPublishes<IBehaviorContext>.Publish<TNotification>(TNotification notification, IDictionary<string, object> headers)
        //     => Publish(Id, notification, headers);
        //
        // void IPublishes<IParentBehaviorContext>.Publish<TNotification>(TNotification notification, IDictionary<string, object> headers)
        //     => Publish(Context.Context.ContextParentId!.Value, notification, headers);
        //
        // void IPublishes<IOwnerBehaviorContext>.Publish<TNotification>(TNotification notification, IDictionary<string, object> headers)
        //     => Publish(Context.Context.ContextOwnerId!.Value, notification, headers);

        BehaviorId IParentBehaviorContext.Id => Context.Context.ContextParentId!.Value;

        BehaviorId IOwnerBehaviorContext.Id => Context.Context.ContextOwnerId!.Value;

        private void PublishRange<TNotification>(BehaviorId behaviorId, IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => Context.Executor.AddPendingTask(Subscriber.PublishRangeAsync(behaviorId, notifications, Context.Context, PublishBuilder.BuildHeaders(buildAction, headers)));

        void IPublishes<IBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Id, notifications, buildAction, headers);

        void IPublishes<IParentBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Context.Context.ContextParentId!.Value, notifications, buildAction, headers);

        void IPublishes<IOwnerBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Context.Context.ContextOwnerId!.Value, notifications, buildAction, headers);

        private Task<bool> TrySetFieldAsync<T>(BehaviorId? behaviorId, string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => EntityOperations.SetFieldAsync(this, behaviorId, entityName, fieldName, fieldValue, headers);
        
        Task<bool> IEntityOperations<IBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => TrySetFieldAsync(Id, entityName, fieldName, fieldValue, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => TrySetFieldAsync(Context.Context.ContextParentId, entityName, fieldName, fieldValue, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => TrySetFieldAsync(Context.Context.ContextOwnerId, entityName, fieldName, fieldValue, headers);

        private Task<bool> TryMutateAsync<TMutationEvent>(BehaviorId? behaviorId, string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => EntityOperations.MutateAsync(this, behaviorId, entityName, mutationEvent, headers);

        private Task<bool> TryDeleteFieldAsync(BehaviorId? behaviorId, string entityName, string fieldName, IDictionary<string, object>? headers)
            => EntityOperations.DeleteFieldAsync(this, behaviorId, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Id, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Context.Context.ContextParentId, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Context.Context.ContextOwnerId, entityName, fieldName, headers);
        
        Task<bool> IEntityOperations<IBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => TryMutateAsync(Id, entityName, mutationEvent, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => TryMutateAsync(Context.Context.ContextParentId, entityName, mutationEvent, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent,
            IDictionary<string, object> headers)
            => TryMutateAsync(Context.Context.ContextOwnerId, entityName, mutationEvent, headers);

        private Task<(bool Success, T Field)> TryGetFieldAsync<T>(string entityName, string fieldName, BehaviorId? behaviorId, IDictionary<string, object>? headers)
            => EntityOperations.GetFieldAsync<T>(this, behaviorId, entityName, fieldName, headers);

        Task<(bool Success, T Field)> IEntityOperations<IBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Id, headers);

        Task<(bool Success, T Field)> IEntityOperations<IParentBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Context.Context.ContextParentId, headers);
        
        Task<(bool Success, T Field)> IEntityOperations<IOwnerBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Context.Context.ContextOwnerId, headers);

        private Task<(bool Success, TProjection Projection)> TryGetProjectionAsync<TProjection>(BehaviorId? behaviorId, string entityName, IDictionary<string, object>? headers)
            => EntityOperations.GetProjectionAsync<TProjection>(this, behaviorId, entityName, headers);

        Task<(bool Success, TProjection Projection)> IEntityOperations<IBehaviorContext>.TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers)
            => TryGetProjectionAsync<TProjection>(Id, entityName, headers);

        Task<(bool Success, TProjection Projection)> IEntityOperations<IParentBehaviorContext>.TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers)
            => TryGetProjectionAsync<TProjection>(Context.Context.ContextParentId, entityName, headers);
        
        Task<(bool Success, TProjection Projection)> IEntityOperations<IOwnerBehaviorContext>.TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers)
            => TryGetProjectionAsync<TProjection>(Context.Context.ContextOwnerId, entityName, headers);

        Task<(bool Success, TResult Result)> IEntityOperations<IBehaviorContext>.TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers)
            => EntityOperations.QueryAsync<TQuery, TResult>(this, Id, entityName, query, headers);

        Task<(bool Success, TResult Result)> IEntityOperations<IParentBehaviorContext>.TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers)
            => EntityOperations.QueryAsync<TQuery, TResult>(this, Context.Context.ContextParentId, entityName, query, headers);

        Task<(bool Success, TResult Result)> IEntityOperations<IOwnerBehaviorContext>.TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers)
            => EntityOperations.QueryAsync<TQuery, TResult>(this, Context.Context.ContextOwnerId, entityName, query, headers);

        Task ISubscriptions<IBehaviorContext>.SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Id, behaviorId, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.Context.ContextParentId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.Context.ContextOwnerId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IBehaviorContext>.SubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Id, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.Context.ContextParentId!.Value, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.Context.ContextOwnerId!.Value, topicPattern);
        Task ISubscriptions<IBehaviorContext>.SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Id, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.Context.ContextParentId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.Context.ContextOwnerId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IBehaviorContext>.SubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Id, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.Context.ContextParentId!.Value, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.Context.ContextOwnerId!.Value, notificationName, topicPattern);
        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Id, behaviorId, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.Context.ContextParentId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.Context.ContextOwnerId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Id, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.Context.ContextParentId!.Value, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.Context.ContextOwnerId!.Value, topicPattern);
        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Id, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.Context.ContextParentId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.Context.ContextOwnerId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Id, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.Context.ContextParentId!.Value, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.Context.ContextOwnerId!.Value, notificationName, topicPattern);

        private Task<SendResult> DispatchAsync<TEvent>(BehaviorId behaviorId, TEvent @event, IDictionary<string, object>? headers = null)
        {
            var envelope = @event.ToTypedEventHolder(headers);
            Task<SendResult>? dispatch = null;
            BehaviorObservation.Dispatch(behaviorId, envelope, observation =>
            {
                observation.Dispatched = TryLocateBehavior(behaviorId, out var behavior);
                if (observation.Dispatched == true)
                    dispatch = behavior.DispatchAsync(envelope);
            });

            return dispatch ?? Task.FromResult(new SendResult(EventStatus.Undelivered, new EventValidation(true)));
        }

        Task<SendResult> ISends<IBehaviorContext>.DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers)
            => DispatchAsync<TEvent>(Id, @event, headers);

        Task<SendResult> ISends<IParentBehaviorContext>.DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers)
            => DispatchAsync<TEvent>(Context.Context.ContextParentId!.Value, @event, headers);

        Task<SendResult> ISends<IOwnerBehaviorContext>.DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers)
            => DispatchAsync<TEvent>(Context.Context.ContextOwnerId!.Value, @event, headers);
    }
}
