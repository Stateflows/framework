using System;
using System.Diagnostics;
using JsonElement = System.Text.Json.JsonElement;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Stateflows.Entities;

namespace Stateflows.Common.Utilities
{
    /// <summary>Serializes and clones Stateflows data using Newtonsoft.Json settings that ignore reference loops.</summary>
    /// <remarks>Polymorphic operations include CLR type metadata and are intended for trusted Stateflows data, not untrusted JSON.</remarks>
    public static class StateflowsJsonConverter
    {
        internal static JsonSerializer CreatePolymorphicSerializer()
            => JsonSerializer.CreateDefault(PolymorphicSettings);

        private static readonly JsonSerializerSettings PolymorphicCamelSettings = new JsonSerializerSettings()
        {
            TypeNameHandling = TypeNameHandling.All,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Converters = { new EntityValueJsonConverter(), new JsonElementConverter() }
        };

        private static readonly JsonSerializerSettings PolymorphicSettings = new JsonSerializerSettings()
        {
            TypeNameHandling = TypeNameHandling.All,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            Converters = { new EntityValueJsonConverter(), new JsonElementConverter() }
        };

        private static readonly JsonSerializerSettings CamelSettings = new JsonSerializerSettings()
        {
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Converters = { new EntityValueJsonConverter(), new JsonElementConverter() }
        };

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings()
        {
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            Converters = { new EntityValueJsonConverter(), new JsonElementConverter() }
        };

        /// <summary>Clones a reference value through a polymorphic JSON round trip.</summary>
        /// <typeparam name="T">The reference type of the value.</typeparam>
        /// <param name="value">The value to clone.</param>
        /// <returns>The deserialized clone when assignable to the requested type, or null.</returns>
        [DebuggerStepThrough]
        public static T CloneObject<T>(T value)
            where T : class
            => DeserializeObject<T>(SerializePolymorphicObject(value));

        /// <summary>Clones a value through a polymorphic JSON round trip.</summary>
        /// <typeparam name="T">The value type to return.</typeparam>
        /// <param name="value">The value to clone.</param>
        /// <returns>A deserialized value cast to the requested type.</returns>
        [DebuggerStepThrough]
        public static T Clone<T>(T value)
            => DeserializeObject<T>(SerializePolymorphicObject(value));

        /// <summary>
        /// Serializes an object to JSON including CLR type metadata.
        /// </summary>
        /// <param name="value">The object to serialize.</param>
        /// <param name="useCamelCase">Specifies, if names should be normalized to camelCase.</param>
        /// <param name="formatting">Formatting settings.</param>
        /// <returns>A JSON string representation of the object.</returns>
        [DebuggerStepThrough]
        public static string SerializePolymorphicObject(object value, bool useCamelCase = false, Formatting formatting = Formatting.None)
        {
            var settings = useCamelCase
                ? PolymorphicCamelSettings
                : PolymorphicSettings;
            var oldFormatting = settings.Formatting;
            settings.Formatting = formatting;
            var result = JsonConvert.SerializeObject(value, value?.GetType(), settings);
            settings.Formatting = oldFormatting;
            
            return result;
        }

        /// <summary>
        /// Serializes the specified object to a JSON string.
        /// </summary>
        /// <param name="value">The object to serialize.</param>
        /// <param name="useCamelCase">Specifies, if names should be normalized to camelCase.</param>
        /// <param name="formatting">Formatting settings.</param>
        /// <returns>A JSON string representation of the object.</returns>
        [DebuggerStepThrough]
        public static string SerializeObject(object value, bool useCamelCase = false, Formatting formatting = Formatting.None)
        {
            var settings = useCamelCase
                ? CamelSettings
                : Settings;
            var oldFormatting = settings.Formatting;
            settings.Formatting = formatting;
            var result = JsonConvert.SerializeObject(value, null, settings);
            settings.Formatting = oldFormatting;
            
            return result;
        }

        /// <summary>Serializes data with replacements supplied by the obfuscator, without modifying the source.</summary>
        public static string SerializeObfuscatedObject(object value, IStateflowsObfuscator obfuscator,
            bool useCamelCase = false, Formatting formatting = Formatting.None)
            => SerializeObfuscated(value, obfuscator, false, useCamelCase, formatting);

