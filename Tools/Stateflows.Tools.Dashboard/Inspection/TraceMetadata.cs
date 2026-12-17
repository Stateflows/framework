using System.Text.Json;
using Stateflows.Common;

namespace Stateflows.Tools.Dashboard.Inspection;

internal static class TraceMetadata
{
    public static Guid? GuidHeader(IDictionary<string, object>? headers, string key)
        => headers is not null && headers.TryGetValue(key, out var value) && Guid.TryParse(value?.ToString(), out var id)
            ? id : null;

    public static string? StringHeader(IDictionary<string, object>? headers, string key)
        => headers is not null && headers.TryGetValue(key, out var value) && value is string { Length: <= 128 } text
            ? text : null;

    public static BehaviorId? BehaviorHeader(IDictionary<string, object>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var value)) return null;
        if (value is BehaviorId id) return id;
        if (value is JsonElement { ValueKind: JsonValueKind.Object } json)
            return json.Deserialize<BehaviorId>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (value is Newtonsoft.Json.Linq.JObject obj) return obj.ToObject<BehaviorId>();
        return null;
    }
}
