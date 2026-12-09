using System;

namespace Stateflows.Common
{
    /// <summary>Enables publication to open subscriptions by adding the global-publish header.</summary>
    /// <remarks>An explicitly supplied header value takes precedence over this attribute.</remarks>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Enum | AttributeTargets.Interface | AttributeTargets.Struct, AllowMultiple = false)]
    public sealed class GlobalPublishAttribute : Attribute
    { }
}
