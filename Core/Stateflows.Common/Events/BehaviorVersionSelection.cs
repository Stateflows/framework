using System;
using System.Collections.Generic;
using System.Globalization;

namespace Stateflows.Common;

/// <summary>Validates an optional requested behavior definition version against persisted state.</summary>
public static class BehaviorVersionSelection
{
    /// <summary>Selects the persisted or requested version, or zero for the current definition.</summary>
    /// <returns>False when the header is invalid or conflicts with the persisted version.</returns>
    public static bool TrySelect(IDictionary<string, object> headers, int persistedVersion, out int version)
    {
        version = persistedVersion;
        if (!headers.TryGetValue(EventHeaderNames.BehaviorVersion, out var value))
            return true;

        var requested = value switch
        {
            int number => number,
            long number when number is > 0 and <= int.MaxValue => (int)number,
            string text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0
        };
        if (requested <= 0 || (persistedVersion != 0 && persistedVersion != requested))
            return false;

        version = requested;
        return true;
    }
}
