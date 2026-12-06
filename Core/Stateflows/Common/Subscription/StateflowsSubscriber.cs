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
using Stateflows.Systems.Events;

namespace Stateflows.Common.Subscription;

internal class StateflowsSubscriber(
    IBehaviorLocator behaviorLocator,
    INotificationsHub notificationsHub,
    IStateflowsStorage storage,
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
            var holder = notificationEvent.ToEventHolder(headers, publisherBehaviorId);
            holder.SentAt = DateTime.Now;
            holder.TimeToLive = EventHeaderValues.GetInt32(holder.Headers, EventHeaderNames.TimeToLive);
            holder.Retained = EventHeaderValues.IsEnabled(holder.Headers, EventHeaderNames.Retain);

            using var context = new BehaviorActionContext(senderContext, serviceProvider);
            await commonInterceptor.NotificationPublishedAsync(senderContext, context, notificationEvent, holder.Headers);
            var globalPublish = EventHeaderValues.IsEnabled(holder.Headers, EventHeaderNames.GlobalPublish);
            OpenNotificationRelay.ValidateName(holder.Name);
            var topic = NotificationRetention.Topic(holder);
            var snapshot = StateflowsJsonConverter.Clone(holder);

            var localPublisher = publisherBehaviorId == senderContext.Id;
            var publisherContext = localPublisher ? senderContext
                : StateflowsJsonConverter.Clone(await storage.HydrateAsync(publisherBehaviorId));
            var stateless = IsStatelessAction(serviceProvider, publisherBehaviorId, publisherContext);
            BehaviorId[] subscribers;
            if (stateless)
                subscribers = (await PublisherNotificationState.RequestAsync(behaviorLocator,
                    new PublisherNotifications
                    {
                        Publisher = publisherBehaviorId,
                        Seed = PublisherNotificationState.Seed(publisherContext),
                        IncludeMembership = true,
                        Operation = PublisherNotificationOperation.Publish,
                        Notification = snapshot
                    })).Subscribers;
            else
            {
                var gate = contextGates.GetValue(publisherContext, _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync();
                try
                {
                    if (snapshot.Retained)
                    {
                        await PublisherNotificationState.RequestAsync(behaviorLocator,
                            new PublisherNotifications
                            {
                                Publisher = publisherBehaviorId,
                                Seed = PublisherNotificationState.Seed(publisherContext),
                                Operation = PublisherNotificationOperation.Publish,
                                Notification = snapshot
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
                    _ = NotificationDelivery.SendAsync(scopeFactory, logger, id, snapshot);
                await Task.WhenAll(notificationsHub.PublishAsync(snapshot),
                    globalPublish ? RouteOpenAsync(snapshot) : Task.CompletedTask);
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
            throw new InvalidOperationException($"Cannot locate open notification dispatcher {id}.");
        using (behavior)
        {
            var result = await behavior.SendAsync(new DispatchNotifications { Notifications = [snapshot] });
            if (result.Status != EventStatus.Consumed)
                throw new InvalidOperationException($"Publication to open notification dispatcher {id} returned {result.Status}.");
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
            throw new InvalidOperationException($"Cannot locate open notification dispatcher {id}.");
        using (behavior)
        {
            object request = subscribe
                ? new Subscribe { BehaviorId = subscriber, NotificationNames = [name], TopicPattern = pattern }
                : new Unsubscribe { BehaviorId = subscriber, NotificationNames = [name], TopicPattern = pattern };
            var result = await behavior.SendAsync(request);
            if (result.Status != EventStatus.Consumed)
                throw new InvalidOperationException($"Subscription request to open notification dispatcher {id} returned {result.Status}.");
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
                await NotificationRetention.SeedAsync(activeStorage, routing, context.Id, name);
                membership.AddSubscribers(request.BehaviorId, [name], request.TopicPattern);
                var holder = NotificationRetention.GetOrCreate(routing).Find(name, request.TopicPattern);
                if (holder != null)
                    replay[holder.Id] = StateflowsJsonConverter.Clone(holder);
            }
            return true;
        }
        if (services.GetRequiredService<IStateflowsSubscriber>() is not StateflowsSubscriber)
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
                var names = request.NotificationNames.Distinct()
                    .Where(name => !context.HasSubscriber(request.BehaviorId, name, request.TopicPattern)).ToArray();
                if (names.Length != 0)
                {
                    var response = await PublisherNotificationState.RequestAsync(services.GetRequiredService<IBehaviorLocator>(),
                        new PublisherNotifications
                        {
                            Publisher = context.Id,
                            Seed = PublisherNotificationState.Seed(context),
                            Operation = PublisherNotificationOperation.Subscribe,
                            Subscription = new Subscribe
                            {
                                BehaviorId = request.BehaviorId,
                                NotificationNames = names.ToList(),
                                TopicPattern = request.TopicPattern
                            }
                        });
                    context.AddSubscribers(request.BehaviorId, names, request.TopicPattern);
                    foreach (var holder in response.Replay)
                        replay[holder.Id] = holder;
                }
            }
            finally { gate.Release(); }
        }
        else
        {
            var factory = services.GetRequiredService<IServiceScopeFactory>();
            ContextExecution.AfterCommit(async () =>
            {
                await using var scope = factory.CreateAsyncScope();
                var response = await PublisherNotificationState.RequestAsync(scope.ServiceProvider.GetRequiredService<IBehaviorLocator>(),
                    new PublisherNotifications
                    {
                        Publisher = context.Id,
                        Seed = PublisherNotificationState.Seed(context),
                        IncludeMembership = true,
                        Operation = PublisherNotificationOperation.Subscribe,
                        Subscription = request
                    });
                foreach (var holder in response.Replay)
                    replay[holder.Id] = holder;
                foreach (var holder in replay.Values)
                    _ = NotificationDelivery.SendAsync(scopeFactory, logger, request.BehaviorId, holder);
            });
            return;
        }
        Task DispatchAsync()
        {
            foreach (var holder in replay.Values)
                _ = NotificationDelivery.SendAsync(scopeFactory, logger, request.BehaviorId, holder);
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
                await PublisherNotificationState.RequestAsync(scope.ServiceProvider.GetRequiredService<IBehaviorLocator>(),
                    new PublisherNotifications
                    {
                        Publisher = context.Id,
                        Seed = PublisherNotificationState.Seed(context),
                        IncludeMembership = true,
                        Operation = PublisherNotificationOperation.Unsubscribe,
                        Unsubscription = request
                    });
            });
        }
    }

    internal static async Task ResetPublisherStateAfterCommitAsync(StateflowsContext context, IServiceProvider services)
    {
        if (services.GetRequiredService<IStateflowsSubscriber>() is not StateflowsSubscriber)
            return;
        var factory = services.GetRequiredService<IServiceScopeFactory>();
        var id = context.Id;
        var sequence = await PublisherNotificationState.ReadSequenceAsync(services.GetRequiredService<IBehaviorLocator>(), id);
        ContextExecution.AfterCommit(async () =>
        {
            await using var scope = factory.CreateAsyncScope();
            await PublisherNotificationState.ResetAsync(scope.ServiceProvider.GetRequiredService<IBehaviorLocator>(), id, sequence);
        });
    }
}
