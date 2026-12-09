using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Models;

namespace Stateflows.Entities.Engine;

internal sealed class EntityFieldPath
{
    private readonly object owner;
    private readonly PropertyInfo property;
    private readonly object? key;
    private readonly MethodInfo? append;
    private readonly MethodInfo? remove;

    private EntityFieldPath(FieldModel root, object owner, PropertyInfo property, object? key,
        Type valueType, FieldAccess access, CollectionFieldAccess collectionAccess, bool indexed,
        bool exists, MethodInfo? append, MethodInfo? remove, StructuredValueSchema? structuredSchema)
    {
        Root = root;
        this.owner = owner;
        this.property = property;
        this.key = key;
        ValueType = valueType;
        Access = access;
        Indexed = indexed;
        CollectionAccess = collectionAccess;
        Exists = exists;
        this.append = append;
        this.remove = remove;
        StructuredSchema = structuredSchema;
    }

    internal FieldModel Root { get; }
    internal Type ValueType { get; }
    internal FieldAccess Access { get; }
    internal bool Indexed { get; }
    internal bool Exists { get; }
    internal CollectionFieldAccess CollectionAccess { get; }
    internal object Owner => owner;
    internal PropertyInfo? ValidationProperty => Indexed ? null : property;
    internal StructuredValueSchema? StructuredSchema { get; }
    internal bool CanWrite => property.SetMethod != null &&
        (Indexed || !EntityFieldSchema.IsCollection(ValueType));
    internal bool CanDeleteElement => remove != null;
    internal object? GetValue() => property.GetValue(owner, Indexed ? [key] : null);
    internal void SetValue(object? value)
    {
        if (!Exists && append != null)
            append.Invoke(owner, [value]);
        else
            property.SetValue(owner, value, Indexed ? [key] : null);
    }
    internal void DeleteElement() => remove!.Invoke(owner, [key]);

    internal static bool TryResolve(string path, EntityModel model, Dictionary<string, object> values, bool write,
        out EntityFieldPath? result, out string error)
    {
        result = null;
        error = "Invalid field path.";
        if (!TryParse(path, out var parts) || parts.Count < 2 ||
            !model.Fields.TryGetValue(parts[0].Text, out var root))
            return false;

        var type = root.ValueType;
        var access = root.Access;
        var collectionAccess = root.CollectionAccess;
        var schema = root.StructuredSchema;
        var requireStructuredAccess = EntityValue.IsFieldInterface(type);
        values.TryGetValue(root.Name.GetFieldKey(), out var current);
        if (current is EntityValueData data)
            current = EntityValue.Create(type, data, false);

        for (var index = 1; index < parts.Count; index++)
        {
            if (requireStructuredAccess && !access.HasFlag(write ? FieldAccess.Set : FieldAccess.Get))
            {
                error = $"Access to an ancestor of '{path}' is not allowed.";
                return false;
            }
            if (current == null)
            {
                error = $"Cannot traverse null value in '{path}'.";
                return false;
            }

            var part = parts[index];
            object? key = null;
            MethodInfo? append = null;
            MethodInfo? remove = null;
            var exists = true;
            PropertyInfo? property;
            var indexed = part.Kind != PartKind.Member;
            if (!indexed)
            {
                if (!EntityValue.IsFieldInterface(type) || current is not EntityValueProxy proxy)
                {
                    error = $"'{part.Text}' is not a structured field in '{path}'.";
                    return false;
                }
                var storedType = Type.GetType(proxy.Data.InterfaceType, throwOnError: true)!;
                property = EntityValue.Fields(storedType, schema)
                    .FirstOrDefault(candidate => candidate.Name == part.Text);
                if (property == null)
                {
                    error = $"Field '{part.Text}' is not registered in '{path}'.";
                    return false;
                }
                access = schema != null
                    ? schema.Access.TryGetValue(property.Name, out var configured) ? (FieldAccess)configured : FieldAccess.None
                    : property.GetCustomAttribute<FieldAttribute>()?.Access ?? FieldAccess.None;
                collectionAccess = schema != null
                    ? schema.Access.TryGetValue(property.Name, out var collectionConfigured) ? (CollectionFieldAccess)collectionConfigured : CollectionFieldAccess.None
                    : property.GetCustomAttribute<CollectionFieldAttribute>()?.Access ?? CollectionFieldAccess.None;
                StructuredValueSchema? childSchema = null;
                schema?.Fields.TryGetValue(property.Name, out childSchema);
                schema = childSchema;
                type = property.PropertyType;
                requireStructuredAccess = EntityValue.IsFieldInterface(type);
            }
            else
            {
                var list = FindInterface(type, typeof(IList<>));
                var dictionary = FindInterface(type, typeof(IDictionary<,>));
                if (list != null && part.Kind == PartKind.Number &&
                    int.TryParse(part.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var listIndex))
                {
                    var countInterface = typeof(ICollection<>).MakeGenericType(list.GenericTypeArguments[0]);
                    var count = (int)countInterface.GetProperty(nameof(ICollection<object>.Count))!.GetValue(current)!;
                    if (listIndex > count || (listIndex == count && index != parts.Count - 1))
                    {
                        error = $"List index {listIndex} does not exist in '{path}'.";
                        return false;
                    }
                    var fixedSize = current is System.Collections.IList { IsFixedSize: true };
                    if (listIndex == count && fixedSize)
                    {
                        error = $"Cannot insert into fixed-size collection in '{path}'.";
                        return false;
                    }
                    key = listIndex;
                    property = list.GetProperty("Item")!;
                    remove = fixedSize ? null : list.GetMethod(nameof(IList<object>.RemoveAt))!;
                    exists = listIndex < count;
                    if (!exists)
                        append = countInterface.GetMethod(nameof(ICollection<object>.Add))!;
                    type = list.GenericTypeArguments[0];
                }
                else if (dictionary != null && TryConvertKey(part, dictionary.GenericTypeArguments[0], out key))
                {
                    exists = (bool)dictionary.GetMethod("ContainsKey")!.Invoke(current, [key])!;
                    if (!exists && index != parts.Count - 1)
                    {
                        error = $"Dictionary key does not exist in '{path}'.";
                        return false;
                    }
                    property = dictionary.GetProperty("Item")!;
                    remove = dictionary.GetMethod(nameof(IDictionary<object, object>.Remove), [dictionary.GenericTypeArguments[0]])!;
                    type = dictionary.GenericTypeArguments[1];
                }
                else
                {
                    error = $"Invalid collection index in '{path}'.";
                    return false;
                }
                if (index != parts.Count - 1 &&
                    !collectionAccess.HasFlag(write ? CollectionFieldAccess.Update : CollectionFieldAccess.Get))
                {
                    error = $"Access to an ancestor collection of '{path}' is not allowed.";
                    return false;
                }
                requireStructuredAccess = false;
                schema = null;
            }

            result = new EntityFieldPath(root, current, property, key, type, access, collectionAccess, indexed, exists, append, remove, schema);
            if (index != parts.Count - 1)
                current = result.GetValue();
        }

        return true;
    }

