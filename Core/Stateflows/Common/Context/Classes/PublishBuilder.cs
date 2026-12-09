using System;
using System.Collections.Generic;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Context.Classes;

internal sealed class PublishBuilder : IPublishBuilder
{
    private readonly Dictionary<string, object> headers = new();

    public IPublishBuilder WithEventId(Guid eventId)
    {
        headers[EventHeaderNames.EventId] = eventId;
        return this;
    }

    public IPublishBuilder WithTimeToLive(int timeToLiveInSeconds = 60)
    {
        headers[EventHeaderNames.TimeToLive] = timeToLiveInSeconds;
        return this;
    }

    public IPublishBuilder Retain()
    {
        headers[EventHeaderNames.Retain] = true;
        return this;
    }

    public IPublishBuilder PublishGlobally()
    {
        headers[EventHeaderNames.GlobalPublish] = true;
        return this;
    }

    public IPublishBuilder WithTopic(string topic)
    {
        headers[EventHeaderNames.Topic] = topic;
        return this;
    }

    internal static IDictionary<string, object> BuildHeaders(Action<IPublishBuilder> buildAction, IDictionary<string, object>? overrides)
    {
        ArgumentNullException.ThrowIfNull(buildAction);
        var builder = new PublishBuilder();
        buildAction(builder);
        if (overrides != null)
            foreach (var header in overrides)
                builder.headers[header.Key] = header.Value;
        return new Dictionary<string, object>(builder.headers);
    }
}
