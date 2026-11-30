using System;
using System.Linq;
using Stateflows.Common;

namespace Stateflows.Entities;

/// <summary>Marks an entity query and its single result type.</summary>
/// <typeparam name="TResult">The query's result type.</typeparam>
/// <remarks>Each query type must implement exactly one closed IQuery interface. Queries are read-only and are not deduplicated.</remarks>
[NoDeduplication]
public interface IQuery<TResult> : IRequest<TResult>;

internal static class QueryContract
{
    internal static Type[] ResultTypes(Type type)
        => type.GetInterfaces().Prepend(type)
            .Where(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IQuery<>))
            .Select(item => item.GenericTypeArguments[0])
            .Distinct()
            .ToArray();

    internal static void Validate(Type type, Type resultType)
    {
        var results = ResultTypes(type);
        if (results.Length != 1 || results[0] != resultType)
            throw new InvalidOperationException(
                $"Query type '{type.FullName}' must implement exactly one IQuery<TResult> matching result type '{resultType.FullName}'.");
    }
}
