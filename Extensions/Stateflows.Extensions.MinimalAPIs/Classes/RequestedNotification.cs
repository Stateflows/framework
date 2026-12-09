using System.Text.Json;
using System.Text.Json.Serialization;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>Names a notification and the topic pattern to include in a response.</summary>
/// <param name="Name">The exact Stateflows notification name.</param>
/// <param name="Topic">A topic pattern, defaulting to all topics.</param>
[JsonConverter(typeof(RequestedNotificationJsonConverter))]
public sealed record RequestedNotification(string Name, string Topic = "*");

/// <summary>Reads either a notification name or a name and topic object.</summary>
public sealed class RequestedNotificationJsonConverter : JsonConverter<RequestedNotification>
{
    /// <inheritdoc />
    public override bool HandleNull => true;

    /// <inheritdoc />
    public override RequestedNotification Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var element = document.RootElement;
        string? name = null;
        var topic = "*";
        if (element.ValueKind == JsonValueKind.String)
            name = element.GetString();
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, "name", StringComparison.OrdinalIgnoreCase))
                    name = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                else if (string.Equals(property.Name, "topic", StringComparison.OrdinalIgnoreCase))
                    topic = property.Value.ValueKind == JsonValueKind.String
                        ? property.Value.GetString()!
                        : throw new JsonException("Notification topic must be a string.");
            }
        }
        else
            throw new JsonException("A requested notification must be a string or an object.");
        if (string.IsNullOrWhiteSpace(name))
            throw new JsonException("A requested notification must have a nonempty name.");
        try { NotificationTopics.ValidatePattern(topic); }
        catch (ArgumentException exception) { throw new JsonException("Invalid notification topic pattern.", exception); }
        return new RequestedNotification(name, topic);
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, RequestedNotification value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("name", value.Name);
        writer.WriteString("topic", value.Topic);
        writer.WriteEndObject();
    }
}
