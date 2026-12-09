using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Stateflows.Common.Context;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Subscription;

internal sealed class NotificationRetention
{
    private const string Key = "$stateflows.notification-retention.v1";

    public NotificationRetention() { }

    public long Sequence { get; set; }
    public Dictionary<string, Dictionary<string, RetainedNotification>> Notifications { get; set; } = [];
    public HashSet<string> SeededNames { get; set; } = [];

    public static NotificationRetention GetOrCreate(StateflowsContext context)
    {
        if (context.Values.TryGetValue(Key, out var value) && value is NotificationRetention retention)
            return retention;
        var result = new NotificationRetention();
        context.Values[Key] = result;
        return result;
    }

    internal static async Task SeedAsync(IStateflowsNotificationsStorage storage, StateflowsContext context, BehaviorId owner, string name)
    {
        var retention = GetOrCreate(context);
        if (retention.SeededNames.Contains(name))
            return;
        var previous = storage is ITopicNotificationsStorage topicStorage
            ? await topicStorage.GetRetainedNotificationsAsync(owner, name)
            : await storage.GetNotificationsAsync(owner, [name], DateTime.MaxValue);
        foreach (var notification in previous.Where(n => n.Retained && !Expired(n)))
            retention.Add(notification);
        retention.SeededNames.Add(name);
    }

    public static void CopyFrom(StateflowsContext source, StateflowsContext target)
    {
        if (source.Values.TryGetValue(Key, out var value) && value is NotificationRetention retention)
            target.Values[Key] = Stateflows.Common.Utilities.StateflowsJsonConverter.Clone(retention);
    }

    public static long CurrentSequence(StateflowsContext context)
        => context.Values.TryGetValue(Key, out var value) && value is NotificationRetention retention
            ? retention.Sequence : 0;

    public static void ClearThrough(StateflowsContext context, long sequence)
    {
        if (!context.Values.TryGetValue(Key, out var value) || value is not NotificationRetention retention)
            return;
        foreach (var name in retention.Notifications.Keys.ToArray())
        {
            var topics = retention.Notifications[name];
            foreach (var topic in topics.Where(item => item.Value.Sequence <= sequence).Select(item => item.Key).ToArray())
                topics.Remove(topic);
            if (topics.Count == 0)
                retention.Notifications.Remove(name);
        }
    }

    public static string Topic(EventHolder holder)
    {
        var topic = EventHeaderValues.Get<string>(holder.Headers, EventHeaderNames.Topic) ?? "";
        NotificationTopics.ValidateTopic(topic);
        return topic;
    }

    public void Add(EventHolder holder)
    {
        if (!holder.Retained)
            return;
        if (!Notifications.TryGetValue(holder.Name, out var topics))
            Notifications[holder.Name] = topics = [];
        topics[Topic(holder)] = new RetainedNotification { Sequence = ++Sequence, Holder = holder };
    }

    public EventHolder? Find(string name, string pattern)
    {
        if (!Notifications.TryGetValue(name, out var topics))
            return null;
        var matcher = NotificationTopics.ParsePattern(pattern);
        return topics
            .Where(item => matcher.MatchesTopic(item.Key) && !Expired(item.Value.Holder))
            .OrderByDescending(item => item.Value.Sequence)
            .Select(item => item.Value.Holder)
            .FirstOrDefault();
    }

    public static bool Expired(EventHolder holder)
        => holder.TimeToLive > 0 && holder.SentAt.ToUniversalTime().AddSeconds(holder.TimeToLive) <= DateTime.UtcNow;
}

internal sealed class RetainedNotification
{
    public RetainedNotification() { }

    public long Sequence { get; set; }
    public EventHolder Holder { get; set; } = null!;
}
