using System;
using System.Collections.Generic;

namespace Stateflows.Common;

/// <summary>Identifies a transient watch and its notification selection.</summary>
public sealed record WatchRegistrationContext(
    Guid WatchId,
    BehaviorId PublisherId,
    IReadOnlyList<(string Name, string TopicPattern)> Selection,
    DateTime? ReplayNotificationsSince);
