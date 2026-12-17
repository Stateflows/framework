using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Extensions.MinimalAPIs.Interfaces;

namespace Stateflows.Tools.Dashboard.Inspection;

public static class TraceMinimalAPIsExtensions
{
    /// <summary>Accepts dashboard trace, parent span, and external actor headers on this Stateflows Minimal APIs mapping.</summary>
    /// <remarks>
    /// Requires <see cref="InspectionOptions.EnableTraceHeaders"/> at service registration.
    /// Enable only where callers are trusted to supply these IDs. Neither ID is authorization.
    /// </remarks>
    public static IMinimalAPIsBuilder UseDashboardTraceHeaders(this IMinimalAPIsBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.ConfigureAllEndpoints(endpoint => endpoint.ConfigureHandler(handler =>
            handler.AddEndpointFilterFactory((context, next) =>
            {
                if (context.ApplicationServices.GetService<InspectionOptions>()?.EnableTraceHeaders != true)
                    throw new InvalidOperationException("UseDashboardTraceHeaders requires AddDashboardInspection with EnableTraceHeaders enabled.");

                return invocation =>
                {
                    var headers = invocation.HttpContext.Request.Headers;
                    Guid? traceId = null;
                    Guid? parentSpanId = null;
                    string? actorId = null;
                    if (headers.TryGetValue(TraceHeaders.TraceId, out var trace))
                    {
                        if (trace.Count != 1 || (traceId = TraceHeaders.ParseTraceId(trace[0])) is null)
                            return BadHeader(TraceHeaders.TraceId, "one nonempty GUID in D format");
                    }
                    if (headers.TryGetValue(TraceHeaders.ExternalActorId, out var actor))
                    {
                        if (actor.Count != 1 || actor[0] is not { Length: > 0 and <= 128 } id ||
                            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or ':')))
                            return BadHeader(TraceHeaders.ExternalActorId, "one actor ID (up to 128 ASCII letters, digits, or -_.:)");
                        actorId = id;
                    }
                    if (headers.TryGetValue(TraceHeaders.ParentSpanId, out var parent))
                    {
                        if (parent.Count != 1 || (parentSpanId = TraceHeaders.ParseTraceId(parent[0])) is null)
                            return BadHeader(TraceHeaders.ParentSpanId, "one nonempty GUID in D format");
                        if (traceId is null)
                            return BadHeader(TraceHeaders.ParentSpanId, $"a {TraceHeaders.TraceId} header");
                    }

                    return traceId is null && actorId is null && parentSpanId is null
                        ? next(invocation)
                        : TraceHeaderInterceptor.WithHttpTraceAsync(traceId, actorId, parentSpanId, invocation, next);
                };
            })));
    }

    private static ValueTask<object?> BadHeader(string name, string expected)
        => ValueTask.FromResult<object?>(Results.BadRequest($"Header '{name}' must contain {expected}."));
}
