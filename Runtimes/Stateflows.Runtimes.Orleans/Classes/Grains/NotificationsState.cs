using Stateflows.Common;
using Stateflows.Common.Utilities;

namespace Stateflows;

/// <summary>
/// Durable state of a publisher's subscriptions grain: notification history, subscriptions and pending deliveries
/// are stored together so that publication is committed atomically.
/// </summary>
[GenerateSerializer]
[Alias("Stateflows.NotificationsState")]
internal sealed class NotificationsState
{
    /// <summary>
    /// Version 1 used <see cref="Subscriptions"/> and <see cref="LatestRetained"/> only. Version 2 stores memberships in
    /// <see cref="PatternSubscriptions"/> and retained values in <see cref="LatestRetainedByTopic"/>.
    /// </summary>
    public const int CurrentVersion = 2;

    [Id(0)]
    public int Version { get; set; } = CurrentVersion;

    [Id(1)]
    public long LastSequence { get; set; }

    /// <summary>
    /// Unexpired positive-TTL history and latest retained values, ordered by <see cref="StoredNotification.Sequence"/>.
    /// </summary>
    [Id(2)]
    public List<StoredNotification> History { get; set; } = [];

    /// <summary>
    /// Version 1 only: subscriber behavior grain key -> subscribed notification names. Migrated to
    /// <see cref="PatternSubscriptions"/> with the <c>"*"</c> pattern and cleared.
    /// </summary>
    [Id(3)]
    public Dictionary<string, HashSet<string>> Subscriptions { get; set; } = [];

    /// <summary>
    /// Subscriber behavior grain key -> ordered pending deliveries.
    /// </summary>
    [Id(4)]
    public Dictionary<string, List<PendingDelivery>> Pending { get; set; } = [];

    /// <summary>
    /// Set when legacy retainedNotificationsState/subscriptionsState records were imported.
    /// </summary>
    [Id(5)]
    public bool LegacyMigrated { get; set; }

    /// <summary>
    /// Notification name -> sequence of the latest retained notification. Older retained notifications are never
    /// served as retained, even when the latest one has expired.
    /// </summary>
    [Id(6)]
    public Dictionary<string, long> LatestRetained { get; set; } = [];

    // Id(7) is retired (unreleased subscriber-keyed topic layout) and must not be reused.

    /// <summary>Notification name -> concrete topic -> latest retained sequence.</summary>
    [Id(8)]
    public Dictionary<string, Dictionary<string, long>> LatestRetainedByTopic { get; set; } = [];

    /// <summary>
    /// Notification name -> exact (non-canonicalized) topic pattern -> subscriber behavior grain keys.
    /// </summary>
    [Id(9)]
    public Dictionary<string, Dictionary<string, HashSet<string>>> PatternSubscriptions { get; set; } = [];

    [Id(10)]
    public Dictionary<Guid, DateTime> SystemEventReceipts { get; set; } = [];

    [Flags]
    internal enum Collections
    {
        None = 0,
        History = 1,
        Subscriptions = 2,
        Pending = 4,
        LatestRetained = 8,
        PatternSubscriptions = 16,
        LatestRetainedByTopic = 32,
    }

    // Unselected collections are shared and must not be mutated by the candidate.
    // A subscriber key limits nested set/list copying of Subscriptions/Pending to that subscriber.
    // PatternSubscriptions copies only the outer map; nested buckets are copied on write, see GetWritableSubscribers.
    public NotificationsState Clone(Collections collections, string? subscriberKey = null)
        => new()
        {
            Version = Version,
            LastSequence = LastSequence,
            // StoredNotification and PendingDelivery are treated as immutable, so shallow item copies are sufficient
            History = collections.HasFlag(Collections.History) ? [..History] : History,
            Subscriptions = collections.HasFlag(Collections.Subscriptions)
                ? Subscriptions.ToDictionary(p => p.Key,
                    p => subscriberKey == null || p.Key == subscriberKey ? new HashSet<string>(p.Value) : p.Value)
                : Subscriptions,
            Pending = collections.HasFlag(Collections.Pending)
                ? Pending.ToDictionary(p => p.Key,
                    p => subscriberKey == null || p.Key == subscriberKey ? new List<PendingDelivery>(p.Value) : p.Value)
                : Pending,
            LegacyMigrated = LegacyMigrated,
            LatestRetained = collections.HasFlag(Collections.LatestRetained)
                ? new Dictionary<string, long>(LatestRetained) : LatestRetained,
            PatternSubscriptions = collections.HasFlag(Collections.PatternSubscriptions)
                ? new Dictionary<string, Dictionary<string, HashSet<string>>>(PatternSubscriptions)
                : PatternSubscriptions,
            LatestRetainedByTopic = collections.HasFlag(Collections.LatestRetainedByTopic)
                ? LatestRetainedByTopic.ToDictionary(p => p.Key, p => new Dictionary<string, long>(p.Value))
                : LatestRetainedByTopic,
            SystemEventReceipts = SystemEventReceipts,
        };