        /// <summary>Serializes obfuscated data with CLR type metadata, for trusted Stateflows data only.</summary>
        public static string SerializeObfuscatedPolymorphicObject(object value, IStateflowsObfuscator obfuscator,
            bool useCamelCase = false, Formatting formatting = Formatting.None)
            => SerializeObfuscated(value, obfuscator, true, useCamelCase, formatting);

        private static string SerializeObfuscated(object value, IStateflowsObfuscator obfuscator,
            bool polymorphic, bool useCamelCase, Formatting formatting)
        {
            ArgumentNullException.ThrowIfNull(obfuscator);
            var settings = new JsonSerializerSettings
            {
                TypeNameHandling = polymorphic ? TypeNameHandling.All : TypeNameHandling.None,
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                ContractResolver = new ObfuscatingContractResolver(obfuscator, useCamelCase),
                Formatting = formatting,
                Converters = { new EntityValueJsonConverter(obfuscator), new JsonElementConverter() }
            };
            return JsonConvert.SerializeObject(obfuscator.Obfuscate(value, null), settings);
        }

        /// <summary>
        /// Deserializes the JSON to a .NET object.
        /// </summary>
        /// <param name="value">The JSON to deserialize.</param>
        /// <returns>The deserialized object from the JSON string.</returns>
        [DebuggerStepThrough]
        public static object DeserializeObject(string value)
        {
            return RestoreEntityValue(JsonConvert.DeserializeObject(value, null, PolymorphicSettings));
        }

        /// <summary>
        /// Deserializes the JSON to the specified .NET type.
        /// </summary>
        /// <param name="value">The JSON to deserialize.</param>
        /// <param name="type">The <see cref="Type"/> of object being deserialized.</param>
        /// <returns>The deserialized object from the JSON string.</returns>
        [DebuggerStepThrough]
        public static object DeserializeObject(string value, Type type)
        {
            var result = JsonConvert.DeserializeObject(value, type, PolymorphicSettings);
            return type == typeof(object) ? RestoreEntityValue(result) : result;
        }

        /// <summary>
        /// Deserializes the JSON to the specified .NET type.
        /// </summary>
        /// <typeparam name="T">The type of the object to deserialize to.</typeparam>
        /// <param name="value">The JSON to deserialize.</param>
        /// <returns>The deserialized object from the JSON string.</returns>
        [DebuggerStepThrough]
        public static T DeserializeObject<T>(string value)
        {
            var result = JsonConvert.DeserializeObject<T>(value, PolymorphicSettings);
            return typeof(T) == typeof(object) ? (T)RestoreEntityValue(result) : result;
        }

        private static object RestoreEntityValue(object value)
            => value is EntityValueData data
                ? EntityValue.Create(Type.GetType(data.InterfaceType, throwOnError: true)!, data, readOnly: false)
                : value;
        
        /// <summary>Parses a JSON numeric token and converts its integer value to an enum.</summary>
        /// <typeparam name="T">The enum type represented by a 32-bit integer.</typeparam>
        /// <param name="value">The JSON numeric representation of the enum value.</param>
        /// <returns>The parsed value cast to the requested enum type.</returns>
        public static T ParseStringToEnum<T>(string value)
            => (T)(object)JToken.Parse(value).Value<int>();

        /// <summary>Parses a textual value using special handling for GUIDs and strings, or JSON conversion for other types.</summary>
        /// <typeparam name="T">The desired result type.</typeparam>
        /// <param name="value">The text to parse; GUID text is unquoted and other non-string values use JSON syntax.</param>
        /// <returns>The converted value.</returns>
        public static T ParseStringToTypedValue<T>(string value)
            => typeof(T) == typeof(Guid)
                ? (T)(object)Guid.Parse(value)
                : typeof(T) == typeof(string)
                    ? JToken.Parse($"\"{value}\"").Value<T>()
                    : JToken.Parse(value).Value<T>();
    }

    internal sealed class JsonElementConverter : JsonConverter
    {
        public override bool CanConvert(Type objectType) => objectType == typeof(JsonElement);

        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            => writer.WriteRawValue(((JsonElement)value).GetRawText());

        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            using var document = System.Text.Json.JsonDocument.Parse(JToken.ReadFrom(reader).ToString(Formatting.None));
            return document.RootElement.Clone();
        }
    }
}