using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Newtonsoft.Json;
using Stateflows.Common.Utilities;

namespace Stateflows.Entities;

/// <summary>Creates structured values for entity collection fields.</summary>
public static class EntityValue
{
    private static readonly ConcurrentDictionary<Type, byte> RegisteredTypes = new();
    /// <summary>Creates a mutable value implementing a structured field interface.</summary>
    /// <typeparam name="T">The structured field interface.</typeparam>
    /// <returns>A new structured value.</returns>
    public static T Create<T>() where T : class => (T)Create(typeof(T));

    internal static object Create(Type type)
    {
        EntityFieldSchema.Validate(type, type.FullName ?? type.Name);
        RegisterStructuredType(type);
        return Create(type, CreateData(type), false);
    }

    internal static void RegisterStructuredType(Type type) => RegisteredTypes.TryAdd(type, 0);

    internal static bool IsSerializableFieldInterface(Type type)
        => IsFieldInterface(type) && (RegisteredTypes.ContainsKey(type) ||
            type.GetInterfaces().Prepend(type).SelectMany(item => item.GetProperties())
                .Any(property => property.GetCustomAttributes(true).OfType<IEntityFieldAttribute>().Any()));

    internal static object Create(Type type, EntityValueData data, bool readOnly)
    {
        if (!IsFieldInterface(type))
            throw new InvalidOperationException($"'{type.FullName}' must be an interface declaring entity fields.");
        var storedType = Type.GetType(data.InterfaceType, throwOnError: true)!;
        if (!type.IsAssignableFrom(storedType))
            throw new InvalidOperationException($"Stored entity value does not match interface '{type.FullName}'.");
        var result = DispatchProxy.Create(storedType, typeof(EntityValueProxy));
        ((EntityValueProxy)result).Initialize(result, data, readOnly);
        return result;
    }

    internal static bool IsFieldInterface(Type type)
        => type.IsInterface && !typeof(IEnumerable).IsAssignableFrom(type) && type.GetInterfaces().Prepend(type)
            .SelectMany(item => item.GetProperties()).Any();

    internal static bool ContainsFieldInterface(Type type)
    {
        if (IsFieldInterface(type))
            return true;
        if (type.IsArray)
            return ContainsFieldInterface(type.GetElementType()!);
        if (!type.IsGenericType)
            return false;
        return typeof(IEnumerable).IsAssignableFrom(type) &&
            type.GenericTypeArguments.Any(ContainsFieldInterface);
    }

    internal static PropertyInfo[] Fields(Type type, StructuredValueSchema? schema = null)
    {
        var properties = type.GetInterfaces().Prepend(type).SelectMany(item => item.GetProperties()).Distinct().ToArray();
        if (schema != null)
            return properties.Where(property => schema.Fields.ContainsKey(property.Name)).ToArray();
        var marked = properties.Where(property => property.GetCustomAttributes(true).OfType<IEntityFieldAttribute>().Any()).ToArray();
        return marked.Length != 0 ? marked : properties;
    }

    internal static void ValidateStoredValue(Type type, object? value)
        => ValidateStoredValue(type, value, new HashSet<object>(ReferenceEqualityComparer.Instance));

    private static void ValidateStoredValue(Type type, object? value, HashSet<object> visited)
    {
        if (value == null || !visited.Add(value))
            return;
        if (IsFieldInterface(type))
        {
            var data = value switch
            {
                EntityValueProxy proxy => proxy.Data,
                EntityValueData stored => stored,
                _ => throw new InvalidOperationException($"Structured value for '{type.FullName}' must be created by EntityValue.Create.")
            };
            var storedType = Type.GetType(data.InterfaceType, throwOnError: true)!;
            if (!type.IsAssignableFrom(storedType))
                throw new InvalidOperationException($"Structured value '{storedType.FullName}' is not assignable to '{type.FullName}'.");
            foreach (var property in Fields(storedType, data.Schema))
                if (data.Values.TryGetValue(property.Name, out var child))
                    ValidateStoredValue(property.PropertyType, child, visited);
            return;
        }
        if (type.IsArray && value is IEnumerable array)
        {
            foreach (var item in array)
                ValidateStoredValue(type.GetElementType()!, item, visited);
            return;
        }
        var dictionary = type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        if (dictionary != null && value is IEnumerable entries)
        {
            var itemType = typeof(KeyValuePair<,>).MakeGenericType(dictionary.GenericTypeArguments);
            var valueProperty = itemType.GetProperty("Value")!;
            foreach (var entry in entries)
            {
                var item = entry is DictionaryEntry pair ? pair.Value : valueProperty.GetValue(entry);
                ValidateStoredValue(dictionary.GenericTypeArguments[1], item, visited);
            }
            return;
        }
        var list = type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IList<>));
        if (list != null && value is IEnumerable items)
            foreach (var item in items)
                ValidateStoredValue(list.GenericTypeArguments[0], item, visited);
    }

    internal static EntityValueData CreateData(Type type, StructuredValueSchema? schema = null)
    {
        if (!IsFieldInterface(type))
            throw new InvalidOperationException($"'{type.FullName}' must be an interface declaring entity fields.");

        var data = new EntityValueData { InterfaceType = type.AssemblyQualifiedName!, Schema = schema };
        foreach (var property in Fields(type, schema))
        {
            if (property.SetMethod == null && !EntityFieldSchema.IsCollection(property.PropertyType))
                continue;
            var valueType = property.PropertyType;
            if (property.TryGetValidatedDefaultValueForProperty(out var defaultValue, out var error))
                data.Values[property.Name] = defaultValue!;
            else if (error != null)
                throw new InvalidOperationException(error);
            else if (valueType.IsGenericType && valueType.GetGenericTypeDefinition() == typeof(IList<>))
                data.Values[property.Name] = Activator.CreateInstance(typeof(List<>).MakeGenericType(valueType.GenericTypeArguments))!;
            else if (valueType.IsGenericType && valueType.GetGenericTypeDefinition() == typeof(IDictionary<,>))
                data.Values[property.Name] = Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(valueType.GenericTypeArguments))!;
        }
        return data;
    }
}

