using System;

namespace Stateflows.Common
{
    /// <summary>Describes a notification watch header or a name and topic selection.</summary>
    /// <remarks><see cref="FromType{TNotification}"/> creates the existing CLR-type watch header;
    /// the name constructor creates a selection for topic-aware watches.</remarks>
    public sealed class NotificationWatch
    {
        /// <summary>Creates an empty watch header.</summary>
        public NotificationWatch() { }

        /// <summary>Creates a name and topic selection for a notification watch.</summary>
        public NotificationWatch(string name, string topicPattern = "*")
        {
            Name = name;
            TopicPattern = topicPattern;
        }

        /// <summary>Gets or sets the exact Stateflows notification name.</summary>
        public string Name { get; set; }
        /// <summary>Gets or sets the topic pattern to match.</summary>
        public string TopicPattern { get; set; } = "*";

        /// <summary>Gets or sets the CLR notification type being watched.</summary>
        public Type NotificationType { get; set; }
        /// <summary>Gets or sets the polling or replay interval associated with the watch.</summary>
        public TimeSpan Period { get; set; }
        
        
        /// <summary>Creates a watch header for a notification type.</summary>
        /// <typeparam name="TNotification">The notification payload type.</typeparam>
        /// <param name="period">Optional watch interval; defaults to one minute.</param>
        /// <returns>The watch header for <typeparamref name="TNotification"/>.</returns>
        public static NotificationWatch FromType<TNotification>(TimeSpan? period = null)
            => new NotificationWatch
            {
                NotificationType = typeof(TNotification),
                Period = period ?? TimeSpan.FromMinutes(1)
            };
    }
}