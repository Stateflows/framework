using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing.Patterns;
using Stateflows.Common;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;
using Stateflows.Extensions.MinimalAPIs.Attributes;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class EntityFieldRoutes(Type template, string rootName, StructuredFieldDefinition? structured,
    CollectionFieldDefinition? collection, FieldAccess structuredAccess, CollectionFieldAccess collectionAccess)
{
    internal string RootName => rootName;
    internal sealed record Part(string Name, Type? KeyType, bool IsKey);
    internal sealed record Endpoint(string Method, Type Type, string Route, IReadOnlyList<Part> Parts,
        IReadOnlyList<IAuthorizeData> Authorization)
    {
        internal bool TryGetLiteralRoute(string fieldPath, out string route, out List<string> keys)
        {
            route = "";
            keys = [];
            var position = 0;
            foreach (var part in Parts)
            {
                if (!part.IsKey)
                {
                    if (position != 0 && (position >= fieldPath.Length || fieldPath[position++] != '.'))
                        return false;
                    if (!fieldPath.AsSpan(position).StartsWith(part.Name.AsSpan(), StringComparison.Ordinal))
                        return false;
                    position += part.Name.Length;
                    route += "/" + part.Name.ToCamelCase();
                    continue;
                }

                if (position >= fieldPath.Length || fieldPath[position++] != '[' || position == fieldPath.Length)
                    return false;
                var quoted = fieldPath[position] == '\'';
                var value = new System.Text.StringBuilder();
                if (quoted)
                {
                    position++;
                    var closed = false;
                    while (position < fieldPath.Length)
                    {
                        var c = fieldPath[position++];
                        if (c == '\'') { closed = true; break; }
                        if (c == '\\')
                        {
                            if (position == fieldPath.Length || fieldPath[position] is not ('\\' or '\''))
                                return false;
                            c = fieldPath[position++];
                        }
                        value.Append(c);
                    }
                    if (!closed) return false;
                }
                else
                {
                    while (position < fieldPath.Length && fieldPath[position] != ']')
                        value.Append(fieldPath[position++]);
                }
                if (position >= fieldPath.Length || fieldPath[position++] != ']' ||
                    !TryFormatKey(part.KeyType, value.ToString(), out var formatted) ||
                    formatted.StartsWith("'", StringComparison.Ordinal) != quoted)
                    return false;
                keys.Add(value.ToString());
                var escaped = Uri.EscapeDataString(value.ToString()).Replace("%2F", "%252F", StringComparison.OrdinalIgnoreCase);
                route += "/" + Uri.UnescapeDataString(escaped).Replace("{", "{{").Replace("}", "}}");
            }
            return position == fieldPath.Length;
        }

        internal bool MatchesLiteralKeys(HttpContext context, IReadOnlyList<string> keys)
        {
            var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            if (rawTarget == null) return false;
            var segments = rawTarget.Split('?', 2)[0].TrimEnd('/').Split('/');
            var offset = segments.Length - Parts.Count;
            if (offset < 0) return false;
            var keyIndex = 0;
            for (var index = 0; index < Parts.Count; index++)
                if (Parts[index].IsKey &&
                    !string.Equals(Uri.UnescapeDataString(segments[offset + index]), keys[keyIndex++], StringComparison.Ordinal))
                    return false;
            return true;
        }

        internal string? GetFieldPath(HttpContext context, RoutePattern pattern)
        {
            var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            var rawSegments = rawTarget?.Split('?', 2)[0].TrimEnd('/').Split('/');
            var path = "";
            foreach (var part in Parts)
            {
                if (!part.IsKey)
                {
                    path += (path.Length == 0 ? "" : ".") + part.Name;
                    continue;
                }

                var index = -1;
                for (var i = 0; i < pattern.PathSegments.Count; i++)
                    if (pattern.PathSegments[i].Parts is [RoutePatternParameterPart parameter] && parameter.Name == part.Name)
                        index = i;
                if (index < 0) return null;
                var rawIndex = rawSegments == null ? -1 : rawSegments.Length - pattern.PathSegments.Count + index;
                var value = rawIndex >= 0 && rawIndex < rawSegments!.Length
                    ? Uri.UnescapeDataString(rawSegments[rawIndex])
                    : context.Request.RouteValues[part.Name]?.ToString();
                if (string.IsNullOrEmpty(value) || !TryFormatKey(part.KeyType, value, out var key)) return null;
                path += $"[{key}]";
            }
            return path;
        }
    }

    private static PropertyInfo[] Properties(Type type, string name)
        => type.GetInterfaces().Prepend(type).SelectMany(item => item.GetProperties())
            .Where(item => item.Name == name).Distinct().ToArray();

    internal static IAuthorizeData[] AggregateAuthorization(StructuredFieldDefinition? structured,
        CollectionFieldDefinition? collection, string method)
    {
        var result = new List<IAuthorizeData>();
        var visited = new HashSet<string>();
        var read = method == HttpMethods.Get;
        void VisitStructured(StructuredFieldDefinition? definition)
        {
            if (definition == null || definition.ReferenceId != null || !visited.Add(definition.Id)) return;
            foreach (var field in definition.Fields)
            {
                var allowed = field.Collection != null
                    ? field.CollectionAccess.HasFlag(read ? CollectionFieldAccess.Get : CollectionFieldAccess.Update)
                    : field.Access.HasFlag(read ? FieldAccess.Get : FieldAccess.Set);
                if (!allowed) continue;
                var accessors = Properties(definition.ValueType, field.Name).Select(property =>
                    read || field.Collection != null ? property.GetMethod : property.SetMethod);
                result.AddRange(accessors.OfType<MethodInfo>().SelectMany(accessor =>
                    accessor.GetCustomAttributes(true).OfType<IAuthorizeData>()));
                VisitStructured(field.Structured);
                VisitCollection(field.Collection);
            }
        }
        void VisitCollection(CollectionFieldDefinition? definition)
        {
            if (definition == null) return;
            VisitStructured(definition.StructuredElement);
            VisitCollection(definition.CollectionElement);
        }
        VisitStructured(structured);
        VisitCollection(collection);
        return result.ToArray();
    }

    internal IReadOnlyList<Endpoint> Operations()
    {
        var result = new List<Endpoint>();
        foreach (var method in new[] { HttpMethods.Get, HttpMethods.Put, HttpMethods.Delete, HttpMethods.Post })
        {
            var authorization = new List<IAuthorizeData>();
            if (!AddPropertyPolicy(Properties(template, rootName), true, method, authorization)) continue;
            var parts = new List<Part> { new(rootName, null, false) };
            var route = "/" + rootName.ToCamelCase();

            void Add(Type type, string currentRoute, List<Part> currentParts, List<IAuthorizeData> policies,
                StructuredFieldDefinition? valueStructured = null, CollectionFieldDefinition? valueCollection = null)
                => result.Add(new Endpoint(method, type, currentRoute, currentParts.ToArray(),
                    method == HttpMethods.Delete ? policies.ToArray() :
                    policies.Concat(AggregateAuthorization(valueStructured, valueCollection, method)).ToArray()));

            void VisitStructured(StructuredFieldDefinition? definition, string currentRoute, List<Part> currentParts,
                List<IAuthorizeData> policies)
            {
                if (definition == null) return;
                if (definition.ReferenceId != null)
                    throw new InvalidOperationException($"Stateflows Minimal APIs: accessible recursive field schema at '{currentRoute}' cannot be mapped. Disable access to the recursive field or an ancestor, or use [NoApiMapping].");
                foreach (var field in definition.Fields)
                {
                    var childRoute = currentRoute + "/" + field.Name.ToCamelCase();
                    var childParts = new List<Part>(currentParts) { new(field.Name, null, false) };
                    var childPolicies = new List<IAuthorizeData>(policies);
                    var traversal = field.Structured != null || field.Collection != null;
                    var properties = Properties(definition.ValueType, field.Name);
                    if (!AddPropertyPolicy(properties, traversal, method, childPolicies)) continue;
                    if (field.Structured != null)
                    {
                        var allowed = method switch
                        {
                            "GET" => field.Access.HasFlag(FieldAccess.Get),
                            "PUT" => field.Access.HasFlag(FieldAccess.Set),
                            "DELETE" => field.Access.HasFlag(FieldAccess.Delete),
                            _ => false
                        };
                        if (allowed)
                        {
                            var directPolicies = new List<IAuthorizeData>(policies);
                            if (AddPropertyPolicy(properties, false, method, directPolicies))
                                Add(field.ValueType, childRoute, childParts, directPolicies, field.Structured);
                        }
                        if (field.Access.HasFlag(method == HttpMethods.Get ? FieldAccess.Get : FieldAccess.Set))
                            VisitStructured(field.Structured, childRoute, childParts, childPolicies);
                    }
                    else if (field.Collection != null)
                    {
                        if (method == HttpMethods.Get && field.CollectionAccess.HasFlag(CollectionFieldAccess.Get))
                            Add(field.ValueType, childRoute, childParts, childPolicies, valueCollection: field.Collection);
                        VisitCollection(field.Collection, field.CollectionAccess, childRoute, childParts, childPolicies);
                    }
                    else if (method switch
                    {
                        "GET" => field.Access.HasFlag(FieldAccess.Get),
                        "PUT" => field.Access.HasFlag(FieldAccess.Set),
                        "DELETE" => field.Access.HasFlag(FieldAccess.Delete),
                        _ => false
                    })
                        Add(field.ValueType, childRoute, childParts, childPolicies);
                }
            }

            void VisitCollection(CollectionFieldDefinition? definition, CollectionFieldAccess access, string currentRoute,
                List<Part> currentParts, List<IAuthorizeData> policies)
            {
                if (definition == null) return;
                if (method == HttpMethods.Post && definition.KeyType == null && !definition.CollectionType.IsArray &&
                    access.HasFlag(CollectionFieldAccess.Insert))
                    Add(definition.ElementType, currentRoute, currentParts, policies, definition.StructuredElement, definition.CollectionElement);
                var baseName = currentParts.Last(part => !part.IsKey).Name.ToCamelCase() +
                    (definition.KeyType == null ? "Index" : "Key");
                var name = baseName;
                for (var suffix = 2; currentParts.Any(part => part.IsKey &&
                    string.Equals(part.Name, name, StringComparison.OrdinalIgnoreCase)); suffix++)
                    name = baseName + suffix;
                var elementRoute = currentRoute + "/{" + name + "}";
                var elementParts = new List<Part>(currentParts) { new(name, definition.KeyType, true) };
                var allowed = method switch
                {
                    "GET" => access.HasFlag(CollectionFieldAccess.Get),
                    "PUT" => access.HasFlag(CollectionFieldAccess.Update) ||
                        (!definition.CollectionType.IsArray && access.HasFlag(CollectionFieldAccess.Insert)),
                    "DELETE" => !definition.CollectionType.IsArray && access.HasFlag(CollectionFieldAccess.Delete),
                    _ => false
                };
                if (allowed) Add(definition.ElementType, elementRoute, elementParts, policies, definition.StructuredElement, definition.CollectionElement);
                if (access.HasFlag(method == HttpMethods.Get ? CollectionFieldAccess.Get : CollectionFieldAccess.Update))
                {
                    VisitStructured(definition.StructuredElement, elementRoute, elementParts, policies);
                    VisitCollection(definition.CollectionElement, access, elementRoute, elementParts, policies);
                }
            }

            if (structuredAccess.HasFlag(method == HttpMethods.Get ? FieldAccess.Get : FieldAccess.Set))
                VisitStructured(structured, route, parts, authorization);
            VisitCollection(collection, collectionAccess, route, parts, authorization);
        }
        return result;
    }

    private static bool AddPropertyPolicy(PropertyInfo[] properties, bool traversal, string method, List<IAuthorizeData> authorization)
    {
        if (properties.Length == 0 || properties.Any(property => property.IsDefined(typeof(NoApiMappingAttribute), true)))
            return false;
        var accessors = properties.Select(property => traversal || method == HttpMethods.Get ? property.GetMethod : property.SetMethod)
            .Where(accessor => accessor != null).ToArray();
        if (accessors.Length == 0 || accessors.Any(accessor => accessor!.IsDefined(typeof(NoApiMappingAttribute), true)))
            return false;
        authorization.AddRange(accessors.SelectMany(accessor => accessor!.GetCustomAttributes(true).OfType<IAuthorizeData>()));
        return true;
    }

    private static bool TryFormatKey(Type? keyType, string segment, out string key)
    {
        key = "";
        if (keyType == null)
        {
            if (!int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0)
                return false;
            key = index.ToString(CultureInfo.InvariantCulture);
            return true;
        }
        try
        {
            var converter = TypeDescriptor.GetConverter(keyType);
            if (!converter.CanConvertFrom(typeof(string)) || converter.ConvertFromInvariantString(segment) == null)
                return false;
            var numeric = Type.GetTypeCode(keyType) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or
                TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or
                TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
            if (numeric && !Regex.IsMatch(segment, @"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$", RegexOptions.CultureInvariant))
                return false;
            key = keyType == typeof(bool) ? segment.ToLowerInvariant() : numeric ? segment :
                "'" + segment.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
