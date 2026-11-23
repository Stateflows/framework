using System.Collections.Generic;

namespace Stateflows.Common.Interfaces;

/// <summary>Publishes notifications to subscribers and active watchers of a behavior.</summary>
/// <typeparam name="TReturn">The context type used by related fluent API contracts.</typeparam>
public interface IPublishes<TReturn>
{
    /// <summary>
    /// Publishes a notification to subscribers and watchers during the current behavior turn.
    /// A notification may remain visible even if the turn later fails.
    /// </summary>
    /// <remarks>
    /// Without retention or a positive TTL, notifications have no history or subscription retries.
    /// Retention keeps only the latest value; a positive TTL bounds its lifetime.
    /// </remarks>
    /// <typeparam name="TNotification">The notification payload type.</typeparam>
    /// <param name="notification">The notification payload to publish.</param>
    /// <param name="headers">Optional event headers.</param>
    void Publish<TNotification>(TNotification notification, IDictionary<string, object> headers = null)
        => PublishRange([ notification ], headers);
    
    /// <summary>Publishes multiple notifications during the current behavior turn.</summary>
    /// <typeparam name="TNotification">The notification payload type.</typeparam>
    /// <param name="notifications">The notification payloads to publish.</param>
    /// <param name="headers">Optional headers applied to each notification.</param>
    void PublishRange<TNotification>(IEnumerable<TNotification> notifications, IDictionary<string, object> headers = null);

    /// <summary>
    /// Publishes a notification with an explicit time-to-live.
    /// </summary>
    /// <typeparam name="TNotification">The notification payload type.</typeparam>
    /// <param name="notification">The notification payload to publish.</param>
    /// <param name="timeToLiveInSeconds">The event lifetime in seconds; defaults to 60 seconds.</param>
    /// <param name="headers">Optional additional headers.</param>
    void PublishTimed<TNotification>(TNotification notification, int timeToLiveInSeconds = 60, IDictionary<string, object> headers = null)
    {
        var headersList = new Dictionary<string, object>()
        {
            [EventHeaderNames.TimeToLive] = timeToLiveInSeconds
        };
        if (headers != null)
        {
            foreach (var header in headers)
                headersList[header.Key] = header.Value;
        }

        Publish(notification, headersList);
    }
    
    /// <summary>Publishes multiple notifications with an explicit time-to-live.</summary>
    /// <typeparam name="TNotification">The notification payload type.</typeparam>
    /// <param name="notifications">The notification payloads to publish.</param>
    /// <param name="timeToLiveInSeconds">The lifetime in seconds applied to each notification; defaults to 60 seconds.</param>
    /// <param name="headers">Optional additional headers.</param>
    void PublishRangeTimed<TNotification>(IEnumerable<TNotification> notifications, int timeToLiveInSeconds = 60, IDictionary<string, object> headers = null)
    {
        var headersList = new Dictionary<string, object>()
        {
            [EventHeaderNames.TimeToLive] = timeToLiveInSeconds
        };
        if (headers != null)
        {
            foreach (var header in headers)
                headersList[header.Key] = header.Value;
        }

        PublishRange(notifications, headersList);
    }

    /// <summary>
    /// Publishes a notification with retention enabled.
    /// </summary>
    /// <typeparam name="TNotification">The notification payload type.</typeparam>
    /// <param name="notification">The notification payload to publish.</param>
    /// <param name="headers">Optional additional headers.</param>
    void PublishRetained<TNotification>(TNotification notification, IDictionary<string, object> headers = null)
    {
        var headersList = new Dictionary<string, object>()
        {
            [EventHeaderNames.Retain] = true
        };
        if (headers != null)
        {
            foreach (var header in headers)
                headersList[header.Key] = header.Value;
        }

        Publish(notification, headersList);
    }
    
    /// <summary>Publishes multiple notifications with retention enabled.</summary>
    /// <typeparam name="TNotification">The notification payload type.</typeparam>
    /// <param name="notifications">The notification payloads to publish.</param>
    /// <param name="headers">Optional additional headers applied to each notification.</param>
    void PublishRangeRetained<TNotification>(IEnumerable<TNotification> notifications, IDictionary<string, object> headers = null)
    {
        var headersList = new Dictionary<string, object>()
        {
            [EventHeaderNames.Retain] = true
        };
        if (headers != null)
        {
            foreach (var header in headers)
                headersList[header.Key] = header.Value;
        }

        PublishRange(notifications, headersList);
    }
}