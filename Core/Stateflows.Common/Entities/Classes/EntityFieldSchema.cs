using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Stateflows.Common.Utilities;

namespace Stateflows.Entities;

internal static class EntityFieldSchema
{
    internal static void ValidateDeletableProperty(MemberInfo member)
    {
        var type = member switch
        {
            PropertyInfo property when property.SetMethod != null => property.PropertyType,
            FieldInfo field when !field.IsInitOnly => field.FieldType,
            _ => throw new InvalidOperationException($"Field '{member.Name}' must be writable to allow deletion.")
        };
        var nullable = Nullable.GetUnderlyingType(type) != null ||
            (!type.IsValueType && member switch
            {
                PropertyInfo property => new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable,
                FieldInfo field => new NullabilityInfoContext().Create(field).WriteState == NullabilityState.Nullable,
                _ => false
            });
        if (!nullable)
            throw new InvalidOperationException($"Field '{member.Name}' must be nullable to allow deletion.");
    }

    internal static bool IsCollection(Type type)
        => type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(IList<>) ||
            type.GetGenericTypeDefinition() == typeof(IDictionary<,>));

    internal static void ValidateCollectionProperty(PropertyInfo property, string path)
    {
        if (!IsCollection(property.PropertyType))
            throw new InvalidOperationException($"Collection field '{path}.{property.Name}' must use IList<T> or IDictionary<TKey, TValue>.");
        if (property.GetMethod == null || property.SetMethod != null ||
            DefaultInterfaceImplementationInvoker.HasDefaultImplementation(property.GetMethod))
            throw new InvalidOperationException($"Collection field '{path}.{property.Name}' must declare an abstract getter and no setter.");
        if (property.GetCustomAttribute<DefaultValueAttribute>() != null)
            throw new InvalidOperationException($"Collection field '{path}.{property.Name}' cannot declare a default value.");
    }

    internal static void ValidateStructuredProperty(PropertyInfo property, string path)
    {
        if (!EntityValue.IsFieldInterface(property.PropertyType))
            throw new InvalidOperationException($"Structured field '{path}.{property.Name}' must use an interface type.");
        if (property.GetMethod == null ||
            DefaultInterfaceImplementationInvoker.HasDefaultImplementation(property.GetMethod))
            throw new InvalidOperationException($"Structured field '{path}.{property.Name}' must declare an abstract getter.");
        var access = property.GetCustomAttributes(true).OfType<IScalarEntityFieldAttribute>().FirstOrDefault();
        if (access?.CanSet == true && property.SetMethod == null)
            throw new InvalidOperationException($"Structured field '{path}.{property.Name}' must be writable to allow Set access.");
        if (access?.CanDelete == true)
            ValidateDeletableProperty(property);
        if (property.GetCustomAttribute<DefaultValueAttribute>() != null)
            throw new InvalidOperationException($"Structured field '{path}.{property.Name}' cannot declare a default value.");
    }

    internal static void Validate(Type type, string path)
        => Validate(type, path, new HashSet<Type>(), isField: true);

    private static void Validate(Type type, string path, HashSet<Type> visited, bool isField)
    {
        var concreteCollection = !type.IsInterface && type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type);
        if (concreteCollection && isField)
            throw new InvalidOperationException(
                $"Collection field '{path}' must use a collection interface rather than '{type.FullName}'.");

        var dictionary = type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        if (dictionary != null && EntityValue.ContainsFieldInterface(dictionary.GenericTypeArguments[0]))
            throw new InvalidOperationException($"Dictionary field '{path}' cannot use a field interface as its key type.");

        if (!type.IsInterface)
        {
            if (type.GetInterfaces().Any(EntityValue.IsSerializableFieldInterface))
                throw new InvalidOperationException($"Structured field '{path}' cannot use concrete type '{type.FullName}'.");
            if (concreteCollection && type.IsArray)
                Validate(type.GetElementType()!, $"{path}[]", visited, isField: false);
            else if (concreteCollection && type.IsGenericType)
            {
                foreach (var argument in type.GenericTypeArguments)
                    Validate(argument, $"{path}[]", visited, isField: false);
            }
            return;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(IList<>))
            {
                Validate(type.GenericTypeArguments[0], $"{path}[]", visited, isField: false);
                return;
            }
            if (definition == typeof(IDictionary<,>))
            {
                Validate(type.GenericTypeArguments[0], $"{path}.Key", visited, isField: false);
                Validate(type.GenericTypeArguments[1], $"{path}.Value", visited, isField: false);
                return;
            }
        }

        if (!visited.Add(type))
            return;

        if (EntityValue.IsFieldInterface(type))
            EntityValue.RegisterStructuredType(type);
        var fields = EntityValue.Fields(type);
        var interfaces = type.GetInterfaces().Prepend(type);
        foreach (var member in interfaces.SelectMany(item => item.GetMembers()).Distinct())
        {
            if (member.GetCustomAttributes(true).OfType<IEntityOperationAttribute>().Any())
                throw new InvalidOperationException(
                    $"Structured field interface '{type.FullName}' cannot declare projections, mutations or queries.");

            if (member is PropertyInfo property && fields.Contains(property))
            {
                if (property.GetMethod == null || property.GetIndexParameters().Length != 0)
                    throw new InvalidOperationException($"Structured field '{path}.{property.Name}' must declare a non-indexed getter.");
                var hasDefault = property.GetCustomAttribute<DefaultValueAttribute>() != null;
                var fieldAttributes = property.GetCustomAttributes(true).OfType<IEntityFieldAttribute>().ToArray();
                if (fieldAttributes.Length > 1)
                    throw new InvalidOperationException($"Field '{path}.{property.Name}' cannot have multiple field attributes.");
                if (fieldAttributes.OfType<IScalarEntityFieldAttribute>().Any(attribute => attribute.CanDelete))
                    ValidateDeletableProperty(property);
                if (IsCollection(property.PropertyType))
                {
                    if (fieldAttributes.Length != 0 && fieldAttributes[0] is not ICollectionEntityFieldAttribute)
                        throw new InvalidOperationException($"Collection field '{path}.{property.Name}' must use [CollectionField], not [Field].");
                    ValidateCollectionProperty(property, path);
                    Validate(property.PropertyType, $"{path}.{property.Name}", visited, isField: true);
                    continue;
                }
                if (fieldAttributes.OfType<ICollectionEntityFieldAttribute>().Any())
                    throw new InvalidOperationException($"Field '{path}.{property.Name}' is not a collection field.");
                if (property.PropertyType.IsInterface && !typeof(IEnumerable).IsAssignableFrom(property.PropertyType) &&
                    fieldAttributes.Length != 0 && fieldAttributes[0] is not IStructuredEntityFieldAttribute)
                    throw new InvalidOperationException($"Structured field '{path}.{property.Name}' must use [StructuredField], not [Field].");
                if (EntityValue.IsFieldInterface(property.PropertyType))
                {
                    ValidateStructuredProperty(property, path);
                }
                else if (property.SetMethod == null)
                {
                    if (fieldAttributes.OfType<IStructuredEntityFieldAttribute>().Any())
                        throw new InvalidOperationException($"Field '{path}.{property.Name}' is not a structured field.");
                    if (hasDefault || !DefaultInterfaceImplementationInvoker.HasDefaultImplementation(property.GetMethod))
                        throw new InvalidOperationException($"Computed structured field '{path}.{property.Name}' must provide a default getter and cannot declare a default value.");
                }
                else if (fieldAttributes.OfType<IStructuredEntityFieldAttribute>().Any())
                    throw new InvalidOperationException($"Field '{path}.{property.Name}' is not a structured field.");
                else if (hasDefault && !property.TryGetValidatedDefaultValueForProperty(out _, out var error))
                    throw new InvalidOperationException(error);
                Validate(property.PropertyType, $"{path}.{property.Name}", visited, isField: true);
            }
        }
    }
}
