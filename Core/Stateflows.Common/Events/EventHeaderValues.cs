using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Stateflows.Common;

/// <summary>Reads scalar Stateflows event-header values.</summary>
public static class EventHeaderValues
{
    /// <summary>Gets a complex header value by its canonical name.</summary>
    /// <typeparam name="T">The expected header type.</typeparam>
    /// <param name="headers">The event headers.</param>
    /// <param name="name">The canonical header name.</param>
    /// <returns>The typed value, or <see langword="null"/> when the header is absent.</returns>
    /// <exception cref="InvalidOperationException">The header value has an unexpected type.</exception>
    public static T Get<T>(IDictionary<string, object> headers, string name) where T : class
    {
        if (!headers.TryGetValue(name, out var value))
            return null;

        return value is T typedValue
            ? typedValue
            : throw new InvalidOperationException($"Header '{name}' must contain a {typeof(T).Name} value.");
    }

    /// <summary>Gets a flag value, accepting Boolean or numeric zero/one representations.</summary>
    /// <param name="headers">The event headers.</param>
    /// <param name="name">The canonical header name.</param>
    /// <returns><see langword="true"/> when the header is enabled; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="InvalidOperationException">The header is not a Boolean or zero/one value.</exception>
    public static bool IsEnabled(IDictionary<string, object> headers, string name)
    {
        if (!headers.TryGetValue(name, out var value))
            return false;

        return value switch
        {
            bool flag => flag,
            int number when number is 0 or 1 => number == 1,
            long number when number is 0 or 1 => number == 1,
            JsonElement element when element.ValueKind == JsonValueKind.True => true,
            JsonElement element when element.ValueKind == JsonValueKind.False => false,
            JsonElement element when element.ValueKind == JsonValueKind.Number &&
                element.TryGetInt64(out var number) && number is 0 or 1 => number == 1,
            _ => throw new InvalidOperationException($"Header '{name}' must contain a Boolean or zero/one value.")
        };
    }

    /// <summary>Gets an integer header value or a default when the header is absent.</summary>
    /// <param name="headers">The event headers.</param>
    /// <param name="name">The canonical header name.</param>
    /// <param name="defaultValue">The value returned when the header is absent.</param>
    /// <returns>The integer header value or <paramref name="defaultValue"/>.</returns>
    /// <exception cref="InvalidOperationException">The header value is not an integer.</exception>
    public static int GetInt32(IDictionary<string, object> headers, string name, int defaultValue = 0)
    {
        if (!headers.TryGetValue(name, out var value))
            return defaultValue;

        return value switch
        {
            int number => number,
            long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
            JsonElement element when element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number) => number,
            _ => throw new InvalidOperationException($"Header '{name}' must contain an integer.")
        };
    }
}
