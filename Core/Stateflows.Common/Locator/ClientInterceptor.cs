using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Stateflows.Common.Engine;

namespace Stateflows.Common.Engine
{
    internal class ClientInterceptor
    {
        private static readonly MethodInfo DispatchTypedMethod = typeof(ClientInterceptor)
            .GetMethod(nameof(DispatchTypedAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly MethodInfo DeliverNotificationTypedMethod = typeof(ClientInterceptor)
            .GetMethod(nameof(DeliverNotificationTypedAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;
        private readonly IStateflowsClientInterceptor[] clientInterceptors;

        public ClientInterceptor(IEnumerable<IStateflowsClientInterceptor> clientInterceptors)
        {
            this.clientInterceptors = clientInterceptors.ToArray();
        }

        public Task DispatchEventAsync(BehaviorId targetBehaviorId, EventHolder eventHolder, Func<Task> next)
            => targetBehaviorId.Type == BehaviorType.System ? next()
                : (Task)DispatchTypedMethod.MakeGenericMethod(eventHolder.PayloadType).Invoke(this,
                [targetBehaviorId, eventHolder.BoxedPayload, eventHolder.Headers, next])!;

        internal Func<EventHolder, Task> ObserveWatch(Guid watchId, BehaviorId publisherId,
            IEnumerable<(string Name, string TopicPattern)> selection, DateTime? replaySince, Func<EventHolder, Task> handler)
        {
            if (clientInterceptors.Length == 0 || publisherId.Type == BehaviorType.System) return handler;
            var watch = new WatchRegistrationContext(watchId, publisherId, Array.AsReadOnly(selection.ToArray()), replaySince);
            foreach (var interceptor in clientInterceptors)
                interceptor.OnWatchRegistered(watch);
            return notification =>
            {
                Func<Task> deliver = () => handler(notification);
                return (Task)DeliverNotificationTypedMethod.MakeGenericMethod(notification.PayloadType)
                    .Invoke(this, [watch, notification.BoxedPayload, notification.Headers, deliver])!;
            };
        }

        private Task DeliverNotificationTypedAsync<TNotification>(WatchRegistrationContext context, TNotification notification,
            IDictionary<string, object> headers, Func<Task> next)
            => AsyncAroundPipeline.RunAsync(clientInterceptors, next,
                (interceptor, inner) => interceptor.DeliverNotificationAsync(context, notification, headers, inner),
                required: true);

        private Task DispatchTypedAsync<TEvent>(BehaviorId targetBehaviorId, TEvent @event,
            IDictionary<string, object> headers, Func<Task> next)
            => AsyncAroundPipeline.RunAsync(clientInterceptors, next,
                (interceptor, inner) => interceptor.DispatchEventAsync(targetBehaviorId, @event, headers, inner));
    }
}
