using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Attributes;

namespace Stateflows.Entities.Registration;

internal sealed class EntityFieldDefinitions
{
    private readonly Dictionary<(Type Type, StructuredValueSchema? Schema), string> active = [];

    internal StructuredFieldDefinition Structured(Type type, StructuredValueSchema? schema, string id)
    {
        var key = (type, schema);
        if (active.TryGetValue(key, out var reference))
            return new StructuredFieldDefinition(id, type, [], reference);
        active.Add(key, id);
        try
        {
            var fields = EntityValue.Fields(type, schema).Select(property => Child(property, schema, $"{id}/{property.Name}")).ToArray();
            return new StructuredFieldDefinition(id, type, Array.AsReadOnly(fields), null);
        }
        finally
        {
            active.Remove(key);
        }
    }

    private StructuredChildFieldDefinition Child(PropertyInfo property, StructuredValueSchema? schema, string id)
    {
        var type = property.PropertyType;
        var isStructured = EntityValue.IsFieldInterface(type);
        var isCollection = EntityFieldSchema.IsCollection(type);
        StructuredValueSchema? childSchema = null;
        schema?.Fields.TryGetValue(property.Name, out childSchema);
        var access = schema != null
            ? schema.Access.TryGetValue(property.Name, out var scalarAccess) ? (FieldAccess)scalarAccess : FieldAccess.None
            : property.GetCustomAttribute<FieldAttribute>()?.Access ?? FieldAccess.None;
        var collectionAccess = schema != null
            ? schema.Access.TryGetValue(property.Name, out var flags) ? (CollectionFieldAccess)flags : CollectionFieldAccess.None
            : property.GetCustomAttribute<CollectionFieldAttribute>()?.Access ?? CollectionFieldAccess.None;
        object? defaultValue = null;
        var hasDefault = property.GetCustomAttribute<DefaultValueAttribute>() != null &&
            property.TryGetValidatedDefaultValueForProperty(out defaultValue, out _);
        return new StructuredChildFieldDefinition(property.Name, type,
            isCollection ? FieldAccess.None : access,
            isCollection ? collectionAccess : CollectionFieldAccess.None,
            !isStructured && !isCollection && property.SetMethod == null,
            hasDefault, defaultValue,
            isStructured ? Structured(type, childSchema, id) : null,
            isCollection ? Collection(type, id) : null);
    }

    internal CollectionFieldDefinition Collection(Type type, string id)
    {
        var dictionary = type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        var list = type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IList<>));
        var keyType = dictionary?.GenericTypeArguments[0];
        var elementType = dictionary?.GenericTypeArguments[1] ?? list?.GenericTypeArguments[0] ??
            (type.IsArray ? type.GetElementType() : null)
            ?? throw new InvalidOperationException($"Collection type '{type}' has no list or dictionary element type.");
        var structured = EntityValue.IsFieldInterface(elementType) ? Structured(elementType, null, $"{id}[]") : null;
        var nested = elementType.IsArray || elementType.GetInterfaces().Prepend(elementType).Any(candidate =>
            candidate.IsGenericType && (candidate.GetGenericTypeDefinition() == typeof(IList<>) ||
                                        candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>)))
            ? Collection(elementType, $"{id}[]") : null;
        return new CollectionFieldDefinition(type, keyType, elementType, structured, nested);
    }
}
