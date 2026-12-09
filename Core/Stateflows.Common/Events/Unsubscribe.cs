using Newtonsoft.Json;
using System.Collections.Generic;

namespace Stateflows.Common
{
    /// <summary>Ends a durable notification subscription to a behavior.</summary>
    [NoImplicitInitialization, NoTracing]
    public sealed class Unsubscribe
    {
        /// <summary>Gets or sets the identifier of the behavior receiving notifications.</summary>
        public BehaviorId BehaviorId { get; set; }

        /// <summary>Gets or sets the names of the notification event types to unsubscribe from.</summary>
        [JsonProperty(TypeNameHandling = TypeNameHandling.None)]
        public List<string> NotificationNames { get; set; } = new List<string>();

        /// <summary>Gets or sets the topic pattern to unsubscribe from.</summary>
        public string TopicPattern { get; set; } = "*";
    }
}
