using System;
using System.Threading.Tasks;

namespace Stateflows.Common.Utilities;

internal static class EmbeddedBehaviorInstanceId
{
    internal static async Task<string> SelectAsync<TContext>(string parentInstance, string defaultSuffix,
        TContext context, BehaviorInstanceIdSelectorAsync<TContext> selector)
    {
        var suffix = selector == null ? defaultSuffix : await selector(context);
        if (string.IsNullOrWhiteSpace(suffix))
            throw new InvalidOperationException("The embedded behavior instance ID selector returned an empty suffix.");

        return $"{parentInstance}:{suffix}";
    }
}
