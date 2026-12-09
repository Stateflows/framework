using Stateflows.Common;
using Stateflows.Common.Context;

namespace Stateflows.Systems.Events;

internal enum PublisherNotificationOperation
{
    Publish,
    Subscribe,
    Unsubscribe,
    ReadSequence,
    Reset
}

[NoDeduplication]
internal sealed class PublisherNotifications : IRequest<PublisherNotificationsResult>
{
    public PublisherNotificationOperation Operation { get; set; }
    public BehaviorId Publisher { get; set; }
    public StateflowsContext? Seed { get; set; }
    public bool IncludeMembership { get; set; }
    public EventHolder? Notification { get; set; }
    public Subscribe? Subscription { get; set; }
    public Unsubscribe? Unsubscription { get; set; }
    public long Sequence { get; set; }
}

internal sealed class PublisherNotificationsResult
{
    public BehaviorId[] Subscribers { get; set; } = [];
    public EventHolder[] Replay { get; set; } = [];
    public long Sequence { get; set; }
}
