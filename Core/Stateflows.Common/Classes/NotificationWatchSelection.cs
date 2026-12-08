using System;
using System.Collections.Generic;
using System.Linq;

namespace Stateflows.Common;

internal sealed class NotificationWatchSelection
{
    private readonly Dictionary<string, NotificationTopics.Pattern[]> patterns;

    public NotificationWatch[] Watches { get; }
    public string[] Names { get; }

    public NotificationWatchSelection(NotificationWatch[] watches)
    {
        ArgumentNullException.ThrowIfNull(watches);
        if (watches.Length == 0 || watches.Any(watch => watch == null || string.IsNullOrWhiteSpace(watch.Name)))
            throw new ArgumentException("At least one notification with a nonempty name is required.", nameof(watches));

        Watches = watches.Select(watch => new NotificationWatch(watch.Name, watch.TopicPattern))
            .DistinctBy(watch => (watch.Name, watch.TopicPattern)).ToArray();
        patterns = Watches.GroupBy(watch => watch.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(watch => NotificationTopics.ParsePattern(watch.TopicPattern)).ToArray(),
                StringComparer.Ordinal);
        Names = patterns.Keys.ToArray();
    }

    public bool Matches(EventHolder notification)
        => patterns.TryGetValue(notification.Name, out var matches) &&
           matches.Any(pattern => pattern.MatchesTopic(EventHeaderValues.Get<string>(notification.Headers, EventHeaderNames.Topic) ?? ""));
}
