using Newtonsoft.Json;
using System.Collections.Generic;

namespace Stateflows.Common
{
    /// <summary>Creates a durable subscription to notifications from a behavior.</summary>
    [NoImplicitInitialization, NoTracing]
    public sealed class Subscribe
    {
        /// <summary>Gets or sets the identifier of the behavior receiving notifications.</summary>
        public BehaviorId BehaviorId { get; set; }

        /// <summary>Gets or sets the names of the notification event types to subscribe to.</summary>
        [JsonProperty(TypeNameHandling = TypeNameHandling.None)]
        public List<string> NotificationNames { get; set; } = [];

        /// <summary>Gets or sets the topic pattern to subscribe to.</summary>
        public string TopicPattern { get; set; } = "*";
    }
}