internal sealed class StructuredValueSchema
{
    public Dictionary<string, StructuredValueSchema?> Fields { get; set; } = [];
    public Dictionary<string, int> Access { get; set; } = [];
}

internal sealed class EntityValueData
{
    public EntityValueData() { }
    public string InterfaceType { get; set; } = "";
    public StructuredValueSchema? Schema { get; set; }
    [JsonIgnore]
    public Dictionary<string, object> Values { get; set; } = [];

    [JsonIgnore]
    private readonly Dictionary<string, string> lazyDefaults = [];

    [JsonProperty("Values", ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, object> SerializedValues
    {
        get => Values.Where(item => !lazyDefaults.TryGetValue(item.Key, out var baseline) ||
                StateflowsJsonConverter.SerializePolymorphicObject(item.Value) != baseline)
            .ToDictionary(item => item.Key, item => item.Value);
        set => Values = value;
    }

    internal EntityValueData InitializeLazy(string name, Type type)
    {
        StructuredValueSchema? childSchema = null;
        if (Schema != null)
            Schema.Fields.TryGetValue(name, out childSchema);
        var data = EntityValue.CreateData(type, childSchema);
        Values[name] = data;
        lazyDefaults[name] = StateflowsJsonConverter.SerializePolymorphicObject(data);
        return data;
    }
}

internal class EntityValueProxy : DispatchProxy
{
    private object proxy = null!;
    private bool readOnly;
    internal EntityValueData Data { get; private set; } = null!;

    internal void Initialize(object instance, EntityValueData data, bool isReadOnly)
    {
        proxy = instance;
        Data = data;
        readOnly = isReadOnly;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var method = targetMethod ?? throw new ArgumentNullException(nameof(targetMethod));
        var arguments = args ?? [];
        if (method.DeclaringType == typeof(object))
        {
            return method.Name switch
            {
                nameof(ToString) => $"{Data.InterfaceType} value",
                nameof(GetHashCode) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(proxy),
                nameof(Equals) => ReferenceEquals(proxy, arguments.SingleOrDefault()),
                _ => null
            };
        }

        if (method.IsSpecialName && (method.Name.StartsWith("get_") || method.Name.StartsWith("set_")))
        {
            var name = method.Name.Substring(4);
            var property = method.DeclaringType!.GetProperty(name)
                ?? throw new InvalidOperationException($"Property '{name}' is not defined on '{method.DeclaringType.FullName}'.");
            if (!EntityValue.Fields(method.DeclaringType, Data.Schema).Any(field => field.Name == name))
                throw new InvalidOperationException($"Property '{property.Name}' is not an entity field.");
            if (method.Name.StartsWith("set_"))
            {
                if (readOnly)
                    throw new InvalidOperationException($"Cannot set field '{name}' during a read-only entity operation.");
                if (EntityFieldSchema.IsCollection(property.PropertyType))
                    throw new InvalidOperationException($"Field '{name}' cannot be replaced.");
                EntityValue.ValidateStoredValue(property.PropertyType, arguments[0]);
                Data.Values[name] = arguments[0] is EntityValueProxy structured ? structured.Data : arguments[0]!;
                return null;
            }
            if (property.SetMethod == null && !Data.Values.ContainsKey(name) && DefaultInterfaceImplementationInvoker.HasDefaultImplementation(method))
                return DefaultInterfaceImplementationInvoker.Invoke(proxy, method, []);
            if (!Data.Values.TryGetValue(name, out var value) && EntityValue.IsFieldInterface(property.PropertyType))
                value = Data.InitializeLazy(name, property.PropertyType);
            if (value == null && !Data.Values.ContainsKey(name))
                return property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null;
            if (value is EntityValueData nested)
                return EntityValue.Create(property.PropertyType, nested, readOnly);
            if (value is EntityValueProxy nestedProxy)
                return EntityValue.Create(property.PropertyType, nestedProxy.Data, readOnly);
            if (value == null || property.PropertyType.IsInstanceOfType(value))
                return value;
            if (value is JsonElement element)
                return System.Text.Json.JsonSerializer.Deserialize(element.GetRawText(), property.PropertyType);
            var targetType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (targetType.IsEnum)
                return value is string text ? Enum.Parse(targetType, text) : Enum.ToObject(targetType, value);
            return Convert.ChangeType(value, targetType);
        }

        if (DefaultInterfaceImplementationInvoker.HasDefaultImplementation(method))
            return DefaultInterfaceImplementationInvoker.Invoke(proxy, method, arguments);
        throw new InvalidOperationException($"Method '{method.Name}' cannot be invoked on a structured value.");
    }
}
