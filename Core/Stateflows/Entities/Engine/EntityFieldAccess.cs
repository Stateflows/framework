using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Attributes;

namespace Stateflows.Entities.Engine;

internal static class EntityFieldAccess
{
    private static FieldAccess ScalarAccess(PropertyInfo property, StructuredValueSchema? schema)
        => schema != null
            ? schema.Access.TryGetValue(property.Name, out var access) ? (FieldAccess)access : FieldAccess.None
            : property.GetCustomAttribute<FieldAttribute>()?.Access ?? FieldAccess.None;

    private static CollectionFieldAccess CollectionAccess(PropertyInfo property, StructuredValueSchema? schema)
        => schema != null
            ? schema.Access.TryGetValue(property.Name, out var access) ? (CollectionFieldAccess)access : CollectionFieldAccess.None
            : property.GetCustomAttribute<CollectionFieldAttribute>()?.Access ?? CollectionFieldAccess.None;

    internal static bool CanReplace(Type type, StructuredValueSchema? schema)
        => CanReplace(type, schema, new HashSet<(Type, StructuredValueSchema?)>());

    private static bool CanReplace(Type type, StructuredValueSchema? schema, HashSet<(Type, StructuredValueSchema?)> visited)
    {
        var dictionary = FindInterface(type, typeof(IDictionary<,>));
        if (dictionary != null)
            return CanReplace(dictionary.GenericTypeArguments[1], null, visited);
        var list = FindInterface(type, typeof(IList<>));
        if (list != null)
            return CanReplace(list.GenericTypeArguments[0], null, visited);
        if (!EntityValue.IsFieldInterface(type) || !visited.Add((type, schema)))
            return true;
        if (schema != null && EntityValue.Fields(type).Any(property => !schema.Fields.ContainsKey(property.Name)))
            return false;
        foreach (var property in EntityValue.Fields(type, schema))
        {
            StructuredValueSchema? childSchema = null;
            schema?.Fields.TryGetValue(property.Name, out childSchema);
            if (EntityFieldSchema.IsCollection(property.PropertyType))
            {
                var required = CollectionFieldAccess.Insert | CollectionFieldAccess.Update | CollectionFieldAccess.Delete;
                if ((CollectionAccess(property, schema) & required) != required ||
                    !CanReplace(property.PropertyType, null, visited))
                    return false;
            }
            else if (!ScalarAccess(property, schema).HasFlag(FieldAccess.Set) || property.SetMethod == null ||
                !CanReplace(property.PropertyType, childSchema, visited))
                return false;
        }
        return true;
    }

    internal static bool TryPrepareWrite(Type type, object? value, StructuredValueSchema? schema, out object? prepared)
    {
        prepared = null;
        if (!CanReplace(type, schema))
            return false;
        return TryPrepareWrite(type, value, schema, new HashSet<object>(ReferenceEqualityComparer.Instance), out prepared);
    }

