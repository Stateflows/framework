using System;

namespace Stateflows.Common.Interfaces;

/// <summary>Configures headers for published notifications.</summary>
public interface IPublishBuilder
{
    /// <summary>Sets the event identifier.</summary>
    IPublishBuilder WithEventId(Guid eventId);

    /// <summary>Sets the lifetime in seconds.</summary>
    IPublishBuilder WithTimeToLive(int timeToLiveInSeconds = 60);

    /// <summary>Retains the latest notification.</summary>
    IPublishBuilder Retain();

    /// <summary>Enables delivery to open subscriptions.</summary>
    IPublishBuilder PublishGlobally();

    /// <summary>Sets the notification topic.</summary>
    IPublishBuilder WithTopic(string topic);
}
