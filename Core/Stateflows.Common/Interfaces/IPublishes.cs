#nullable enable
using System;
using System.Collections.Generic;

namespace Stateflows.Common.Interfaces;

/// <summary>Publishes notifications to subscribers and active watchers of a behavior.</summary>
/// <typeparam name="TReturn">The context type used by related fluent API contracts.</typeparam>
public interface IPublishes<TReturn>
{
    /// <summary>Publishes a notification during the current behavior turn.</summary>
    /// <remarks>A notification may remain visible even if the turn later fails.</remarks>
    /// <param name="notification">The notification payload to publish.</param>
    /// <param name="buildAction">Configures notification headers.</param>
    /// <param name="headers">Additional headers, which override builder-configured headers.</param>
    void Publish<TNotification>(TNotification notification, Action<IPublishBuilder>? buildAction = null, IDictionary<string, object>? headers = null)
        => PublishRange([notification], buildAction, headers);

    /// <summary>Publishes multiple notifications during the current behavior turn.</summary>
    /// <param name="notifications">The notification payloads to publish.</param>
    /// <param name="buildAction">Configures headers applied to each notification.</param>
    /// <param name="headers">Additional headers, which override builder-configured headers.</param>
    void PublishRange<TNotification>(IEnumerable<TNotification> notifications, Action<IPublishBuilder>? buildAction = null, IDictionary<string, object>? headers = null);
}