    private static Type? FindInterface(Type type, Type definition)
        => type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == definition);

    private enum PartKind { Member, Number, Boolean, Quoted }
    private readonly record struct Part(PartKind Kind, string Text);
    private static readonly Regex NumberPattern = new(
        @"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$",
        RegexOptions.CultureInvariant);

    private static bool TryParse(string? path, out List<Part> parts)
    {
        var parsed = new List<Part>();
        parts = parsed;
        if (string.IsNullOrEmpty(path))
            return false;
        var position = 0;
        if (!ReadMember())
            return false;
        while (position < path.Length)
        {
            if (path[position] == '.')
            {
                position++;
                if (!ReadMember()) return false;
            }
            else if (path[position] == '[')
            {
                position++;
                if (position == path.Length) return false;
                if (path[position] == '\'')
                {
                    position++;
                    var text = new StringBuilder();
                    var closed = false;
                    while (position < path.Length)
                    {
                        var c = path[position++];
                        if (c == '\'') { closed = true; break; }
                        if (c == '\\')
                        {
                            if (position == path.Length || (path[position] != '\\' && path[position] != '\''))
                                return false;
                            c = path[position++];
                        }
                        text.Append(c);
                    }
                    if (!closed || position == path.Length || path[position++] != ']') return false;
                    parsed.Add(new Part(PartKind.Quoted, text.ToString()));
                }
                else
                {
                    var start = position;
                    while (position < path.Length && path[position] != ']') position++;
                    if (position == path.Length) return false;
                    var text = path.Substring(start, position++ - start);
                    if (text == "true" || text == "false")
                        parsed.Add(new Part(PartKind.Boolean, text));
                    else if (NumberPattern.IsMatch(text))
                        parsed.Add(new Part(PartKind.Number, text));
                    else return false;
                }
            }
            else return false;
        }
        return true;

        bool ReadMember()
        {
            var start = position;
            while (position < path.Length && path[position] != '.' && path[position] != '[' &&
                   path[position] != ']' && path[position] != '\'')
                position++;
            if (position == start) return false;
            parsed.Add(new Part(PartKind.Member, path.Substring(start, position - start)));
            return true;
        }
    }

    private static bool TryConvertKey(Part part, Type type, out object? key)
    {
        key = null;
        var numeric = Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or
            TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or
            TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
        if ((type == typeof(bool) && part.Kind != PartKind.Boolean) ||
            (numeric && part.Kind != PartKind.Number) ||
            (type != typeof(bool) && !numeric && part.Kind != PartKind.Quoted))
            return false;
        try
        {
            var converter = TypeDescriptor.GetConverter(type);
            if (!converter.CanConvertFrom(typeof(string))) return false;
            key = converter.ConvertFromInvariantString(part.Text);
            return key != null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
