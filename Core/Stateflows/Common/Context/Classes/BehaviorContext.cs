using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common.Classes;
using Stateflows.Common.Utilities;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Engine;
using Stateflows.Entities;

namespace Stateflows.Common.Context.Classes
{
    internal class BehaviorContext : BaseContext,
        IBehaviorContext,
        IParentBehaviorContext,
        IOwnerBehaviorContext
    {
        BehaviorId IBehaviorContext.Id => Context.Id;
        
        BehaviorId IParentBehaviorContext.Id => Context.ContextParentId!.Value;

        BehaviorId IOwnerBehaviorContext.Id => Context.ContextOwnerId!.Value;

        private BehaviorId Id => Context.Id;
        
        private IStateflowsSubscriber? subscriber;
        private readonly PendingTasks pendingTasks = PendingTasksScope.RequireCurrent();

        private IStateflowsSubscriber Subscriber
            => subscriber ??= ServiceProvider.GetRequiredService<IStateflowsSubscriber>();

        public BehaviorContext(StateflowsContext context, IServiceProvider serviceProvider)
            : base(context, serviceProvider)
        {
            // Values = new ValuesStorage(
            //     string.Empty,
            //     Context.Id,
            //     ServiceProvider.GetRequiredService<IStateflowsLock>(),
            //     ServiceProvider.GetRequiredService<IStateflowsValueStorage>()
            // );
            Values = new ContextValuesCollection(Context.GlobalValues);
        }

        public IContextValues Values { get; }
        
        public bool IsEmbedded => Context.ContextOwnerId != null;

        private void PublishRange<TNotification>(BehaviorId behaviorId, IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => pendingTasks.Add(Subscriber.PublishRangeAsync(behaviorId, notifications, Context, PublishBuilder.BuildHeaders(buildAction, headers)));

        void IPublishes<IBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Id, notifications, buildAction, headers);

        void IPublishes<IParentBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Context.ContextParentId!.Value, notifications, buildAction, headers);

        void IPublishes<IOwnerBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Context.ContextOwnerId!.Value, notifications, buildAction, headers);

        private Task<bool> TrySetFieldAsync<T>(BehaviorId? behaviorId, string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => EntityOperations.SetFieldAsync(this, behaviorId, entityName, fieldName, fieldValue, headers);
        
        Task<bool> IEntityOperations<IBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => TrySetFieldAsync(Id, entityName, fieldName, fieldValue, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => TrySetFieldAsync(Context.ContextParentId, entityName, fieldName, fieldValue, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue,
            IDictionary<string, object>? headers)
            => TrySetFieldAsync(Context.ContextOwnerId, entityName, fieldName, fieldValue, headers);

        private Task<bool> TryMutateAsync<TMutationEvent>(BehaviorId? behaviorId, string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => EntityOperations.MutateAsync(this, behaviorId, entityName, mutationEvent, headers);

        private Task<bool> TryDeleteFieldAsync(BehaviorId? behaviorId, string entityName, string fieldName, IDictionary<string, object>? headers)
            => EntityOperations.DeleteFieldAsync(this, behaviorId, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Id, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Context.ContextParentId, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Context.ContextOwnerId, entityName, fieldName, headers);
        
        Task<bool> IEntityOperations<IBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => TryMutateAsync(Id, entityName, mutationEvent, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => TryMutateAsync(Context.ContextParentId, entityName, mutationEvent, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent,
            IDictionary<string, object>? headers)
            => TryMutateAsync(Context.ContextOwnerId, entityName, mutationEvent, headers);

        private Task<(bool Success, T Field)> TryGetFieldAsync<T>(string entityName, string fieldName, BehaviorId? behaviorId, IDictionary<string, object>? headers)
            => EntityOperations.GetFieldAsync<T>(this, behaviorId, entityName, fieldName, headers);

        Task<(bool Success, T Field)> IEntityOperations<IBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Id, headers);

        Task<(bool Success, T Field)> IEntityOperations<IParentBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Context.ContextParentId, headers);
        
        Task<(bool Success, T Field)> IEntityOperations<IOwnerBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Context.ContextOwnerId, headers);
        
        private Task<(bool Success, TProjection Projection)> TryGetProjectionAsync<TProjection>(BehaviorId? behaviorId, string entityName, IDictionary<string, object>? headers)
            => EntityOperations.GetProjectionAsync<TProjection>(this, behaviorId, entityName, headers);

        Task<(bool Success, TProjection Projection)> IEntityOperations<IBehaviorContext>.TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers)
            => TryGetProjectionAsync<TProjection>(Id, entityName, headers);

        Task<(bool Success, TProjection Projection)> IEntityOperations<IParentBehaviorContext>.TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers)
            => TryGetProjectionAsync<TProjection>(Context.ContextParentId, entityName, headers);
        
        Task<(bool Success, TProjection Projection)> IEntityOperations<IOwnerBehaviorContext>.TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers)
            => TryGetProjectionAsync<TProjection>(Context.ContextOwnerId, entityName, headers);

        Task<(bool Success, TResult Result)> IEntityOperations<IBehaviorContext>.TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers)
            => EntityOperations.QueryAsync<TQuery, TResult>(this, Id, entityName, query, headers);

        Task<(bool Success, TResult Result)> IEntityOperations<IParentBehaviorContext>.TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers)
            => EntityOperations.QueryAsync<TQuery, TResult>(this, Context.ContextParentId, entityName, query, headers);

        Task<(bool Success, TResult Result)> IEntityOperations<IOwnerBehaviorContext>.TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers)
            => EntityOperations.QueryAsync<TQuery, TResult>(this, Context.ContextOwnerId, entityName, query, headers);

        Task ISubscriptions<IBehaviorContext>.SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Id, behaviorId, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.ContextParentId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.ContextOwnerId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IBehaviorContext>.SubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Id, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.ContextParentId!.Value, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.SubscribeAsync<TNotification>(Context.ContextOwnerId!.Value, topicPattern);
        Task ISubscriptions<IBehaviorContext>.SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Id, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.ContextParentId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.ContextOwnerId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IBehaviorContext>.SubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Id, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.SubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.ContextParentId!.Value, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.SubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.SubscribeAsync(Context.ContextOwnerId!.Value, notificationName, topicPattern);

        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Id, behaviorId, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.ContextParentId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.ContextOwnerId!.Value, behaviorId, topicPattern);
        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Id, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.ContextParentId!.Value, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync<TNotification>(string topicPattern)
            => Subscriber.UnsubscribeAsync<TNotification>(Context.ContextOwnerId!.Value, topicPattern);
        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Id, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.ContextParentId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.ContextOwnerId!.Value, behaviorId, notificationName, topicPattern);
        Task ISubscriptions<IBehaviorContext>.UnsubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Id, notificationName, topicPattern);
        Task ISubscriptions<IParentBehaviorContext>.UnsubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.ContextParentId!.Value, notificationName, topicPattern);
        Task ISubscriptions<IOwnerBehaviorContext>.UnsubscribeAsync(string notificationName, string topicPattern)
            => Subscriber.UnsubscribeAsync(Context.ContextOwnerId!.Value, notificationName, topicPattern);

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
            => DispatchAsync<TEvent>(Context.ContextParentId!.Value, @event, headers);

        Task<SendResult> ISends<IOwnerBehaviorContext>.DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers)
            => DispatchAsync<TEvent>(Context.ContextOwnerId!.Value, @event, headers);
    }
}
