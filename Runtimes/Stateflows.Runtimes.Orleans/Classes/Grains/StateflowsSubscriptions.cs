using Microsoft.Extensions.Logging;
using Stateflows.Common;
using Stateflows.Common.Utilities;
using Stateflows.Interfaces;
using Stateflows.Storage;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;
using Stateflows.Systems.Events;

namespace Stateflows;

/// <summary>
/// Publisher-side notification hub. Durably stores notification history, subscriptions and pending deliveries in
/// a single persistent state; deliveries are performed by <see cref="StateflowsNotificationDelivery"/> workers
/// (one per publisher/subscriber pair) and confirmed back, so this grain never awaits behavior processing.
/// </summary>
internal class StateflowsSubscriptions(
    [StateflowsPersistentState(StateflowsStateNames.Notifications)]
    IPersistentState<NotificationsState> notificationsState,
    [StateflowsPersistentState(StateflowsStateNames.RetainedNotifications)]
    IPersistentState<Dictionary<string, OrleansEventHolder>> retainedNotificationsState,
    [StateflowsPersistentState(StateflowsStateNames.Subscriptions)]
    IPersistentState<Dictionary<string, HashSet<string>>> subscriptionsState,
    IGrainFactory grainFactory,
    ILogger<StateflowsSubscriptions> logger,
    IEnumerable<IStateflowsValidator> validators,
    IStateflowsTenantExecutor tenantExecutor
) : Grain, ISubscriptionsGrain
{
    public const string ReminderName = "Stateflows.Notifications";
    internal static readonly TimeSpan ReminderPeriod = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan WatchExpiration = TimeSpan.FromMinutes(5);
    private const int MaxPendingBatch = 500;

    private sealed class WatchEntry
    {
        public HashSet<string> Names { get; } = [];
        public HashSet<Guid> TopicWatchIds { get; } = [];
        public DateTime LastSeenUtc { get; set; }
        public Task Tail { get; set; } = Task.CompletedTask;
    }

    private readonly Dictionary<IBehaviorGrainObserver, WatchEntry> watches = new();
    private bool reminderRegistered;
    private OrleansEventHolder? systemCommand;

    private NotificationsState State => notificationsState.State;

    public override async Task OnActivateAsync(CancellationToken cancellationToken)
    {
        if (!notificationsState.RecordExists || notificationsState.State == null)
        {
            var state = new NotificationsState();
            if (retainedNotificationsState.RecordExists || subscriptionsState.RecordExists)
            {
                ImportLegacyState(state);
                var subscriberCount = state.Subscriptions.Count;
                Normalize(state);
                // Throws on failure: activation fails and legacy records stay untouched, so nothing is lost
                await EnsureReminderAsync(state);
                await CommitAsync(state);
                logger.LogInformation(
                    "Migrated {RetainedCount} retained notifications and {SubscriberCount} subscribers of {Publisher} to durable notifications state.",
                    state.History.Count, subscriberCount, this.GetPrimaryKeyString());
            }
            else
            {
                notificationsState.State = state;
            }
        }
        else
        {
            if (Normalize(notificationsState.State))
                await CommitAsync(notificationsState.State);
        }

        var cleaned = State.Clone(NotificationsState.Collections.History | NotificationsState.Collections.Pending);
        if (PruneHistory(cleaned, DateTime.UtcNow))
            await CommitAsync(cleaned);

        if (State.LegacyMigrated && (retainedNotificationsState.RecordExists || subscriptionsState.RecordExists))
        {
            await ClearLegacyStateAsync();
        }

        // Committed pending/expiring state without a reminder would be stranded; fail activation if it cannot be repaired
        if (NeedsReminder(State))
        {
            reminderRegistered = await this.GetReminder(ReminderName) != null;
            await EnsureReminderAsync(State);
        }

        KickAllPendingDeliveries();

        await base.OnActivateAsync(cancellationToken);
    }

    private void ImportLegacyState(NotificationsState state)
    {
        state.Version = 1;
        var retained = (retainedNotificationsState.State ?? [])
            .Where(p => !string.IsNullOrEmpty(p.Value.Name))
            .Select(p => p.Value)
            .OrderBy(n => n.SentAt.ToUniversalTime());

        foreach (var notification in retained)
        {
            var stored = new StoredNotification
            {
                Sequence = ++state.LastSequence,
                Notification = notification with { Retained = true }
            };
            state.History.Add(stored);
            state.LatestRetained[notification.Name] = stored.Sequence;
        }

        foreach (var (subscriberKey, names) in subscriptionsState.State ?? [])
        {
            if (names is { Count: > 0 })
            {
                state.Subscriptions[subscriberKey] = new HashSet<string>(names);
            }
        }

        state.LegacyMigrated = true;
    }

    private async Task ClearLegacyStateAsync()
    {
        try
        {
            if (retainedNotificationsState.RecordExists)
            {
                await retainedNotificationsState.ClearStateAsync();
            }

            if (subscriptionsState.RecordExists)
            {
                await subscriptionsState.ClearStateAsync();
            }
        }
        catch (Exception exception)
        {
            // Data is already migrated; clearing is retried on next activation
            logger.LogWarning(exception, "Failed to clear legacy notifications state of {Publisher}.", this.GetPrimaryKeyString());
        }
    }

    private static bool Normalize(NotificationsState state)
    {
        state.History ??= [];
        state.Subscriptions ??= [];
        state.Pending ??= [];
        state.LatestRetained ??= [];
        state.PatternSubscriptions ??= [];
        state.LatestRetainedByTopic ??= [];
        state.SystemEventReceipts ??= [];

        if (state.Version > NotificationsState.CurrentVersion)
            throw new InvalidOperationException($"Unsupported notifications state version {state.Version}.");

        var migrated = state.Version < NotificationsState.CurrentVersion;
        if (migrated)
        {
            // Version 1 memberships mean the "*" pattern
            foreach (var (subscriber, names) in state.Subscriptions)
            {
                foreach (var name in names ?? [])
                {
                    if (!state.PatternSubscriptions.TryGetValue(name, out var patterns))
                        state.PatternSubscriptions[name] = patterns = [];
                    if (!patterns.TryGetValue("*", out var subscribers))
                        patterns["*"] = subscribers = [];
                    subscribers.Add(subscriber);
                }
            }
            state.Subscriptions.Clear();

            foreach (var (name, sequence) in state.LatestRetained)
            {
                if (FindBySequence(state.History, sequence) is { } stored)
                {
                    if (!state.LatestRetainedByTopic.TryGetValue(name, out var topics))
                        state.LatestRetainedByTopic[name] = topics = [];
                    topics[GetTopic(stored.Notification)] = sequence;
                }
            }

            state.Version = NotificationsState.CurrentVersion;
        }

        // Malformed persisted patterns fail activation explicitly instead of being reinterpreted
        foreach (var patterns in state.PatternSubscriptions.Values)
            foreach (var pattern in patterns.Keys)
                NotificationTopics.ValidatePattern(pattern);
        foreach (var topics in state.LatestRetainedByTopic.Values)
            foreach (var topic in topics.Keys)
                NotificationTopics.ValidateTopic(topic);
        return migrated;
    }

    private static string GetTopic(OrleansEventHolder notification)
    {
        if (notification.Headers == null || !notification.Headers.TryGetValue("x-stateflows-topic", out var value))
            return string.Empty;
        var topic = StateflowsJsonConverter.DeserializeObject(value) as string
            ?? throw new ArgumentException("The notification topic header must be a string.");
        NotificationTopics.ValidateTopic(topic);
        return topic;
    }

    private string GetBehaviorGrainKey(OrleansBehaviorId behaviorId)
    {
        var publisher = StateflowsGrainKeys.ParseBehavior(this.GetPrimaryKeyString());
        return StateflowsGrainKeys.ForBehavior(publisher.TenantId, behaviorId);
    }

    private async Task CommitAsync(NotificationsState next)
    {
        if (systemCommand is { } command)
        {
            var now = DateTime.UtcNow;
            next.SystemEventReceipts = State.SystemEventReceipts
                .Where(receipt => receipt.Value > now).ToDictionary();
            next.SystemEventReceipts[command.Id] = command.TimeToLive > 0
                ? command.SentAt.ToUniversalTime().AddSeconds(command.TimeToLive)
                : now.AddHours(1);
        }
        var previous = notificationsState.State;
        notificationsState.State = next;
        try
        {
            await notificationsState.WriteStateAsync();
        }
        catch
        {
            StateflowsOrleansDiagnostics.PersistenceFailed("Stateflows.Notifications");
            notificationsState.State = previous;
            // The provider may have committed before reporting failure; reload on next activation
            DeactivateOnIdle();
            throw;
        }
    }

    public async Task<OrleansRequestResult> ProcessSystemEventAsync(OrleansEventHolder command)
    {
        var identity = StateflowsGrainKeys.ParseBehavior(this.GetPrimaryKeyString());
        using var visibility = BehaviorExecutionVisibility.Enter(identity.BehaviorId);
        var holder = (EventHolder)command;
        if (new StoredNotification { Notification = command }.IsExpired(DateTime.UtcNow))
            return new RequestResult(null, EventStatus.Invalid, new EventValidation(false));
        if (!BehaviorVersionSelection.TrySelect(holder.Headers, 1, out var version) || version is not 0 and not 1)
            return new RequestResult(null, EventStatus.Rejected, new EventValidation(true));
        var deduplicate = !EventHeaderValues.IsEnabled(holder.Headers, EventHeaderNames.NoDeduplication) &&
            !Attribute.IsDefined(holder.PayloadType, typeof(NoDeduplicationAttribute));
        if (deduplicate && State.SystemEventReceipts.TryGetValue(command.Id, out var expires) && expires > DateTime.UtcNow)
            return new RequestResult(null, EventStatus.Duplicated, new EventValidation(true));
        var validation = await holder.ValidateAsync(validators.ToArray());
        if (!validation.IsValid)
        {
            if (deduplicate)
            {
                try
                {
                    systemCommand = command;
                    await CommitAsync(State.Clone(NotificationsState.Collections.None));
                }
                finally
                {
                    systemCommand = null;
                }
            }
            return new RequestResult(null, EventStatus.Invalid, validation);
        }
        try
        {
            if (!Stateflows.Systems.Engine.Executor.ValidateDispatcherCommand(identity.BehaviorId, holder.BoxedPayload))
                return new RequestResult(null, EventStatus.Rejected, validation);
        }
        catch (ArgumentException exception)
        {
            logger.LogError(exception, "Invalid system dispatcher command for {BehaviorId}.", identity.BehaviorId);
            return new RequestResult(null, EventStatus.Failed, validation);
        }
        try
        {
            systemCommand = deduplicate ? command : default(OrleansEventHolder?);
            Exception? failure = null;
            var executed = false;
            await tenantExecutor.ExecuteByTenantAsync(identity.TenantId, async () =>
            {
                try
                {
                    switch (holder.BoxedPayload)
                    {
                        case DispatchNotifications dispatch:
                            await PublishAsync(dispatch.Notifications.Select(n => (OrleansEventHolder)n).ToArray());
                            break;
                        case Subscribe subscribe:
                            await AddTopicSubscriptionAsync(subscribe.BehaviorId, subscribe.NotificationNames.ToArray(), subscribe.TopicPattern);
                            break;
                        case Unsubscribe unsubscribe:
                            await RemoveTopicSubscriptionAsync(unsubscribe.BehaviorId, unsubscribe.NotificationNames.ToArray(), unsubscribe.TopicPattern);
                            break;
                    }
                    if (deduplicate && !State.SystemEventReceipts.ContainsKey(command.Id))
                        await CommitAsync(State.Clone(NotificationsState.Collections.None));
                    executed = true;
                }
                catch (Exception exception)
                {
                    failure = exception;
                    throw;
                }
            });
            if (failure != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            if (!executed)
                throw new InvalidOperationException("The tenant executor did not execute the system dispatcher command.");
            return new RequestResult(null, EventStatus.Consumed, validation);
        }
        finally
        {
            systemCommand = null;
        }
    }

    #region Publication

    public async Task PublishAsync(OrleansEventHolder[] notifications)
    {
        if (notifications == null || notifications.Length == 0)
        {
            return;
        }

        // Validate the entire batch before making any state changes or dispatching anything.
        var topics = notifications.Select(GetTopic).ToArray();
        var nowUtc = DateTime.UtcNow;
        var keepHistory = notifications.Any(n => n.Retained || n.TimeToLive > 0);
        var collections = keepHistory
            ? NotificationsState.Collections.History | NotificationsState.Collections.Pending
            : NotificationsState.Collections.None;
        if (notifications.Any(n => n.Retained))
            collections |= NotificationsState.Collections.LatestRetained | NotificationsState.Collections.LatestRetainedByTopic;
        var next = collections != NotificationsState.Collections.None
            ? State.Clone(collections)
            : systemCommand.HasValue ? State.Clone(NotificationsState.Collections.None) : null;
        var published = new List<StoredNotification>(notifications.Length);
        var subscribersToKick = new HashSet<string>();
        var transient = new Dictionary<string, List<OrleansEventHolder>>();

        for (var index = 0; index < notifications.Length; index++)
        {
            var notification = notifications[index];
            var topic = topics[index];
            if (string.IsNullOrEmpty(notification.Name))
            {
                logger.LogWarning("Skipping notification without name published by {Publisher}.", this.GetPrimaryKeyString());
                continue;
            }

            var stored = new StoredNotification
            {
                Sequence = next != null ? ++next.LastSequence : 0,
                Notification = notification
            };
            var keep = notification.Retained || notification.TimeToLive > 0;
            if (keep)
            {
                next!.History.Add(stored);
                if (notification.Retained)
                {
                    next.LatestRetained[notification.Name] = stored.Sequence;
                    if (!next.LatestRetainedByTopic.TryGetValue(notification.Name, out var retainedTopics))
                        next.LatestRetainedByTopic[notification.Name] = retainedTopics = [];
                    retainedTopics[topic] = stored.Sequence;
                }
            }

            if (stored.IsExpired(nowUtc))
            {
                continue;
            }

            published.Add(stored);
            foreach (var subscriberKey in GetMatchingSubscribers(next ?? State, notification.Name, topic))
            {
                if (keep)
                {
                    AddPending(next!, subscriberKey, stored, nowUtc);
                    subscribersToKick.Add(subscriberKey);
                }
                else
                {
                    if (!transient.TryGetValue(subscriberKey, out var batch))
                        transient[subscriberKey] = batch = [];
                    batch.Add(notification);
                }
            }
        }

        if (next != null)
        {
            if (keepHistory)
                PruneHistory(next, nowUtc);
            // Register first: an orphan reminder is harmless, committed deliveries without a reminder are not
            await EnsureReminderAsync(next);
            await CommitAsync(next);
        }

        NotifyWatchers(published, nowUtc);
        foreach (var (subscriberKey, batch) in transient)
            QueueTransientDelivery(subscriberKey, batch);
        foreach (var subscriberKey in subscribersToKick)
        {
            KickDelivery(subscriberKey);
        }
    }

    public Task<OrleansEventHolder[]> GetNotificationsAsync(DateTime? since, string[] notificationNames)
    {
        var names = ValidateNames(notificationNames);
        return Task.FromResult(Query(State, names, since, DateTime.UtcNow).Select(s => s.Notification).ToArray());
    }

    private static List<StoredNotification> Query(NotificationsState state, IReadOnlyCollection<string> names, DateTime? since, DateTime nowUtc, string pattern = "*")
    {
        var result = new SortedDictionary<long, StoredNotification>();
        if (names.Count == 0)
        {
            return [];
        }

        foreach (var name in names)
        {
            StoredNotification? latest = null;
            if (state.LatestRetainedByTopic.TryGetValue(name, out var topics))
            {
                foreach (var (topic, sequence) in topics)
                {
                    if (NotificationTopics.Matches(pattern, topic) &&
                        FindBySequence(state.History, sequence) is { } retained &&
                        !retained.IsExpired(nowUtc) &&
                        (latest == null || retained.Sequence > latest.Sequence))
                        latest = retained;
                }
            }
            if (latest != null)
                result[latest.Sequence] = latest;
        }

        if (since != null)
        {
            var sinceUtc = since.Value.ToUniversalTime();
            var nameSet = names as ISet<string> ?? names.ToHashSet();
            foreach (var stored in state.History)
            {
                if (nameSet.Contains(stored.Notification.Name) &&
                    stored.Notification.SentAt.ToUniversalTime() >= sinceUtc &&
                    !stored.IsExpired(nowUtc) &&
                    NotificationTopics.Matches(pattern, GetTopic(stored.Notification)))
                {
                    result[stored.Sequence] = stored;
                }
            }
        }

        return result.Values.DistinctBy(s => s.Notification.Id).ToList();
    }

    /// <summary>
    /// Evaluates each distinct pattern bucket of the notification name once and unions its subscribers,
    /// so a subscriber matched by overlapping patterns gets a single delivery.
    /// </summary>
    private static HashSet<string> GetMatchingSubscribers(NotificationsState state, string name, string topic)
    {
        var result = new HashSet<string>();
        if (state.PatternSubscriptions.TryGetValue(name, out var buckets))
        {
            foreach (var (pattern, subscribers) in buckets)
            {
                if (subscribers.Count > 0 && NotificationTopics.Matches(pattern, topic))
                    result.UnionWith(subscribers);
            }
        }

        return result;
    }

    private static bool IsSubscribed(NotificationsState state, string subscriberKey, OrleansEventHolder notification)
    {
        if (!state.PatternSubscriptions.TryGetValue(notification.Name, out var buckets))
            return false;

        string? topic = null;
        foreach (var (pattern, subscribers) in buckets)
        {
            if (subscribers.Contains(subscriberKey) &&
                NotificationTopics.Matches(pattern, topic ??= GetTopic(notification)))
                return true;
        }

        return false;
    }

    private static StoredNotification? FindBySequence(List<StoredNotification> history, long sequence)
    {
        int low = 0, high = history.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var current = history[middle].Sequence;
            if (current == sequence)
            {
                return history[middle];
            }

            if (current < sequence)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return null;
    }

    private static HashSet<string> ValidateNames(string[] notificationNames)
    {
        ArgumentNullException.ThrowIfNull(notificationNames);
        if (notificationNames.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Notification names must be nonempty and not whitespace.", nameof(notificationNames));
        }

        return notificationNames.ToHashSet();
    }

    private static void AddPending(NotificationsState state, string subscriberKey, StoredNotification stored, DateTime nowUtc)
    {
        if (!state.Pending.TryGetValue(subscriberKey, out var pending))
        {
            pending = [];
            state.Pending.Add(subscriberKey, pending);
        }
        else if (pending.Any(p => p.Sequence == stored.Sequence))
        {
            return;
        }

        pending.Add(new PendingDelivery
        {
            DeliveryId = Guid.NewGuid(),
            Sequence = stored.Sequence,
            Name = stored.Notification.Name,
            CreatedAtUtc = nowUtc
        });
    }

    private static bool PruneHistory(NotificationsState state, DateTime nowUtc)
    {
        var removed = state.History.RemoveAll(s => s.IsExpired(nowUtc) ||
            (!s.Notification.Retained && s.Notification.TimeToLive <= 0) ||
            (s.Notification.Retained &&
                (!state.LatestRetainedByTopic.TryGetValue(s.Notification.Name, out var topics) ||
                 topics.GetValueOrDefault(GetTopic(s.Notification)) != s.Sequence))) > 0;
        if (!removed && state.Pending.Count == 0)
        {
            return false;
        }

        var changed = removed;
        foreach (var subscriberKey in state.Pending.Keys.ToArray())
        {
            var pending = state.Pending[subscriberKey];
            if (pending.RemoveAll(p => FindBySequence(state.History, p.Sequence) == null) > 0)
            {
                changed = true;
            }

            if (pending.Count == 0)
            {
                state.Pending.Remove(subscriberKey);
                changed = true;
            }
        }

        // LatestRetained intentionally keeps sequences of expired entries so older retained ones are never revived
        return changed;
    }

    private static bool NeedsReminder(NotificationsState state)
        => state.Pending.Count > 0 || state.History.Any(s => s.Notification.TimeToLive > 0);

    /// <summary>
    /// Ensures the reminder exists when <paramref name="candidate"/> state requires it. Must be called before
    /// committing the candidate state; throws if registration fails so the caller does not commit.
    /// </summary>
    private async Task EnsureReminderAsync(NotificationsState candidate)
    {
        if (reminderRegistered || !NeedsReminder(candidate))
        {
            return;
        }

        try
        {
            await this.RegisterOrUpdateReminder(ReminderName, ReminderPeriod, ReminderPeriod);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to register notifications reminder of {Publisher}; retrying.", this.GetPrimaryKeyString());
            try
            {
                await this.RegisterOrUpdateReminder(ReminderName, ReminderPeriod, ReminderPeriod);
            }
            catch (Exception retryException)
            {
                StateflowsOrleansDiagnostics.ReminderFailed("notifications.register");
                logger.LogError(retryException,
                    "Failed to register notifications reminder of {Publisher}; state change is not committed.",
                    this.GetPrimaryKeyString());
                throw;
            }
        }

        reminderRegistered = true;
    }

    public async Task ReceiveReminder(string reminderName, TickStatus status)
    {
        if (reminderName != ReminderName)
        {
            return;
        }

        reminderRegistered = true;
        var nowUtc = DateTime.UtcNow;
        var next = State.Clone(NotificationsState.Collections.History | NotificationsState.Collections.Pending);
        if (PruneHistory(next, nowUtc))
        {
            try
            {
                await CommitAsync(next);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to remove expired notifications of {Publisher}.", this.GetPrimaryKeyString());
                return;
            }
        }

        KickAllPendingDeliveries();

        if (!NeedsReminder(State))
        {
            try
            {
                var reminder = await this.GetReminder(ReminderName);
                if (reminder != null)
                {
                    await this.UnregisterReminder(reminder);
                }

                reminderRegistered = false;
            }
            catch (Exception exception)
            {
                StateflowsOrleansDiagnostics.ReminderFailed("notifications.unregister");
                logger.LogWarning(exception, "Failed to unregister notifications reminder of {Publisher}.", this.GetPrimaryKeyString());
            }
        }
    }

    #endregion

    #region Subscriptions

    public Task AddSubscriptionAsync(OrleansBehaviorId behaviorId, string[] notificationNames, DateTime? replayNotificationsSince = null)
        => AddTopicSubscriptionWithReplayAsync(behaviorId, notificationNames, "*", replayNotificationsSince);

    public Task AddTopicSubscriptionAsync(OrleansBehaviorId behaviorId, string[] notificationNames, string topicPattern)
        => AddTopicSubscriptionWithReplayAsync(behaviorId, notificationNames, topicPattern, null);

    public async Task AddTopicSubscriptionWithReplayAsync(OrleansBehaviorId behaviorId, string[] notificationNames, string topicPattern, DateTime? replayNotificationsSince)
    {
        NotificationTopics.ValidatePattern(topicPattern);
        var names = ValidateNames(notificationNames);
        var subscriberKey = GetBehaviorGrainKey(behaviorId);
        var nowUtc = DateTime.UtcNow;
        var source = State;
        var next = source.Clone(
            NotificationsState.Collections.PatternSubscriptions | NotificationsState.Collections.Pending, subscriberKey);

        var justSubscribed = new HashSet<string>();
        foreach (var name in names)
        {
            var alreadySubscribed = source.PatternSubscriptions.TryGetValue(name, out var patterns) &&
                patterns.TryGetValue(topicPattern, out var subscribers) &&
                subscribers.Contains(subscriberKey);
            if (!alreadySubscribed && next.GetWritableSubscribers(source, name, topicPattern).Add(subscriberKey))
                justSubscribed.Add(name);
        }
        if (justSubscribed.Count == 0)
        {
            return;
        }

        var replay = Query(next, justSubscribed, replayNotificationsSince, nowUtc, topicPattern);
        foreach (var stored in replay)
        {
            AddPending(next, subscriberKey, stored, nowUtc);
        }

        // Register first: an orphan reminder is harmless, committed deliveries without a reminder are not
        await EnsureReminderAsync(next);
        await CommitAsync(next);

        if (replay.Count > 0)
        {
            KickDelivery(subscriberKey);
        }
    }

    public Task RemoveSubscriptionAsync(OrleansBehaviorId behaviorId, string[]? notificationNames = null)
        => RemoveSubscriptionsAsync(behaviorId, notificationNames, "*");

    public Task RemoveTopicSubscriptionAsync(OrleansBehaviorId behaviorId, string[] notificationNames, string topicPattern)
    {
        NotificationTopics.ValidatePattern(topicPattern);
        ValidateNames(notificationNames);
        return RemoveSubscriptionsAsync(behaviorId, notificationNames, topicPattern);
    }

    private async Task RemoveSubscriptionsAsync(OrleansBehaviorId behaviorId, string[]? notificationNames, string pattern)
    {
        if (notificationNames != null)
            ValidateNames(notificationNames);
        var subscriberKey = GetBehaviorGrainKey(behaviorId);
        var source = State;
        var next = source.Clone(
            NotificationsState.Collections.PatternSubscriptions | NotificationsState.Collections.Pending, subscriberKey);
        var changed = false;

        if (notificationNames == null)
        {
            // Internal remove-all: every pattern of every notification name
            var memberships = source.PatternSubscriptions
                .SelectMany(n => n.Value
                    .Where(p => p.Value.Contains(subscriberKey))
                    .Select(p => (Name: n.Key, Pattern: p.Key)))
                .ToArray();
            foreach (var (name, membershipPattern) in memberships)
                changed |= next.RemoveSubscriber(source, name, membershipPattern, subscriberKey);
        }
        else
        {
            foreach (var notificationName in notificationNames.Distinct())
                changed |= next.RemoveSubscriber(source, notificationName, pattern, subscriberKey);
        }

        if (next.Pending.TryGetValue(subscriberKey, out var pending))
        {
            if (pending.RemoveAll(p => FindBySequence(next.History, p.Sequence) is not { } stored ||
                !IsSubscribed(next, subscriberKey, stored.Notification)) > 0)
            {
                changed = true;
            }

            if (pending.Count == 0)
            {
                next.Pending.Remove(subscriberKey);
            }
        }

        if (changed)
        {
            await CommitAsync(next);
        }
    }

    public async Task<NotificationDelivery[]> GetPendingDeliveriesAsync(string subscriberGrainKey, int maxCount)
    {
        maxCount = Math.Clamp(maxCount, 1, MaxPendingBatch);
        if (!State.Pending.TryGetValue(subscriberGrainKey, out var pending))
        {
            return [];
        }

        var nowUtc = DateTime.UtcNow;
        var result = new List<NotificationDelivery>(Math.Min(maxCount, pending.Count));
        var invalid = new HashSet<Guid>();

        foreach (var delivery in pending)
        {
            var stored = FindBySequence(State.History, delivery.Sequence);
            if (stored == null || stored.IsExpired(nowUtc) || !IsSubscribed(State, subscriberGrainKey, stored.Notification))
            {
                invalid.Add(delivery.DeliveryId);
                continue;
            }

            result.Add(new NotificationDelivery
            {
                DeliveryId = delivery.DeliveryId,
                Notification = WithDeliveryId(stored.Notification, delivery.DeliveryId)
            });

            if (result.Count == maxCount)
            {
                break;
            }
        }

        if (invalid.Count > 0)
        {
            try
            {
                await RemovePendingAsync(subscriberGrainKey, invalid);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to drop invalid pending deliveries of {Publisher} to {Subscriber}.",
                    this.GetPrimaryKeyString(), subscriberGrainKey);
            }
        }

        return result.ToArray();
    }

    public Task<bool> IsDeliveryPendingAsync(string subscriberGrainKey, Guid deliveryId)
    {
        if (!State.Pending.TryGetValue(subscriberGrainKey, out var pending))
        {
            return Task.FromResult(false);
        }

        var delivery = pending.Find(p => p.DeliveryId == deliveryId);
        return Task.FromResult(
            delivery != null &&
            FindBySequence(State.History, delivery.Sequence) is { } stored &&
            !stored.IsExpired(DateTime.UtcNow) &&
            IsSubscribed(State, subscriberGrainKey, stored.Notification)
        );
    }

    public Task ConfirmDeliveriesAsync(string subscriberGrainKey, Guid[] deliveryIds)
        => deliveryIds is { Length: > 0 }
            ? RemovePendingAsync(subscriberGrainKey, deliveryIds.ToHashSet())
            : Task.CompletedTask;

    private async Task RemovePendingAsync(string subscriberGrainKey, HashSet<Guid> deliveryIds)
    {
        if (!State.Pending.TryGetValue(subscriberGrainKey, out var current) || !current.Any(p => deliveryIds.Contains(p.DeliveryId)))
        {
            return;
        }

        var next = State.Clone(NotificationsState.Collections.Pending, subscriberGrainKey);
        var pending = next.Pending[subscriberGrainKey];
        pending.RemoveAll(p => deliveryIds.Contains(p.DeliveryId));
        if (pending.Count == 0)
        {
            next.Pending.Remove(subscriberGrainKey);
        }

        await CommitAsync(next);
    }

    private void KickAllPendingDeliveries()
    {
        foreach (var subscriberKey in State.Pending.Keys.ToArray())
        {
            KickDelivery(subscriberKey);
        }
    }

    /// <summary>
    /// Subscriber key -> whether another kick was requested while a signal to its worker is in flight.
    /// At most one outstanding signal per worker; further kicks are coalesced into a single follow-up.
    /// </summary>
    private readonly Dictionary<string, bool> kicksInFlight = new();

    private readonly Dictionary<string, Task> transientDeliveries = new();

    private void QueueTransientDelivery(string subscriberKey, List<OrleansEventHolder> notifications)
    {
        var previous = transientDeliveries.GetValueOrDefault(subscriberKey) ?? Task.CompletedTask;
        var delivery = DeliverTransientAsync(previous, subscriberKey, notifications);
        transientDeliveries[subscriberKey] = delivery;
        _ = RemoveTransientDeliveryAsync(subscriberKey, delivery);
    }

    private async Task RemoveTransientDeliveryAsync(string subscriberKey, Task delivery)
    {
        await delivery;
        if (transientDeliveries.GetValueOrDefault(subscriberKey) == delivery)
            transientDeliveries.Remove(subscriberKey);
    }

    private async Task DeliverTransientAsync(Task previous, string subscriberKey, List<OrleansEventHolder> notifications)
    {
        await Task.Yield();
        await previous;
        foreach (var notification in notifications)
        {
            if (!IsSubscribed(State, subscriberKey, notification))
                continue;
            try
            {
                var subscriber = grainFactory.GetGrain<IBehaviorGrain>(subscriberKey);
                var result = await subscriber.ProcessEventAsync(WithDeliveryId(notification, Guid.NewGuid()), CancellationToken.None);
                if (!NotificationDeliveryStatuses.IsAcknowledged(result.Status))
                {
                    StateflowsOrleansDiagnostics.PublicationFailed("delivery.transient.status");
                    logger.LogWarning(
                        "Transient notification {NotificationName} ({NotificationId}) to {Subscriber} returned {Status}; it will not be retried.",
                        notification.Name, notification.Id, subscriberKey, result.Status);
                }
            }
            catch (Exception exception)
            {
                StateflowsOrleansDiagnostics.PublicationFailed("delivery.transient.exception");
                logger.LogWarning(exception,
                    "Transient notification {NotificationName} ({NotificationId}) to {Subscriber} failed; it will not be retried.",
                    notification.Name, notification.Id, subscriberKey);
            }
        }
    }

    private static OrleansEventHolder WithDeliveryId(OrleansEventHolder notification, Guid deliveryId)
    {
        notification.Headers = new Dictionary<string, string>(notification.Headers)
        {
            [EventHeaderNames.DeliveryId] = StateflowsJsonConverter.SerializePolymorphicObject(deliveryId)
        };
        return notification;
    }

    private void KickDelivery(string subscriberKey)
    {
        if (kicksInFlight.ContainsKey(subscriberKey))
        {
            kicksInFlight[subscriberKey] = true;
            return;
        }

        kicksInFlight[subscriberKey] = false;
        _ = SignalWorkerAsync(subscriberKey);
    }

    private async Task SignalWorkerAsync(string subscriberKey)
    {
        try
        {
            var worker = grainFactory.GetGrain<INotificationDeliveryGrain>(
                StateflowsGrainKeys.ForDelivery(this.GetPrimaryKeyString(), subscriberKey));
            // Awaited only in this unawaited background task: DrainAsync completes when the worker's drain ends,
            // which keeps further kicks for this worker coalesced while it is processing
            await worker.DrainAsync();
        }
        catch (TimeoutException exception)
        {
            // Long drains exceed the Orleans response timeout; the worker keeps draining regardless
            logger.LogDebug(exception, "Notification delivery signal of {Publisher} to {Subscriber} timed out while worker is draining.",
                this.GetPrimaryKeyString(), subscriberKey);
        }
        catch (Exception exception)
        {
            StateflowsOrleansDiagnostics.PublicationFailed("signal");
            logger.LogWarning(exception, "Failed to signal notification delivery of {Publisher} to {Subscriber}; reminder will retry.",
                this.GetPrimaryKeyString(), subscriberKey);
        }
        finally
        {
            var again = kicksInFlight.Remove(subscriberKey, out var requested) && requested;
            if (again && State.Pending.ContainsKey(subscriberKey))
            {
                KickDelivery(subscriberKey);
            }
        }
    }

    #endregion

    #region Watches

    public Task<OrleansEventHolder[]> AddWatchAsync(IBehaviorGrainObserver observer, string[] notificationNames, DateTime? replayNotificationsSince = null, bool renewal = false)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var names = ValidateNames(notificationNames);
        var nowUtc = DateTime.UtcNow;

        if (watches.TryGetValue(observer, out var entry) && entry.LastSeenUtc + WatchExpiration < nowUtc)
        {
            // Expired watch is reset so all requested names count as newly watched and get replayed;
            // notifications still queued for the old entry are discarded by the identity check on dispatch
            watches.Remove(observer);
            entry = null;
        }

        if (entry == null)
        {
            entry = new WatchEntry();
            watches.Add(observer, entry);
        }

        entry.LastSeenUtc = nowUtc;
        var justWatched = names.Where(entry.Names.Add).ToHashSet();
        var replayNames = renewal ? justWatched : names;

        var replay = Query(State, replayNames, replayNotificationsSince, nowUtc)
            .Select(s => s.Notification)
            .ToArray();

        if (replay.Length > 0)
        {
            entry.Tail = NotifyObserverAsync(entry.Tail, observer, entry, replay, legacyReplay: true);
        }

        return Task.FromResult(replay);
    }

    public Task AddTopicWatchAsync(IBehaviorGrainObserver observer, Guid watchId, string[] names, string[] patterns, DateTime? replayNotificationsSince = null)
    {
        ArgumentNullException.ThrowIfNull(observer);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(patterns);
        if (names.Length != patterns.Length || names.Length == 0)
            throw new ArgumentException("Each watched notification must have a topic pattern.");
        ValidateNames(names);
        foreach (var pattern in patterns) NotificationTopics.ValidatePattern(pattern);
        var nowUtc = DateTime.UtcNow;
        if (watches.TryGetValue(observer, out var entry) && entry.LastSeenUtc + WatchExpiration < nowUtc)
        {
            watches.Remove(observer);
            entry = null;
        }
        if (entry == null)
        {
            entry = new WatchEntry();
            watches.Add(observer, entry);
        }
        entry.LastSeenUtc = nowUtc;
        entry.Names.UnionWith(names);
        if (entry.TopicWatchIds.Add(watchId))
        {
            var replay = names.SelectMany((name, index) => Query(State, [name], replayNotificationsSince, nowUtc, patterns[index]))
                .OrderBy(item => item.Sequence).DistinctBy(item => item.Notification.Id)
                .Select(item => item.Notification).ToArray();
            if (replay.Length > 0)
                entry.Tail = NotifyObserverAsync(entry.Tail, observer, entry, replay, topicWatchId: watchId);
        }
        return Task.CompletedTask;
    }

    public Task RemoveTopicWatchAsync(IBehaviorGrainObserver observer, Guid watchId)
    {
        ArgumentNullException.ThrowIfNull(observer);
        if (watches.TryGetValue(observer, out var entry))
            entry.TopicWatchIds.Remove(watchId);
        return Task.CompletedTask;
    }

    public Task RemoveWatchAsync(IBehaviorGrainObserver observer, string[]? notificationNames = null)
    {
        ArgumentNullException.ThrowIfNull(observer);
        if (!watches.TryGetValue(observer, out var entry))
        {
            return Task.CompletedTask;
        }

        if (notificationNames == null)
        {
            entry.Names.Clear();
        }
        else
        {
            entry.Names.ExceptWith(notificationNames);
        }

        if (entry.Names.Count == 0)
        {
            watches.Remove(observer);
        }

        return Task.CompletedTask;
    }

    private void NotifyWatchers(List<StoredNotification> published, DateTime nowUtc)
    {
        if (published.Count == 0 || watches.Count == 0)
        {
            return;
        }

        foreach (var (observer, entry) in watches.ToArray())
        {
            if (entry.LastSeenUtc + WatchExpiration < nowUtc)
            {
                watches.Remove(observer);
                continue;
            }

            var filtered = published
                .Where(s => entry.Names.Contains(s.Notification.Name))
                .Select(s => s.Notification)
                .ToArray();

            if (filtered.Length > 0)
            {
                EnqueueObserverNotification(observer, entry, filtered);
            }
        }
    }

    private void EnqueueObserverNotification(IBehaviorGrainObserver observer, WatchEntry entry, OrleansEventHolder[] notifications)
        => entry.Tail = NotifyObserverAsync(entry.Tail, observer, entry, notifications);

    public Task WaitForWatchDeliveryAsync(IBehaviorGrainObserver observer)
        => watches.TryGetValue(observer, out var entry) ? entry.Tail : Task.CompletedTask;

    private async Task NotifyObserverAsync(Task previous, IBehaviorGrainObserver observer, WatchEntry entry, OrleansEventHolder[] notifications,
        bool legacyReplay = false, Guid? topicWatchId = null)
    {
        // Chained per observer to preserve publication order without awaiting observers in grain calls
        await previous;
        if (!watches.TryGetValue(observer, out var current) || !ReferenceEquals(current, entry))
        {
            return;
        }

        // Notifications may have expired while waiting for previous dispatches to this observer
        var nowUtc = DateTime.UtcNow;
        notifications = notifications
            .Where(n => !new StoredNotification { Notification = n }.IsExpired(nowUtc))
            .ToArray();
        if (notifications.Length == 0)
        {
            return;
        }

        try
        {
            if (topicWatchId.HasValue)
                await observer.NotifyTopicWatchReplayAsync(topicWatchId.Value, notifications);
            else if (legacyReplay)
                await observer.NotifyLegacyWatchReplayAsync(notifications);
            else
                await observer.NotifyAsync(notifications);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to notify watcher of {Publisher}; removing defunct watch.", this.GetPrimaryKeyString());
            if (watches.TryGetValue(observer, out current) && ReferenceEquals(current, entry))
            {
                watches.Remove(observer);
            }
        }
    }

    #endregion
}
