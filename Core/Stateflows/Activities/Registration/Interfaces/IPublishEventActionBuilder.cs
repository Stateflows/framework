using Stateflows.Activities.Registration.Interfaces.Base;
using Stateflows.Entities.Enums;

namespace Stateflows.Activities.Registration.Interfaces;

/// <summary>Configures publication settings and control flow for a publish-event action node.</summary>
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.12.-Publish-Event-Action-Node" />
public interface IPublishEventActionBuilder : IControlFlowBase<IPublishEventActionBuilder>
{
    /// <summary>Sets the behaviors on whose behalf notifications are published.</summary>
    /// <param name="scope">Publisher identities selected from the activity itself, its parent, and its owner.</param>
    /// <returns>The current builder for continued configuration.</returns>
    IPublishEventActionBuilder SetPublishScope(PublishScope scope);
    /// <summary>Sets the notification lifetime in seconds; zero disables history and subscription retries unless
    /// retained.</summary>
    /// <param name="secondsToLive">Notification lifetime in seconds. Zero disables expiry; unretained zero-TTL
    /// notifications do not keep history or retry state.</param>
    /// <returns>The current builder for continued configuration.</returns>
    IPublishEventActionBuilder SetTimeToLive(int secondsToLive);
    /// <summary>Sets whether the latest notification for each event type and concrete topic is retained.</summary>
    /// <param name="retain">True to retain the latest notification for subsequent queries and subscription replay;
    /// false to publish without retained replay.</param>
    /// <returns>The current builder for continued configuration.</returns>
    IPublishEventActionBuilder SetRetain(bool retain);
}

/// <summary>Provides fluent APIs for extending elements inherited from a reusable Activity definition.</summary>
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.12.-Publish-Event-Action-Node" />
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.-Behaviors#definition-reuse-and-versions" />
public interface IOverridenPublishEventActionBuilder :
    IControlFlowBase<IOverridenPublishEventActionBuilder>,
    IOverridenControlFlowBase<IOverridenPublishEventActionBuilder>;
