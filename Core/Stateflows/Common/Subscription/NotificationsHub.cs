using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stateflows.Common.Classes;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Subscription
{
    internal class NotificationsHub : IHostedService, INotificationsHub, IAsyncDisposable
    {
        private readonly AsyncServiceScope Scope;
        private readonly IServiceProvider ServiceProvider;

        public NotificationsHub(IServiceProvider serviceProvider)
        {
            Scope = serviceProvider.CreateAsyncScope();
            ServiceProvider = Scope.ServiceProvider;
            Storage = ServiceProvider.GetRequiredService<IStateflowsNotificationsStorage>();
            CommonInterceptor = ServiceProvider.GetRequiredService<CommonInterceptor>();
        }

        private readonly IStateflowsNotificationsStorage Storage;

        private readonly CommonInterceptor CommonInterceptor;
        
        private readonly CancellationTokenSource CancellationTokenSource = new();

        private readonly List<INotificationHandler> Handlers = [];
        
        public Task<IEnumerable<EventHolder>> GetNotificationsAsync(BehaviorId behaviorId, string[] notificationNames,
            DateTime? lastNotificationCheck = null)
            => Storage.GetNotificationsAsync(behaviorId, notificationNames, lastNotificationCheck ?? DateTime.MaxValue);

        public Task<IEnumerable<EventHolder>> GetTopicNotificationsAsync(BehaviorId behaviorId, NotificationWatch[] watches,
            DateTime? lastNotificationCheck = null)
            => Storage is ITopicNotificationsStorage topicStorage
                ? topicStorage.GetTopicNotificationsAsync(behaviorId, watches, lastNotificationCheck ?? DateTime.MaxValue)
                : watches.All(watch => watch.TopicPattern == "*")
                    ? Storage.GetNotificationsAsync(behaviorId, watches.Select(watch => watch.Name).Distinct().ToArray(),
                        lastNotificationCheck ?? DateTime.MaxValue)
                : throw new NotSupportedException("The configured notification storage does not support topic-aware replay.");

        public async Task<IEnumerable<TNotification>> GetNotificationsAsync<TNotification>(BehaviorId behaviorId, DateTime? lastNotificationCheck = null)
            => (await Storage.GetNotificationsAsync(behaviorId, new string[] { Event<TNotification>.Name }, lastNotificationCheck ?? DateTime.MaxValue))
                .Select(n => ((EventHolder<TNotification>)n).Payload);

        public void RegisterHandler(INotificationHandler notificationHandler)
        {
            lock (Handlers)
            {
                Handlers.Add(notificationHandler);
            }
        }

        public void UnregisterHandler(INotificationHandler notificationHandler)
        {
            lock (Handlers)
            {
                Handlers.Remove(notificationHandler);
            }
        }

        private Task RunHandlersAsync(EventHolder eventHolder)
        {
            INotificationHandler[] handlers;
            lock (Handlers)
            {
                handlers = Handlers.ToArray();
            }

            return Task.WhenAll(handlers.Select(handler => handler.HandleNotificationAsync(eventHolder)));
        }   

        public Task PublishAsync(EventHolder eventHolder)
            => PublishRangeAsync([eventHolder]);

        public async Task PublishRangeAsync(IEnumerable<EventHolder> eventHolders)
        {
            var eventHoldersArray = eventHolders as EventHolder[] ?? eventHolders.ToArray();
            
            _ = Task.WhenAll(eventHoldersArray.Select(RunHandlersAsync));
            
            var holdersBySenderIds = eventHoldersArray
                .Where(h => h.SenderId != null)
                .GroupBy(h => (BehaviorId)h.SenderId);
            
            foreach (var group in holdersBySenderIds)
            {
                await Storage.SaveNotificationsAsync(group.Key, group.ToArray());
            }
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
        
        public Task StopAsync(CancellationToken cancellationToken)
        {
            CancellationTokenSource.Cancel();

            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            await Scope.DisposeAsync();
            CancellationTokenSource.Dispose();
        }
    }
}
