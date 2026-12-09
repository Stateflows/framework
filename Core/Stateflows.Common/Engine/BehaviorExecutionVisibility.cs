using System;
using System.Threading;

namespace Stateflows.Common.Engine;

internal static class BehaviorExecutionVisibility
{
    private static readonly AsyncLocal<bool> system = new();

    internal static bool IsSystem => system.Value;

    internal static IDisposable Enter(BehaviorId id)
    {
        var previous = system.Value;
        system.Value = id.Type == BehaviorType.System;
        return new Scope(() => system.Value = previous);
    }

    private sealed class Scope(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
