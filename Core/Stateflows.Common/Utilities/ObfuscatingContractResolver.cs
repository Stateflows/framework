using System;
using System.ComponentModel;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Stateflows.Entities;

#nullable enable

namespace Stateflows.Common.Utilities;

internal sealed class ObfuscatingContractResolver(IStateflowsObfuscator obfuscator, bool useCamelCase)
    : DefaultContractResolver
{
    protected override string ResolvePropertyName(string propertyName)
        => useCamelCase ? camelCase.GetPropertyName(propertyName, false) : base.ResolvePropertyName(propertyName);

    private readonly CamelCaseNamingStrategy camelCase = new() { ProcessDictionaryKeys = true, OverrideSpecifiedNames = true };

    protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
    {
        var property = base.CreateProperty(member, memberSerialization);
        if (property.Ignored || property.ValueProvider is null) return property;
        var type = property.PropertyType!;
        if (type.IsValueType && property.AttributeProvider?.GetAttributes(typeof(DefaultValueAttribute), true).Count == 0)
            property.DefaultValue = Activator.CreateInstance(type);
        property.ValueProvider = new ObfuscatingValueProvider(property.ValueProvider, obfuscator, member);
        // Resolve the output's runtime type: a policy can replace a number or an object with a mask.
        property.PropertyType = typeof(object);
        if (property.Converter is { } converter)
            property.Converter = new OutputConverter(converter, type);
        if (property.ItemConverter is { } itemConverter)
            property.ItemConverter = new ObfuscatingItemConverter(obfuscator, itemConverter);
        return property;
    }

    protected override JsonArrayContract CreateArrayContract(Type objectType)
    {
        var contract = base.CreateArrayContract(objectType);
        contract.ItemConverter = new ObfuscatingItemConverter(obfuscator, contract.ItemConverter);
        return contract;
    }

    protected override JsonDictionaryContract CreateDictionaryContract(Type objectType)
    {
        var contract = base.CreateDictionaryContract(objectType);
        contract.DictionaryKeyResolver = useCamelCase ? name => camelCase.GetDictionaryKey(name) : contract.DictionaryKeyResolver;
        contract.ItemConverter = new ObfuscatingItemConverter(obfuscator, contract.ItemConverter);
        return contract;
    }

    private sealed class ObfuscatingValueProvider(IValueProvider inner, IStateflowsObfuscator obfuscator, MemberInfo member)
        : IValueProvider
    {
        public object? GetValue(object target)
        {
            var value = inner.GetValue(target);
            if (target is EntityValueData data && member.Name == nameof(EntityValueData.SerializedValues) &&
                value is Dictionary<string, object> values)
            {
                var type = Type.GetType(data.InterfaceType, throwOnError: true)!;
                var fields = EntityValue.Fields(type, data.Schema).ToDictionary(property => property.Name);
                value = values.ToDictionary(pair => pair.Key,
                    pair => obfuscator.Obfuscate(pair.Value, fields.GetValueOrDefault(pair.Key)));
            }
            return obfuscator.Obfuscate(value, member);
        }
        public void SetValue(object target, object? value) => inner.SetValue(target, value);
    }

    private sealed class OutputConverter(JsonConverter inner, Type inputType) : JsonConverter
    {
        public override bool CanRead => false;
        public override bool CanConvert(Type objectType) => true;
        public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
            => throw new NotSupportedException();
        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
        {
            if (value is not null && inputType.IsInstanceOfType(value) && inner.CanWrite)
                inner.WriteJson(writer, value, serializer);
            else
                serializer.Serialize(writer, value);
        }
    }

    private sealed class ObfuscatingItemConverter(IStateflowsObfuscator obfuscator, JsonConverter? inner) : JsonConverter
    {
        public override bool CanRead => false;
        public override bool CanConvert(Type objectType) => true;
        public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
            => throw new NotSupportedException();
        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
        {
            var output = obfuscator.Obfuscate(value, null);
            if (inner is { CanWrite: true } && output is not null && value?.GetType().IsInstanceOfType(output) == true)
                inner.WriteJson(writer, output, serializer);
            else
                serializer.Serialize(writer, output);
        }
    }
}
