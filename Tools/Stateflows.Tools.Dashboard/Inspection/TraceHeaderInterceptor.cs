using Stateflows.Common;
using Microsoft.AspNetCore.Http;
using Stateflows.Common.Classes;
using Stateflows.Common.Context.Interfaces;
using System.Text.Json;
using System.Runtime.CompilerServices;

namespace Stateflows.Tools.Dashboard.Inspection;

internal sealed class TraceHeaderInterceptor(TraceCollection collection, Stateflows.Common.Interfaces.IStateflowsTenantProvider tenant)
    : BehaviorInterceptor, IStateflowsClientInterceptor
{
    private sealed class Execution(Guid? traceId, string? externalActorId = null, Guid? parentSpanId = null)
    {
        internal readonly Guid? TraceId = traceId;
        internal readonly string? ExternalActorId = externalActorId;
        internal readonly Guid? ParentSpanId = parentSpanId;
        internal volatile bool Active = true;
    }

    private static readonly AsyncLocal<Execution?> current = new();
    private static readonly AsyncLocal<Execution?> clientIngress = new();
    private readonly ConditionalWeakTable<WatchRegistrationContext, string> watchActors = new();

    internal static async ValueTask<object?> WithHttpTraceAsync(Guid? traceId, string? externalActorId, Guid? parentSpanId,
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var previous = clientIngress.Value;
        var request = new Execution(traceId ?? Guid.NewGuid(), externalActorId, parentSpanId);
        clientIngress.Value = request;
        try
        {
            return await next(context);
        }
        finally
        {
            request.Active = false;
            clientIngress.Value = previous;
        }
    }

    public void OnWatchRegistered(WatchRegistrationContext context)
    {
        if (clientIngress.Value is { Active: true, ExternalActorId: { } actorId })
            watchActors.Add(context, actorId);
    }

    public async Task DeliverNotificationAsync<TNotification>(WatchRegistrationContext context, TNotification notification,
        IDictionary<string, object> headers, Func<Task> next)
    {
        var previous = clientIngress.Value;
        watchActors.TryGetValue(context, out var actorId);
        var delivery = new Execution(Read(headers), actorId, ReadParent(headers));
        if (collection.State.Enabled && delivery.TraceId is { } traceId && tenant.GetCurrentTenantId() is { Length: > 0 } tenantId)
            collection.Append(new(traceId, tenantId, DateTimeOffset.UtcNow, "notification.delivery",
                Behavior: context.PublisherId, Name: Event<TNotification>.Name,
                DeliveryId: TraceMetadata.GuidHeader(headers, EventHeaderNames.DeliveryId), Actor: actorId,
                Sender: TraceMetadata.BehaviorHeader(headers, TraceHeaders.PublishedBy), ParentSpanId: delivery.ParentSpanId));
        clientIngress.Value = delivery;
        try
        {
            await next();
        }
        finally
        {
            delivery.Active = false;
            clientIngress.Value = previous;
        }
    }

    public Task DispatchEventAsync<TEvent>(BehaviorId targetBehaviorId, TEvent @event,
        IDictionary<string, object> headers, Func<Task> next)
    {
        var fromBehavior = headers.ContainsKey(EventHeaderNames.SenderId);
        var ingress = !fromBehavior && clientIngress.Value is { Active: true } request ? request : null;
        if (fromBehavior)
            headers.Remove(TraceHeaders.ExternalActorId);
        else if (ingress?.ExternalActorId is { } actorId)
            headers.TryAdd(TraceHeaders.ExternalActorId, actorId);
        var originalTrace = Read(headers);
        var explicitParent = originalTrace is not null ? ReadParent(headers) : null;
        // A publication may be fanned out from a different ambient execution (including retained replay).
        if (Read(headers) is { } supplied)
            Write(headers, supplied);
        else if (fromBehavior && current.Value is { Active: true, TraceId: { } traceId })
        {
            Write(headers, traceId);
        }
        else if (ingress?.TraceId is { } requestId)
            Write(headers, requestId);
        else if (!EventHeaderValues.IsEnabled(headers, EventHeaderNames.NoTracing))
            Write(headers, Guid.NewGuid());
        else
            headers.Remove(TraceHeaders.TraceId);

        var effectiveTrace = Read(headers);
        var parent = fromBehavior ? DebugObserver.SpanFor(effectiveTrace)
            : ingress is not null ? ingress.TraceId == effectiveTrace ? ingress.ParentSpanId : null
            : explicitParent;
        WriteParent(headers, parent);
        if (collection.State.Enabled && effectiveTrace is { } capturedTrace && tenant.GetCurrentTenantId() is { Length: > 0 } tenantId)
            collection.Append(new(capturedTrace, tenantId, DateTimeOffset.UtcNow, "dispatch", Behavior: targetBehaviorId,
                Name: Event<TEvent>.Name, DeliveryId: TraceMetadata.GuidHeader(headers, EventHeaderNames.DeliveryId),
                Sender: TraceMetadata.BehaviorHeader(headers, EventHeaderNames.SenderId),
                Actor: TraceMetadata.StringHeader(headers, TraceHeaders.ExternalActorId), ParentSpanId: parent));
        return next();
    }

    public override async Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> context, Func<Task<EventStatus>> next)
    {
        var previous = current.Value;
        var headers = context.Headers;
        var traceId = Read(headers);
        if (headers is not null && traceId is null)
        {
            headers.Remove(TraceHeaders.TraceId);
            if (!EventHeaderValues.IsEnabled(headers, EventHeaderNames.NoTracing))
            {
                traceId = Guid.NewGuid();
                Write(headers, traceId.Value);
            }
        }
        var execution = new Execution(traceId);
        current.Value = execution;
        try
        {
            var status = await next();
            if (traceId is { } id && ResponseHolder.GetResponseOrDefault(context.Event!) is { } response)
                Write(response.Headers, id);
            return status;
        }
        finally
        {
            execution.Active = false;
            current.Value = previous;
        }
    }

    public override Task NotificationPublishedAsync<TNotification>(IBehaviorActionContext context,
        TNotification notification, IDictionary<string, object> headers)
    {
        if (current.Value is { Active: true, TraceId: { } traceId })
            Write(headers, traceId);
        else if (Read(context.Headers) is { } triggerId)
            Write(headers, triggerId);
        var parent = DebugObserver.SpanFor(Read(headers));
        WriteParent(headers, parent);
        headers.Remove(TraceHeaders.ExternalActorId);
        headers.Remove(TraceHeaders.PublishedBy);
        if (headers.TryGetValue(EventHeaderNames.SenderId, out var publisher) &&
            publisher is BehaviorId publisherId && publisherId != context.Behavior.Id)
            headers[TraceHeaders.PublishedBy] = context.Behavior.Id;
        if (collection.State.Enabled && Read(headers) is { } capturedTrace && tenant.GetCurrentTenantId() is { Length: > 0 } tenantId)
            collection.Append(new(capturedTrace, tenantId, DateTimeOffset.UtcNow, "notification.publish",
                Behavior: TraceMetadata.BehaviorHeader(headers, EventHeaderNames.SenderId),
                Name: Event<TNotification>.Name, Sender: context.Behavior.Id, ParentSpanId: parent));
        return Task.CompletedTask;
    }

    private static void Write(IDictionary<string, object> headers, Guid id)
        => headers[TraceHeaders.TraceId] = id.ToString("D");

    private static void WriteParent(IDictionary<string, object> headers, Guid? parent)
    {
        if (parent is { } id) headers[TraceHeaders.ParentSpanId] = id.ToString("D");
        else headers.Remove(TraceHeaders.ParentSpanId);
    }

    internal static Guid? ReadParent(IDictionary<string, object>? headers)
    {
        if (headers is null || !headers.TryGetValue(TraceHeaders.ParentSpanId, out var value)) return null;
        var text = value switch
        {
            string s => s,
            Guid guid => guid.ToString("D"),
            JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
            _ => null
        };
        return TraceHeaders.ParseTraceId(text);
    }

    internal static Guid? Read(IDictionary<string, object>? headers)
    {
        if (headers is null || !headers.TryGetValue(TraceHeaders.TraceId, out var value)) return null;
        var text = value switch
        {
            string s => s,
            Guid guid => guid.ToString("D"),
            JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
            _ => null
        };
        return TraceHeaders.ParseTraceId(text);
    }
}
