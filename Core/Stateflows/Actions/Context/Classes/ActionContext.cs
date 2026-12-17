using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Utilities;
using Stateflows.Entities;
using Stateflows.Utils;
using Stateflows.Payloads;
using Stateflows.Activities.Models;

namespace Stateflows.Actions.Context.Classes
{
    internal class ActionContext : BehaviorActionContext,
        IActionContext,
        IBehaviorLocator,
        IStateflowsContextProvider,
        IParentBehaviorContext,
        IOwnerBehaviorContext
    {
        BehaviorId IBehaviorContext.Id => RootContext.Id;

        internal readonly RootContext RootContext;
        public List<TokenHolder> OutputTokens { get; } = [];
        public List<TokenHolder> InputTokens { get; } = [];

        public ActionId Id => RootContext.Id;
        
        private IStateflowsSubscriber? subscriber;
        private IStateflowsSubscriber Subscriber
            => subscriber ??= ServiceProvider.GetRequiredService<IStateflowsSubscriber>();

        internal ActionContext(RootContext context, IServiceProvider serviceProvider, IEnumerable<TokenHolder>? tokens)
            : base(context.Context, serviceProvider)
        {
            RootContext = context;
            // Values = new ValuesStorage(
            //     string.Empty,
            //     RootContext.Id,
            //     ServiceProvider.GetRequiredService<IStateflowsLock>(),
            //     ServiceProvider.GetRequiredService<IStateflowsValueStorage>()
            // );
            Values = new ContextValuesCollection(context.Context.GlobalValues);
            
            if (tokens != null)
            {
                InputTokens.AddRange(tokens);
            }
        }

        public IContextValues Values { get; }

        public bool IsEmbedded => Context.ContextOwnerId != null;

        private IBehaviorLocator? behaviorLocator;
        private IBehaviorLocator BehaviorLocator
            => behaviorLocator ??= ServiceProvider.GetRequiredService<IBehaviorLocator>();

        public bool TryLocateBehavior(BehaviorId id, out IBehavior behavior)
            => BehaviorLocator.TryLocateBehavior(id, out behavior);

        public IEnumerable<TToken> GetTokensOfType<TToken>()
            => typeof(Payload).IsAssignableFrom(typeof(TToken))
                ? InputTokens.Select(tokenHolder => tokenHolder.BoxedPayload).OfType<TToken>()
                : InputTokens.OfType<TokenHolder<TToken>>().Select(tokenHolder => tokenHolder.Payload);
        
        public bool HasTokensOfType<TToken>()
            => typeof(Payload).IsAssignableFrom(typeof(TToken))
                ? InputTokens.Any(tokenHolder => tokenHolder.BoxedPayload is TToken)
                : InputTokens.OfType<TokenHolder<TToken>>().Any();

        public IEnumerable<Payload> GetPayloadTokens(string tokenName)
            => GetPayloadTokens([tokenName]);

        public IEnumerable<Payload> GetPayloadTokens(IReadOnlyList<string> tokenNames)
        {
            var names = PayloadNameSet.Validate(tokenNames, nameof(tokenNames));
            return InputTokens
                .Where(token => token.BoxedPayload is Payload payload && names.Contains(payload.Name, StringComparer.Ordinal))
                .Select(token => (Payload)token.BoxedPayload)
                .ToArray();
        }

        public bool HasPayloadTokens(string tokenName)
            => HasPayloadTokens([tokenName]);

        public bool HasPayloadTokens(IReadOnlyList<string> tokenNames)
            => GetPayloadTokens(tokenNames).Any();

        public void Output<TToken>(TToken token)
            => OutputTokens.Add(token.ToTokenHolder());

        public void OutputRange<TToken>(IEnumerable<TToken> tokens)
            => OutputTokens.AddRange(tokens.Select(token => token.ToTokenHolder()));

        public StateflowsContext Context => RootContext.Context;
        public CancellationToken CancellationToken => CancellationTokenSource.Token;
        BehaviorId IParentBehaviorContext.Id => Context.ContextParentId!.Value;

        BehaviorId IOwnerBehaviorContext.Id => Context.ContextOwnerId!.Value;

        private void PublishRange<TNotification>(BehaviorId behaviorId, IEnumerable<TNotification> notifications, System.Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => RootContext.Executor.AddPendingTask(Subscriber.PublishRangeAsync(behaviorId, notifications, Context, PublishBuilder.BuildHeaders(buildAction, headers)));

        void IPublishes<IBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, System.Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Context.Id, notifications, buildAction, headers);

        void IPublishes<IParentBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, System.Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Context.ContextParentId!.Value, notifications, buildAction, headers);

