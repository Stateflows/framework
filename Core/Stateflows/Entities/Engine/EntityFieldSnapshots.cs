using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Models;

namespace Stateflows.Entities.Engine;

internal static class EntityFieldSnapshots
{
    private readonly record struct StructuralSnapshot(string Value);

    internal static Dictionary<string, object?> Capture(EntityModel model, Dictionary<string, object> values)
        => model.Fields.Values.ToDictionary(
            field => field.Name,
            field =>
            {
                if (!values.TryGetValue(field.Name.GetFieldKey(), out var value))
                    return null;

                var type = field.ValueType;
                EntityValue.ValidateStoredValue(type, value);
                var collection = value is IList or IDictionary ||
                    (type.IsGenericType &&
                     (type.GetGenericTypeDefinition() == typeof(IList<>) ||
                      type.GetGenericTypeDefinition() == typeof(IDictionary<,>)));
                return collection || type.IsInterface
                    ? (object)new StructuralSnapshot(StateflowsJsonConverter.SerializePolymorphicObject(value))
                    : value;
            });

    internal static IReadOnlyCollection<string> Changed(
        IReadOnlyDictionary<string, object?> before,
        IReadOnlyDictionary<string, object?> after)
        => after
            .Where(item => !before.TryGetValue(item.Key, out var previous) || !Equals(previous, item.Value))
            .Select(item => item.Key)
            .ToArray();
}
