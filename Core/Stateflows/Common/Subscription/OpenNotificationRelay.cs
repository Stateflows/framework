using System;

namespace Stateflows.Common;

internal static class OpenNotificationRelay
{
    internal const string DefinitionName = "$stateflows.open-notifications";

    internal static BehaviorId GetId(string notificationName)
    {
        ValidateName(notificationName);
        return new BehaviorId(StateMachineClass.Type, DefinitionName, notificationName);
    }

    internal static void ValidateName(string notificationName)
    {
        ArgumentNullException.ThrowIfNull(notificationName);
        if (string.IsNullOrWhiteSpace(notificationName))
            throw new ArgumentException("A notification name cannot be empty or whitespace.", nameof(notificationName));
    }
}