        void IPublishes<IOwnerBehaviorContext>.PublishRange<TNotification>(IEnumerable<TNotification> notifications, System.Action<IPublishBuilder>? buildAction, IDictionary<string, object>? headers)
            => PublishRange(Context.ContextOwnerId!.Value, notifications, buildAction, headers);

        private Task<bool> TryMutateAsync<TMutationEvent>(BehaviorId? behaviorId, string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => EntityOperations.MutateAsync(this, behaviorId, entityName, mutationEvent, headers);
        
        Task<bool> IEntityOperations<IBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => TryMutateAsync(Id, entityName, mutationEvent, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers)
            => TryMutateAsync(Context.ContextParentId, entityName, mutationEvent, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent,
            IDictionary<string, object>? headers)
            => TryMutateAsync(Context.ContextOwnerId, entityName, mutationEvent, headers);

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

        private Task<bool> TrySetFieldAsync<T>(BehaviorId? behaviorId, string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => EntityOperations.SetFieldAsync(this, behaviorId, entityName, fieldName, fieldValue, headers);
        
        Task<bool> IEntityOperations<IBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => TrySetFieldAsync(Id, entityName, fieldName, fieldValue, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers)
            => TrySetFieldAsync(Context.ContextParentId, entityName, fieldName, fieldValue, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue,
            IDictionary<string, object>? headers)
            => TrySetFieldAsync(Context.ContextOwnerId, entityName, fieldName, fieldValue, headers);

        private Task<(bool Success, T Field)> TryGetFieldAsync<T>(string entityName, string fieldName, BehaviorId? behaviorId, IDictionary<string, object>? headers)
            => EntityOperations.GetFieldAsync<T>(this, behaviorId, entityName, fieldName, headers);

        private Task<bool> TryDeleteFieldAsync(BehaviorId? behaviorId, string entityName, string fieldName, IDictionary<string, object>? headers)
            => EntityOperations.DeleteFieldAsync(this, behaviorId, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Id, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IParentBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Context.ContextParentId, entityName, fieldName, headers);

        Task<bool> IEntityOperations<IOwnerBehaviorContext>.TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryDeleteFieldAsync(Context.ContextOwnerId, entityName, fieldName, headers);

        Task<(bool Success, T Field)> IEntityOperations<IBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Id, headers);

        Task<(bool Success, T Field)> IEntityOperations<IParentBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Context.ContextParentId, headers);
        
        Task<(bool Success, T Field)> IEntityOperations<IOwnerBehaviorContext>.TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers)
            => TryGetFieldAsync<T>(entityName, fieldName, Context.ContextOwnerId, headers);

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

        public void PassTokensOfTypeOn<TToken>()
            => OutputTokens.AddRange(InputTokens.OfTokenType<TToken>());

        public void PassAllTokensOn()
            => OutputTokens.AddRange(InputTokens);

        public void PassPayloadTokensOn(IReadOnlyList<string> tokenNames)
        {
            var key = TokenKey.OfNames(PayloadNameSet.Validate(tokenNames, nameof(tokenNames)));
            OutputTokens.AddRange(InputTokens.Where(key.Matches));
        }

    }
}