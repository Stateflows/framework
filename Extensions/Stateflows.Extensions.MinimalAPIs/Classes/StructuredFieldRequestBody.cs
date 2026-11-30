using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Stateflows.Entities;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class StructuredFieldRequestBody<T> : RequestBody<T>
{
    public static async ValueTask<StructuredFieldRequestBody<T>?> BindAsync(HttpContext context, ParameterInfo parameter)
        => await ReadAsync(context);

    internal static async Task<StructuredFieldRequestBody<T>?> ReadAsync(HttpContext context)
    {
        var defaults = context.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var options = new JsonSerializerOptions(defaults);
        options.Converters.Insert(0, new StructuredFieldJsonConverterFactory());
        try
        {
            return await context.Request.ReadFromJsonAsync<StructuredFieldRequestBody<T>>(options, context.RequestAborted);
        }
        catch (JsonException exception)
        {
            throw new BadHttpRequestException("Invalid structured entity field JSON.", StatusCodes.Status400BadRequest, exception);
        }
    }
}

internal sealed class StructuredFieldJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => EntityValue.IsSerializableFieldInterface(typeToConvert);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        => (JsonConverter)Activator.CreateInstance(typeof(StructuredFieldJsonConverter<>).MakeGenericType(typeToConvert))!;

    private sealed class StructuredFieldJsonConverter<T> : JsonConverter<T> where T : class
    {
        private static readonly PropertyInfo[] Fields = EntityValue.Fields(typeof(T))
            .Where(property => property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always)
            .ToArray();

        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException($"Expected an object for '{typeof(T).FullName}'.");

            var value = EntityValue.Create<T>();
            Populate(value, document.RootElement, options);
            return value;
        }

        private static void Populate(object value, JsonElement document, JsonSerializerOptions options)
        {
            var proxy = (EntityValueProxy)value;
            var type = Type.GetType(proxy.Data.InterfaceType, throwOnError: true)!;
            foreach (var property in EntityValue.Fields(type, proxy.Data.Schema))
            {
                var name = GetName(property, options);
                var element = document.EnumerateObject()
                    .Where(item => string.Equals(item.Name, name, options.PropertyNameCaseInsensitive
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    .Select(item => (JsonElement?)item.Value)
                    .FirstOrDefault();
                if (element.HasValue && EntityValue.IsFieldInterface(property.PropertyType))
                {
                    if (element.Value.ValueKind != JsonValueKind.Null)
                        Populate(property.GetValue(value)!, element.Value, options);
                }
                else if (element.HasValue && property.SetMethod != null)
                    property.SetValue(value, element.Value.Deserialize(property.PropertyType, options));
            }
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var property in Fields)
            {
                writer.WritePropertyName(GetName(property, options));
                var uninitialized = value is EntityValueProxy proxy &&
                    EntityValue.IsFieldInterface(property.PropertyType) &&
                    !proxy.Data.Values.ContainsKey(property.Name);
                JsonSerializer.Serialize(writer, uninitialized ? null : property.GetValue(value), property.PropertyType, options);
            }
            writer.WriteEndObject();
        }

        private static string GetName(PropertyInfo property, JsonSerializerOptions options)
            => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                ?? options.PropertyNamingPolicy?.ConvertName(property.Name)
                ?? property.Name;
    }
}