    /// <summary>
    /// Returns the candidate's subscriber set of a pattern bucket, copying buckets still shared with
    /// <paramref name="source"/> (the state this candidate was cloned from with <see cref="Collections.PatternSubscriptions"/>).
    /// </summary>
    public HashSet<string> GetWritableSubscribers(NotificationsState source, string name, string pattern)
    {
        if (ReferenceEquals(PatternSubscriptions, source.PatternSubscriptions))
            throw new InvalidOperationException("Pattern subscriptions were not copied for this candidate.");

        source.PatternSubscriptions.TryGetValue(name, out var sourcePatterns);
        if (!PatternSubscriptions.TryGetValue(name, out var patterns))
            PatternSubscriptions[name] = patterns = [];
        else if (ReferenceEquals(patterns, sourcePatterns))
            PatternSubscriptions[name] = patterns = new Dictionary<string, HashSet<string>>(patterns);

        if (!patterns.TryGetValue(pattern, out var subscribers))
            patterns[pattern] = subscribers = [];
        else if (sourcePatterns != null && sourcePatterns.TryGetValue(pattern, out var sourceSubscribers) &&
                 ReferenceEquals(subscribers, sourceSubscribers))
            patterns[pattern] = subscribers = new HashSet<string>(subscribers);

        return subscribers;
    }

    /// <summary>Removes one exact membership from the candidate, dropping empty buckets.</summary>
    public bool RemoveSubscriber(NotificationsState source, string name, string pattern, string subscriberKey)
    {
        if (!PatternSubscriptions.TryGetValue(name, out var current) ||
            !current.TryGetValue(pattern, out var currentSubscribers) ||
            !currentSubscribers.Contains(subscriberKey))
            return false;

        var subscribers = GetWritableSubscribers(source, name, pattern);
        subscribers.Remove(subscriberKey);
        if (subscribers.Count == 0)
        {
            var patterns = PatternSubscriptions[name];
            patterns.Remove(pattern);
            if (patterns.Count == 0)
                PatternSubscriptions.Remove(name);
        }

        return true;
    }
}

[GenerateSerializer]
[Alias("Stateflows.StoredNotification")]
internal sealed class StoredNotification
{
    [Id(0)]
    public long Sequence { get; set; }

    [Id(1)]
    public OrleansEventHolder Notification { get; set; }

    public DateTime? ExpiresAtUtc
        => Notification.TimeToLive > 0
            ? Notification.SentAt.ToUniversalTime().AddSeconds(Notification.TimeToLive)
            : null;

    public bool IsExpired(DateTime nowUtc)
        => ExpiresAtUtc is { } expiresAt && expiresAt <= nowUtc;
}

[GenerateSerializer]
[Alias("Stateflows.PendingDelivery")]
internal sealed class PendingDelivery
{
    [Id(0)]
    public Guid DeliveryId { get; set; }

    /// <summary>
    /// Sequence of the referenced <see cref="StoredNotification"/>.
    /// </summary>
    [Id(1)]
    public long Sequence { get; set; }

    [Id(2)]
    public string Name { get; set; } = string.Empty;

    [Id(3)]
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// Single delivery handed to a delivery worker; <see cref="Notification"/> keeps the original notification identifier.
/// </summary>
[GenerateSerializer]
[Alias("Stateflows.NotificationDelivery")]
internal struct NotificationDelivery
{
    [Id(0)]
    public Guid DeliveryId { get; set; }

    [Id(1)]
    public OrleansEventHolder Notification { get; set; }
}

internal static class NotificationDeliveryStatuses
{
    /// <summary>
    /// Statuses that complete a delivery; any other status (and any exception) is retried.
    /// </summary>
    public static bool IsAcknowledged(EventStatus status)
        => status is EventStatus.Initialized
            or EventStatus.Deferred
            or EventStatus.Consumed
            or EventStatus.Forwarded
            or EventStatus.NotConsumed
            or EventStatus.Invalid
            or EventStatus.Duplicated;
}