    private static bool TryPrepareWrite(Type type, object? value, StructuredValueSchema? schema,
        HashSet<object> active, out object? prepared)
    {
        prepared = value;
        if (value == null || !EntityValue.ContainsFieldInterface(type))
            return true;
        if (!active.Add(value))
            return false;
        try
        {
            if (EntityValue.IsFieldInterface(type))
            {
                var source = value switch
                {
                    EntityValueProxy proxy => proxy.Data,
                    EntityValueData data => data,
                    _ => null
                };
                if (source == null)
                    return false;
                var actualType = Type.GetType(source.InterfaceType, throwOnError: true)!;
                if (!type.IsAssignableFrom(actualType) || !CanReplace(actualType, schema))
                    return false;
                var copy = EntityValue.CreateData(actualType, schema);
                foreach (var property in EntityValue.Fields(actualType, schema))
                {
                    if (!source.Values.TryGetValue(property.Name, out var child))
                        continue;
                    StructuredValueSchema? childSchema = null;
                    schema?.Fields.TryGetValue(property.Name, out childSchema);
                    if (!TryPrepareWrite(property.PropertyType, child, childSchema, active, out var preparedChild))
                        return false;
                    copy.Values[property.Name] = preparedChild!;
                }
                prepared = EntityValue.Create(type, copy, false);
                return true;
            }
            if (type.IsArray && value is Array array)
            {
                if (array.Rank != 1)
                    return false;
                var elementType = type.GetElementType()!;
                var copy = Array.CreateInstance(elementType, array.Length);
                for (var index = 0; index < array.Length; index++)
                {
                    if (!TryPrepareWrite(elementType, array.GetValue(index), null, active, out var item))
                        return false;
                    copy.SetValue(item, index);
                }
                prepared = copy;
                return true;
            }
            var dictionary = FindInterface(type, typeof(IDictionary<,>));
            if (dictionary != null && value is IDictionary entries)
            {
                var arguments = dictionary.GenericTypeArguments;
                var copy = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(arguments))!;
                if (!type.IsInstanceOfType(copy))
                    return false;
                foreach (DictionaryEntry entry in entries)
                {
                    if (!TryPrepareWrite(arguments[1], entry.Value, null, active, out var item))
                        return false;
                    copy.Add(entry.Key, item);
                }
                prepared = copy;
                return true;
            }
            var list = FindInterface(type, typeof(IList<>));
            if (list != null && value is IEnumerable items)
            {
                var elementType = list.GenericTypeArguments[0];
                var copy = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
                if (!type.IsInstanceOfType(copy))
                    return false;
                foreach (var item in items)
                {
                    if (!TryPrepareWrite(elementType, item, null, active, out var preparedItem))
                        return false;
                    copy.Add(preparedItem);
                }
                prepared = copy;
                return true;
            }
            return false;
        }
        finally
        {
            active.Remove(value);
        }
    }

    internal static object? FilterRead(Type type, object? value, StructuredValueSchema? schema = null)
    {
        if (value == null)
            return null;
        if (EntityValue.IsFieldInterface(type))
        {
            var proxy = value is EntityValueData data ? EntityValue.Create(type, data, false) : value;
            var source = ((EntityValueProxy)proxy).Data;
            var storedType = Type.GetType(source.InterfaceType, throwOnError: true)!;
            var filtered = new StructuredValueSchema();
            var copy = EntityValue.CreateData(storedType, filtered);
            foreach (var property in EntityValue.Fields(type, schema))
            {
                var collection = EntityFieldSchema.IsCollection(property.PropertyType);
                var allowed = collection
                    ? CollectionAccess(property, schema).HasFlag(CollectionFieldAccess.Get)
                    : ScalarAccess(property, schema).HasFlag(FieldAccess.Get);
                if (!allowed)
                    continue;
                StructuredValueSchema? childSchema = null;
                schema?.Fields.TryGetValue(property.Name, out childSchema);
                filtered.Fields.Add(property.Name, childSchema);
                filtered.Access[property.Name] = collection ? (int)CollectionAccess(property, schema) : (int)ScalarAccess(property, schema);
                if (source.Values.TryGetValue(property.Name, out var child))
                    copy.Values[property.Name] = FilterRead(property.PropertyType, child, childSchema)!;
                else if (property.SetMethod == null && DefaultInterfaceImplementationInvoker.HasDefaultImplementation(property.GetMethod!))
                    copy.Values[property.Name] = FilterRead(property.PropertyType, property.GetValue(proxy), childSchema)!;
                else if (EntityValue.IsFieldInterface(property.PropertyType))
                    copy.Values[property.Name] = null!;
            }
            return EntityValue.Create(type, copy, true);
        }
        if (type.IsArray && value is Array array)
        {
            if (array.Rank != 1)
                throw new InvalidOperationException($"Cannot filter multidimensional array '{type.FullName}'.");
            var elementType = type.GetElementType()!;
            var copy = Array.CreateInstance(elementType, array.Length);
            for (var index = 0; index < array.Length; index++)
                copy.SetValue(FilterRead(elementType, array.GetValue(index)), index);
            return copy;
        }
        var dictionary = FindInterface(type, typeof(IDictionary<,>));
        if (dictionary != null && value is IDictionary entries)
        {
            var arguments = dictionary.GenericTypeArguments;
            var copy = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(arguments))!;
            if (!type.IsInstanceOfType(copy))
                throw new InvalidOperationException($"Cannot filter collection type '{type.FullName}'.");
            foreach (DictionaryEntry entry in entries)
                copy.Add(entry.Key, FilterRead(arguments[1], entry.Value));
            return copy;
        }
        var list = FindInterface(type, typeof(IList<>));
        if (list != null && value is IEnumerable items)
        {
            var elementType = list.GenericTypeArguments[0];
            var copy = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
            if (!type.IsInstanceOfType(copy))
                throw new InvalidOperationException($"Cannot filter collection type '{type.FullName}'.");
            foreach (var item in items)
                copy.Add(FilterRead(elementType, item));
            return copy;
        }
        if (EntityValue.ContainsFieldInterface(type))
            throw new InvalidOperationException($"Cannot filter structured values in '{type.FullName}'.");
        return value;
    }

    private static Type? FindInterface(Type type, Type definition)
        => type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == definition);
}
