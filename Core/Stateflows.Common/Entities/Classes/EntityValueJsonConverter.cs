using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Stateflows.Common;

namespace Stateflows.Entities;

internal sealed class EntityValueJsonConverter(IStateflowsObfuscator obfuscator = null) : JsonConverter
{
    public override bool CanConvert(Type objectType)
        => typeof(EntityValueProxy).IsAssignableFrom(objectType) || EntityValue.IsFieldInterface(objectType);

    public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
    {
        if (value is EntityValueProxy proxy)
        {
            if (serializer.TypeNameHandling != TypeNameHandling.None)
            {
                serializer.Serialize(writer, proxy.Data);
                return;
            }

            var type = Type.GetType(proxy.Data.InterfaceType, throwOnError: true)!;
            writer.WriteStartObject();
            foreach (var property in EntityValue.Fields(type, proxy.Data.Schema))
            {
                writer.WritePropertyName(PropertyName(property, serializer));
                var uninitialized = EntityValue.IsFieldInterface(property.PropertyType) &&
                    !proxy.Data.Values.ContainsKey(property.Name);
                var field = uninitialized ? null : property.GetValue(value);
                if (obfuscator != null)
                    field = obfuscator.Obfuscate(field, property);
                serializer.Serialize(writer, field, obfuscator != null ? field?.GetType() : property.PropertyType);
            }
            writer.WriteEndObject();
        }
        else
            serializer.Serialize(writer, value, value.GetType());
    }

    public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
            return null;

        var token = JToken.Load(reader);
        var value = token.ToObject<object>(serializer);
        if (value is EntityValueData data)
        {
            var type = Type.GetType(data.InterfaceType, throwOnError: true)!;
            if (objectType.IsInterface && !objectType.IsAssignableFrom(type))
                throw new JsonSerializationException($"Entity value '{type.FullName}' is not assignable to '{objectType.FullName}'.");
            return EntityValue.Create(type, data, false);
        }
        if (value is JObject obj && EntityValue.IsSerializableFieldInterface(objectType))
        {
            var result = EntityValue.Create(objectType);
            foreach (var property in EntityValue.Fields(objectType))
            {
                if (obj.TryGetValue(PropertyName(property, serializer), StringComparison.OrdinalIgnoreCase, out var item))
                {
                    if (EntityValue.IsFieldInterface(property.PropertyType))
                    {
                        if (item.Type != JTokenType.Null)
                            PopulateStructured(property.GetValue(result)!, (JObject)item, serializer);
                    }
                    else if (EntityFieldSchema.IsCollection(property.PropertyType))
                        SetCollection(result, property, item, serializer);
                    else if (property.SetMethod != null)
                        property.SetValue(result, item.ToObject(property.PropertyType, serializer));
                }
            }
            return result;
        }
        if (value != null && objectType.IsInstanceOfType(value))
            return value;
        throw new JsonSerializationException($"Entity value cannot be read as '{objectType.FullName}'.");
    }

    private static void PopulateStructured(object value, JObject obj, JsonSerializer serializer)
    {
        var proxy = (EntityValueProxy)value;
        var type = Type.GetType(proxy.Data.InterfaceType, throwOnError: true)!;
        foreach (var property in EntityValue.Fields(type, proxy.Data.Schema))
        {
            if (!obj.TryGetValue(PropertyName(property, serializer), StringComparison.OrdinalIgnoreCase, out var item))
                continue;
            if (EntityValue.IsFieldInterface(property.PropertyType))
            {
                if (item.Type != JTokenType.Null)
                    PopulateStructured(property.GetValue(value)!, (JObject)item, serializer);
            }
            else if (EntityFieldSchema.IsCollection(property.PropertyType))
                SetCollection(value, property, item, serializer);
            else if (property.SetMethod != null)
                property.SetValue(value, item.ToObject(property.PropertyType, serializer));
        }
    }

    private static void SetCollection(object value, PropertyInfo property, JToken item, JsonSerializer serializer)
    {
        var collection = item.ToObject(property.PropertyType, serializer)
            ?? throw new JsonSerializationException($"Collection field '{property.Name}' cannot be null.");
        ((EntityValueProxy)value).Data.Values[property.Name] = collection;
    }

    private static string PropertyName(PropertyInfo property, JsonSerializer serializer)
        => serializer.ContractResolver is DefaultContractResolver resolver
            ? resolver.GetResolvedPropertyName(property.Name)
            : property.Name;
}
