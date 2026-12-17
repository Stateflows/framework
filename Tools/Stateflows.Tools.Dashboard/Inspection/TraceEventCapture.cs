using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Stateflows.Common;
using Stateflows.Common.Utilities;

namespace Stateflows.Tools.Dashboard.Inspection;

/// <summary>Detached, obfuscated event data, or an explicit reason that capture is unavailable.</summary>
public sealed record TraceEventData(string Status, JsonElement? Event = null, JsonElement? Headers = null,
    string[]? OmittedHeaders = null);

internal sealed class TraceEventCapture(IStateflowsObfuscator obfuscator, ILogger<TraceEventCapture> logger)
{
    internal const int ByteLimit = 64 * 1024;

    internal TraceEventData Capture<TEvent>(TEvent @event, IDictionary<string, object>? headers)
    {
        try
        {
            var capturedHeaders = headers?.Where(pair => pair.Key != EventHeaderNames.HttpContext)
                .ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
            var omitted = headers?.ContainsKey(EventHeaderNames.HttpContext) == true
                ? new[] { EventHeaderNames.HttpContext } : [];
            var eventJson = StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject(@event, obfuscator);
            var headersJson = StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject(capturedHeaders, obfuscator);
            if (Encoding.UTF8.GetByteCount(eventJson) + Encoding.UTF8.GetByteCount(headersJson) > ByteLimit)
                return new("too-large", OmittedHeaders: omitted);
            using var eventDocument = JsonDocument.Parse(eventJson);
            using var headersDocument = JsonDocument.Parse(headersJson);
            return new("captured", eventDocument.RootElement.Clone(), headersDocument.RootElement.Clone(), omitted);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            logger.LogWarning("Dashboard execution data could not be captured ({ErrorType}); no event data was stored.",
                error.GetType().Name);
            return new("unavailable");
        }
    }
}
