using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Actions.Registration;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Subscription;

internal class StateflowsSubscriber(
    IBehaviorLocator behaviorLocator,
    INotificationsHub notificationsHub,
    IStateflowsNotificationsStorage notificationStorage,
    IStateflowsStorage storage,
    IStateflowsLock behaviorLock,
    CommonInterceptor commonInterceptor,
    IServiceProvider serviceProvider,
    IServiceScopeFactory scopeFactory,
    ILogger<StateflowsSubscriber> logger
) : IStateflowsSubscriber
{
    private static readonly ConditionalWeakTable<StateflowsContext, SemaphoreSlim> contextGates = new();
    public async Task PublishRangeAsync<TNotification>(BehaviorId publisherBehaviorId, IEnumerable<TNotification> notificationEvents,
        StateflowsContext senderContext, IDictionary<string, object>? headers = null)
    {
        foreach (var notificationEvent in notificationEvents)
        {
            var holder = notificationEvent.ToTypedEventHolder(headers, publisherBehaviorId);
            holder.SentAt = DateTime.Now;
            holder.TimeToLive = EventHeaderValues.GetInt32(holder.Headers, EventHeaderNames.TimeToLive);
            holder.Retained = EventHeaderValues.IsEnabled(holder.Headers, EventHeaderNames.Retain);

            using var context = new BehaviorActionContext(senderContext, serviceProvider);
            await commonInterceptor.NotificationPublishedAsync(senderContext, context, notificationEvent, holder.Headers);
            OpenNotificationRelay.ValidateName(holder.Name);
            var topic = NotificationRetention.Topic(holder);
            var snapshot = StateflowsJsonConverter.Clone(holder);

            var relayOrigin = publisherBehaviorId.Type == StateMachineClass.Type &&
                publisherBehaviorId.Name == OpenNotificationRelay.DefinitionName;
            var localPublisher = publisherBehaviorId == senderContext.Id;
            var publisherContext = localPublisher ? senderContext
                : StateflowsJsonConverter.Clone(await storage.HydrateAsync(publisherBehaviorId));
            var stateless = IsStatelessAction(serviceProvider, publisherBehaviorId, publisherContext);
            BehaviorId[] subscribers;
            if (relayOrigin)
                subscribers = [];
            else if (stateless)
                subscribers = await PublisherNotificationState.ExecuteAsync(storage, behaviorLock, publisherBehaviorId, publisherContext, true,
                    async routing =>
                    {
                        if (snapshot.Retained)
                        {
                            await SeedRetentionAsync(notificationStorage, routing, publisherBehaviorId, snapshot.Name);
                            NotificationRetention.GetOrCreate(routing).Add(snapshot);
                        }
                        return routing.GetSubscribers(snapshot.Name, topic);
                    });
            else
            {
                var gate = contextGates.GetValue(publisherContext, _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync();
                try
                {
                    if (snapshot.Retained)
                    {
                        await PublisherNotificationState.ExecuteAsync(storage, behaviorLock, publisherBehaviorId, publisherContext, false,
                            async routing =>
                            {
                                await SeedRetentionAsync(notificationStorage, routing, publisherBehaviorId, snapshot.Name);
                                NotificationRetention.GetOrCreate(routing).Add(snapshot);
                                return true;
                            });
                    }
                    subscribers = publisherContext.GetSubscribers(snapshot.Name, topic);
                }
                finally
                {
                    gate.Release();
                }
            }
            async Task DispatchAsync()
            {
                foreach (var id in subscribers)
                    _ = DeliverAsync(id, snapshot);
                if (relayOrigin)
                    await notificationsHub.PublishAsync(snapshot);
                else
                    await Task.WhenAll(notificationsHub.PublishAsync(snapshot), RouteOpenAsync(snapshot));
            }
            if (!PublicationScope.TryDispatch(DispatchAsync))
                await DispatchAsync();
        }
    }

    private async Task RouteOpenAsync(EventHolder snapshot)
    {
        var id = OpenNotificationRelay.GetId(snapshot.Name);
        await using var scope = scopeFactory.CreateAsyncScope();
        var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
        if (!locator.TryLocateBehavior(id, out var behavior))
            throw new InvalidOperationException($"Cannot locate notification relay {id}.");
        using (behavior)
        {
            var result = await behavior.SendAsync(new OpenNotificationForward { Notification = snapshot });
            if (result.Status != EventStatus.Consumed)
                throw new InvalidOperationException($"Notification relay {id} returned {result.Status}.");
        }
    }

    internal static async Task HandleRelayForwardAsync(StateflowsContext context, EventHolder notification, IServiceProvider services)
    {
        var storage = services.GetRequiredService<IStateflowsNotificationsStorage>();
        var topic = NotificationRetention.Topic(notification);
        if (notification.Retained)
        {
            await SeedRetentionAsync(storage, context, context.Id, notification.Name);
            NotificationRetention.GetOrCreate(context).Add(notification);
            await storage.SaveNotificationsAsync(context.Id, [notification]);
        }
        var subscribers = context.GetSubscribers(notification.Name, topic);
        var scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        var logger = services.GetRequiredService<ILogger<StateflowsSubscriber>>();
        Task DispatchAsync()
        {
            foreach (var subscriber in subscribers)
                _ = DeliverAsync(scopeFactory, logger, subscriber, notification);
            return Task.CompletedTask;
        }
        if (!PublicationScope.TryDispatch(DispatchAsync))
            await DispatchAsync();
    }

    private static async Task SeedRetentionAsync(IStateflowsNotificationsStorage notificationStorage, StateflowsContext context, BehaviorId owner, string name)
    {
        var retention = NotificationRetention.GetOrCreate(context);
        if (retention.SeededNames.Contains(name))
            return;
        var previous = await notificationStorage.GetNotificationsAsync(owner, [name], DateTime.MaxValue);
        foreach (var holder in previous.Where(h => h.Retained && !NotificationRetention.Expired(h)))
            retention.Add(holder);
        retention.SeededNames.Add(name);
    }

    private Task DeliverAsync(BehaviorId id, EventHolder notification)
        => DeliverAsync(scopeFactory, logger, id, notification);

    private static async Task DeliverAsync(IServiceScopeFactory scopeFactory, ILogger logger, BehaviorId id, EventHolder notification)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var locator = scope.ServiceProvider.GetRequiredService<IBehaviorLocator>();
            if (!locator.TryLocateBehavior(id, out var behavior))
            {
                logger.LogWarning("Cannot deliver notification {NotificationName} to behavior {BehaviorId}.", notification.Name, id);
                return;
            }
            using (behavior)
            {
                var result = await StateflowsJsonConverter.Clone(notification).SendAsync(behavior);
                if (result.Status is not EventStatus.Consumed and not EventStatus.Initialized and not EventStatus.Duplicated)
                    logger.LogWarning("Delivery of notification {NotificationName} to behavior {BehaviorId} returned {Status}.",
                        notification.Name, id, result.Status);
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to deliver notification {NotificationName} to behavior {BehaviorId}.", notification.Name, id);
        }
    }

    public Task SubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string topicPattern = "*")
        => SubscribeAsync(subscriberBehaviorId, subscribedBehaviorId, typeof(TNotification).GetEventName(), topicPattern);

    public Task UnsubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string topicPattern = "*")
        => UnsubscribeAsync(subscriberBehaviorId, subscribedBehaviorId, typeof(TNotification).GetEventName(), topicPattern);

    public Task SubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, string topicPattern = "*")
        => SubscribeAsync(subscriberBehaviorId, typeof(TNotification).GetEventName(), topicPattern);

    public Task UnsubscribeAsync<TNotification>(BehaviorId subscriberBehaviorId, string topicPattern = "*")
        => UnsubscribeAsync(subscriberBehaviorId, typeof(TNotification).GetEventName(), topicPattern);

    public Task SubscribeAsync(BehaviorId subscriberBehaviorId, string notificationName, string topicPattern = "*")
        => ChangeOpenAsync(subscriberBehaviorId, notificationName, topicPattern, true);

    public Task UnsubscribeAsync(BehaviorId subscriberBehaviorId, string notificationName, string topicPattern = "*")
        => ChangeOpenAsync(subscriberBehaviorId, notificationName, topicPattern, false);

    public Task SubscribeAsync(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string notificationName, string topicPattern = "*")
        => ChangePublisherAsync(subscriberBehaviorId, subscribedBehaviorId, notificationName, topicPattern, true);

    public Task UnsubscribeAsync(BehaviorId subscriberBehaviorId, BehaviorId subscribedBehaviorId, string notificationName, string topicPattern = "*")
        => ChangePublisherAsync(subscriberBehaviorId, subscribedBehaviorId, notificationName, topicPattern, false);

    private async Task ChangeOpenAsync(BehaviorId subscriber, string name, string pattern, bool subscribe)
    {
        OpenNotificationRelay.ValidateName(name);
        NotificationTopics.ValidatePattern(pattern);
        var id = OpenNotificationRelay.GetId(name);
        if (!behaviorLocator.TryLocateBehavior(id, out var behavior))
            throw new InvalidOperationException($"Cannot locate notification relay {id}.");
        using (behavior)
        {
            var initialization = await behavior.SendAsync(new Initialize());
            if (initialization.Status is not EventStatus.Initialized and not EventStatus.NotInitialized)
                throw new InvalidOperationException($"Notification relay {id} initialization returned {initialization.Status}.");
            object request = subscribe
                ? new Subscribe { BehaviorId = subscriber, NotificationNames = [name], TopicPattern = pattern }
                : new Unsubscribe { BehaviorId = subscriber, NotificationNames = [name], TopicPattern = pattern };
            var result = await behavior.SendAsync(request);
            if (result.Status != EventStatus.Consumed)
                throw new InvalidOperationException($"Notification relay {id} subscription returned {result.Status}.");
        }
    }

    private async Task ChangePublisherAsync(BehaviorId subscriber, BehaviorId publisher, string name, string pattern, bool subscribe)
    {
        OpenNotificationRelay.ValidateName(name);
        NotificationTopics.ValidatePattern(pattern);
        if (!behaviorLocator.TryLocateBehavior(publisher, out var behavior))
            throw new InvalidOperationException($"Cannot locate publisher {publisher}.");
        using (behavior)
        {
            object request = subscribe
                ? new Subscribe { BehaviorId = subscriber, NotificationNames = [name], TopicPattern = pattern }
                : new Unsubscribe { BehaviorId = subscriber, NotificationNames = [name], TopicPattern = pattern };
            var result = await behavior.SendAsync(request);
            if (result.Status != EventStatus.Consumed)
                throw new InvalidOperationException($"Subscription request to {publisher} returned {result.Status}.");
        }
    }

    private static bool IsStatelessAction(IServiceProvider services, BehaviorId id, StateflowsContext context)
    {
        var register = services.GetService<ActionsRegister>();
        if (register == null)
            return false;
        var version = context.Version;
        if (context.ExecutionTriggerHolder is { } trigger &&
            !BehaviorVersionSelection.TrySelect(trigger.Headers, version, out version))
            return false;
        var key = version == 0 ? $"{id.Name}.current" : $"{id.Name}.{version}";
        return register.Actions.TryGetValue(key, out var model) &&
            model.BehaviorClassType == id.Type && model.IsStateless;
    }

    internal static async Task HandleSubscriptionAsync(StateflowsContext context, Subscribe request, IServiceProvider services, bool stateless = false)
    {
        var notificationStorage = services.GetRequiredService<IStateflowsNotificationsStorage>();
        var scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        var logger = services.GetRequiredService<ILogger<StateflowsSubscriber>>();
        var replay = new Dictionary<Guid, EventHolder>();
        NotificationTopics.ValidatePattern(request.TopicPattern);
        foreach (var name in request.NotificationNames)
            OpenNotificationRelay.ValidateName(name);
        async Task<bool> UpdateAsync(StateflowsContext routing, IStateflowsNotificationsStorage activeStorage)
        {
            var membership = stateless ? routing : context;
            foreach (var name in request.NotificationNames.Distinct())
            {
                if (membership.HasSubscriber(request.BehaviorId, name, request.TopicPattern))
                    continue;
                await SeedRetentionAsync(activeStorage, routing, context.Id, name);
                membership.AddSubscribers(request.BehaviorId, [name], request.TopicPattern);
                var holder = NotificationRetention.GetOrCreate(routing).Find(name, request.TopicPattern);
                if (holder != null)
                    replay[holder.Id] = StateflowsJsonConverter.Clone(holder);
            }
            return true;
        }
        if ((context.Id.Type == StateMachineClass.Type && context.Id.Name == OpenNotificationRelay.DefinitionName) ||
            services.GetRequiredService<IStateflowsSubscriber>() is not StateflowsSubscriber)
        {
            var gate = contextGates.GetValue(context, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try { await UpdateAsync(context, notificationStorage); }
            finally { gate.Release(); }
        }
        else if (!stateless)
        {
            var gate = contextGates.GetValue(context, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                await PublisherNotificationState.ExecuteAsync(services.GetRequiredService<IStateflowsStorage>(),
                    services.GetRequiredService<IStateflowsLock>(), context.Id, context, false,
                    routing => UpdateAsync(routing, notificationStorage));
            }
            finally { gate.Release(); }
        }
        else
        {
            var factory = services.GetRequiredService<IServiceScopeFactory>();
            ContextExecution.AfterCommit(async () =>
            {
                await using var scope = factory.CreateAsyncScope();
                await PublisherNotificationState.ExecuteAsync(scope.ServiceProvider.GetRequiredService<IStateflowsStorage>(),
                    scope.ServiceProvider.GetRequiredService<IStateflowsLock>(), context.Id, context, true,
                    routing => UpdateAsync(routing, scope.ServiceProvider.GetRequiredService<IStateflowsNotificationsStorage>()));
                foreach (var holder in replay.Values)
                    _ = DeliverAsync(scopeFactory, logger, request.BehaviorId, holder);
            });
            return;
        }
        Task DispatchAsync()
        {
            foreach (var holder in replay.Values)
                _ = DeliverAsync(scopeFactory, logger, request.BehaviorId, holder);
            return Task.CompletedTask;
        }
        if (!PublicationScope.TryDispatch(DispatchAsync))
            await DispatchAsync();
    }

    internal static async Task HandleUnsubscriptionAsync(StateflowsContext context, Unsubscribe request, IServiceProvider services, bool stateless = false)
    {
        NotificationTopics.ValidatePattern(request.TopicPattern);
        foreach (var name in request.NotificationNames)
            OpenNotificationRelay.ValidateName(name);
        if (!stateless || services.GetRequiredService<IStateflowsSubscriber>() is not StateflowsSubscriber)
            context.RemoveSubscribers(request.BehaviorId, request.NotificationNames, request.TopicPattern);
        else
        {
            var factory = services.GetRequiredService<IServiceScopeFactory>();
            ContextExecution.AfterCommit(async () =>
            {
                await using var scope = factory.CreateAsyncScope();
                await PublisherNotificationState.ExecuteAsync(scope.ServiceProvider.GetRequiredService<IStateflowsStorage>(),
                    scope.ServiceProvider.GetRequiredService<IStateflowsLock>(), context.Id, context, true, routing =>
                {
                    routing.RemoveSubscribers(request.BehaviorId, request.NotificationNames, request.TopicPattern);
                    return Task.FromResult(true);
                });
            });
        }
    }

    internal static async Task ResetPublisherStateAfterCommitAsync(StateflowsContext context, IServiceProvider services)
    {
        if (services.GetRequiredService<IStateflowsSubscriber>() is not StateflowsSubscriber ||
            (context.Id.Type == StateMachineClass.Type && context.Id.Name == OpenNotificationRelay.DefinitionName))
            return;
        var factory = services.GetRequiredService<IServiceScopeFactory>();
        var id = context.Id;
        var sequence = await PublisherNotificationState.ReadSequenceAsync(services.GetRequiredService<IStateflowsStorage>(),
            services.GetRequiredService<IStateflowsLock>(), id);
        ContextExecution.AfterCommit(async () =>
        {
            await using var scope = factory.CreateAsyncScope();
            await PublisherNotificationState.ResetAsync(scope.ServiceProvider.GetRequiredService<IStateflowsStorage>(),
                scope.ServiceProvider.GetRequiredService<IStateflowsLock>(), id, sequence);
        });
    }
}
