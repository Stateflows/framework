using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Subscription;
using Stateflows.Systems.Events;

namespace Stateflows.Systems.Engine;

internal sealed class Executor(StateflowsContext context, IServiceProvider services)
{
    private const string RetentionInitialized = "$stateflows.publisher-notifications.initialized";
    private const string MembershipInitialized = "$stateflows.publisher-notifications.membership-initialized";

    internal async Task<EventStatus> ProcessAsync(EventHolder holder)
    {
        if (context.Id.Name == OpenNotificationRelay.DefinitionName)
        {
            if (!ValidateDispatcherCommand(context.Id, holder.BoxedPayload))
                return EventStatus.Rejected;
            switch (holder.BoxedPayload)
            {
                case DispatchNotifications dispatch:
                    foreach (var notification in dispatch.Notifications)
                    {
                        var topic = NotificationRetention.Topic(notification);
                        if (notification.Retained)
                        {
                            await SeedRetentionAsync(context.Id, notification.Name);
                            NotificationRetention.GetOrCreate(context).Add(notification);
                        }
                        var subscribers = context.GetSubscribers(notification.Name, topic);
                        ContextExecution.AfterCommit(() => DeliverAsync(subscribers, notification));
                    }
                    return EventStatus.Consumed;
                case Subscribe subscribe:
                    foreach (var name in subscribe.NotificationNames.Distinct())
                    {
                        if (context.HasSubscriber(subscribe.BehaviorId, name, subscribe.TopicPattern))
                            continue;
                        await SeedRetentionAsync(context.Id, name);
                        context.AddSubscribers(subscribe.BehaviorId, [name], subscribe.TopicPattern);
                        var replay = NotificationRetention.GetOrCreate(context).Find(name, subscribe.TopicPattern);
                        if (replay != null)
                            ContextExecution.AfterCommit(() => DeliverAsync([subscribe.BehaviorId], replay));
                    }
                    return EventStatus.Consumed;
                case Unsubscribe unsubscribe:
                    context.RemoveSubscribers(unsubscribe.BehaviorId, unsubscribe.NotificationNames, unsubscribe.TopicPattern);
                    return EventStatus.Consumed;
                default:
                    return EventStatus.Rejected;
            }
        }

        if (holder.BoxedPayload is not PublisherNotifications request)
            return EventStatus.Rejected;
        if (PublisherNotificationState.GetId(request.Publisher) != context.Id)
            throw new ArgumentException("The request does not belong to this publisher dispatcher.");
        var result = new PublisherNotificationsResult();
        if (request.Operation is not PublisherNotificationOperation.ReadSequence and not PublisherNotificationOperation.Reset)
            Initialize(request);
        switch (request.Operation)
        {
            case PublisherNotificationOperation.Publish:
                var notification = request.Notification ?? throw new ArgumentException("A publication is required.");
                var topic = NotificationRetention.Topic(notification);
                if (notification.Retained)
                {
                    await SeedRetentionAsync(request.Publisher, notification.Name);
                    NotificationRetention.GetOrCreate(context).Add(notification);
                }
                result.Subscribers = context.GetSubscribers(notification.Name, topic);
                break;
            case PublisherNotificationOperation.Subscribe:
                var subscribe = request.Subscription ?? throw new ArgumentException("A subscription is required.");
                NotificationTopics.ValidatePattern(subscribe.TopicPattern);
                var replay = new Dictionary<Guid, EventHolder>();
                foreach (var name in subscribe.NotificationNames.Distinct())
                {
                    OpenNotificationRelay.ValidateName(name);
                    if (request.IncludeMembership && context.HasSubscriber(subscribe.BehaviorId, name, subscribe.TopicPattern))
                        continue;
                    await SeedRetentionAsync(request.Publisher, name);
                    if (request.IncludeMembership)
                        context.AddSubscribers(subscribe.BehaviorId, [name], subscribe.TopicPattern);
                    var retained = NotificationRetention.GetOrCreate(context).Find(name, subscribe.TopicPattern);
                    if (retained != null)
                        replay[retained.Id] = retained;
                }
                result.Replay = replay.Values.ToArray();
                break;
            case PublisherNotificationOperation.Unsubscribe:
                var unsubscribe = request.Unsubscription ?? throw new ArgumentException("An unsubscription is required.");
                NotificationTopics.ValidatePattern(unsubscribe.TopicPattern);
                foreach (var name in unsubscribe.NotificationNames)
                    OpenNotificationRelay.ValidateName(name);
                context.RemoveSubscribers(unsubscribe.BehaviorId, unsubscribe.NotificationNames, unsubscribe.TopicPattern);
                break;
            case PublisherNotificationOperation.ReadSequence:
                break;
            case PublisherNotificationOperation.Reset:
                context.Subscribers.Clear();
                context.TopicSubscribers.Clear();
                NotificationRetention.ClearThrough(context, request.Sequence);
                context.Values[RetentionInitialized] = true;
                context.Values[MembershipInitialized] = true;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(request.Operation));
        }
        result.Sequence = NotificationRetention.CurrentSequence(context);
        request.Respond(result);
        return EventStatus.Consumed;
    }

    private void Initialize(PublisherNotifications request)
    {
        var seed = request.Seed;
        if (!context.Values.ContainsKey(RetentionInitialized))
        {
            if (seed != null)
                NotificationRetention.CopyFrom(seed, context);
            context.Values[RetentionInitialized] = true;
        }
        if (request.IncludeMembership && !context.Values.ContainsKey(MembershipInitialized))
        {
            if (seed != null)
            {
                foreach (var (name, subscribers) in seed.Subscribers)
                    foreach (var subscriber in subscribers)
                        context.AddSubscribers(subscriber, [name]);
                foreach (var (name, patterns) in seed.TopicSubscribers)
                    foreach (var (pattern, subscribers) in patterns)
                        foreach (var subscriber in subscribers)
                            context.AddSubscribers(subscriber, [name], pattern);
            }
            context.Values[MembershipInitialized] = true;
        }
    }

    internal static bool ValidateDispatcherCommand(BehaviorId id, object command)
    {
        if (id.Type != BehaviorType.System || id.Name != OpenNotificationRelay.DefinitionName)
            throw new ArgumentException("The target is not an open notification dispatcher.");
        switch (command)
        {
            case DispatchNotifications dispatch:
                foreach (var notification in dispatch.Notifications)
                {
                    if (notification.Name != id.Instance)
                        throw new ArgumentException("The notification does not belong to this dispatcher.");
                    if (!EventHeaderValues.IsEnabled(notification.Headers, EventHeaderNames.GlobalPublish))
                        throw new ArgumentException("The notification is not opted into global publication.");
                    NotificationRetention.Topic(notification);
                }
                return true;
            case Subscribe subscribe:
                ValidateSubscription(id, subscribe.NotificationNames, subscribe.TopicPattern);
                return true;
            case Unsubscribe unsubscribe:
                ValidateSubscription(id, unsubscribe.NotificationNames, unsubscribe.TopicPattern);
                return true;
            default:
                return false;
        }
    }

    private static void ValidateSubscription(BehaviorId id, IEnumerable<string> names, string pattern)
    {
        NotificationTopics.ValidatePattern(pattern);
        foreach (var name in names)
        {
            OpenNotificationRelay.ValidateName(name);
            if (name != id.Instance)
                throw new ArgumentException("The subscription does not belong to this dispatcher.");
        }
    }

    private Task SeedRetentionAsync(BehaviorId owner, string name)
        => NotificationRetention.SeedAsync(services.GetRequiredService<IStateflowsNotificationsStorage>(), context, owner, name);

    private Task DeliverAsync(BehaviorId[] subscribers, EventHolder notification)
    {
        foreach (var subscriber in subscribers)
            NotificationDelivery.Queue(services, subscriber, notification);
        return Task.CompletedTask;
    }
}
