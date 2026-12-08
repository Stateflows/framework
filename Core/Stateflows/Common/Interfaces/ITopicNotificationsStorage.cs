using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Stateflows.Common.Interfaces;

/// <summary>Provides topic-aware retained notification replay for legacy-runtime storage providers.</summary>
public interface ITopicNotificationsStorage : IStateflowsNotificationsStorage
{
    /// <summary>Gets replay history and the latest retained notification matching each watch.</summary>
    /// <remarks>Return unexpired notifications in publication order, without duplicating notifications
    /// matched by multiple watches. Superseded retained values are excluded.</remarks>
    Task<IEnumerable<EventHolder>> GetTopicNotificationsAsync(BehaviorId behaviorId, NotificationWatch[] watches, DateTime since);

    /// <summary>Gets the latest retained notification for every topic of a notification name.</summary>
    Task<IEnumerable<EventHolder>> GetRetainedNotificationsAsync(BehaviorId behaviorId, string name);
}
