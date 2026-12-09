using System;
using System.Collections.Generic;
using System.Linq;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Models;

namespace Stateflows.Entities.Engine;

internal static class EntityReadOnlyExecution
{
    public static TResult Run<TResult>(EntityModel model, Dictionary<string, object> values, Func<TResult> action)
    {
        var snapshot = Snapshot(model, values);
        var result = action();
        var after = Snapshot(model, values);
        var changed = snapshot.Keys.FirstOrDefault(name => snapshot[name] != after[name]);
        if (changed != null)
            throw new InvalidOperationException($"Field '{changed}' was changed during a read-only entity operation.");
        return result;
    }

    private static Dictionary<string, string> Snapshot(EntityModel model, Dictionary<string, object> values)
        => model.Fields.Values.ToDictionary(
            field => field.Name,
            field => values.TryGetValue(field.Name.GetFieldKey(), out var value)
                ? StateflowsJsonConverter.SerializePolymorphicObject(value)
                : "<missing>",
            StringComparer.Ordinal);
}
