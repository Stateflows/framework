namespace Stateflows.Tools.Dashboard.Inspection;

/// <summary>Headers used by dashboard tracing independently of OpenTelemetry.</summary>
public static class TraceHeaders
{
    /// <summary>A nonempty GUID identifying the trace, supplied at trusted ingress to continue an existing trace.</summary>
    public const string TraceId = "x-stateflows-dashboard-trace-id";

    /// <summary>The immediate external sender, assigned by the host's integration boundary.</summary>
    public const string ExternalActorId = "x-stateflows-dashboard-external-actor-id";

    /// <summary>The dashboard-owned parent span for a delivery; meaningful only with its trace ID.</summary>
    public const string ParentSpanId = "x-stateflows-dashboard-parent-span-id";

    /// <summary>The originating behavior when a notification is published as another behavior.</summary>
    public const string PublishedBy = "x-stateflows-dashboard-published-by";

    internal static Guid? ParseTraceId(string? text)
        => Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty ? id : null;
}
