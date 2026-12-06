using Stateflows.Common;

namespace Stateflows.Systems.Events;

// Delivery receipts belong to the original notification at its recipients, not to forwarding wrappers.
[NoDeduplication]
internal sealed class DispatchNotifications
{
    public EventHolder[] Notifications { get; set; } = [];
}
