using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Engine;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Classes
{
    internal abstract class BaseBehavior : IBehavior, IEnvelopeRequestBehavior, IUnwatcher, INotificationHandler, IInjectionScope
    {
        public BehaviorId Id { get; }

        private readonly IServiceProvider serviceProvider;
        private readonly INotificationsHub notificationsHub;
        private readonly IStateflowsTenantProvider tenantProvider;
        private readonly ITenantAccessor tenantAccessor;
        private sealed class Registration(string tenantId, Func<EventHolder, Task> handler)
        {
            public string TenantId { get; } = tenantId;
            public Func<EventHolder, Task> Handler { get; } = handler;
            public Task Tail { get; set; } = Task.CompletedTask;
            public bool Active { get; set; } = true;
        }
        private readonly Dictionary<string, List<Registration>> handlers = new();
        private readonly Dictionary<IWatcher, Registration> handlersByWatcher = new();
        private readonly ILogger<BaseBehavior> logger;

        public BaseBehavior(IServiceProvider serviceProvider, BehaviorId id, INotificationsHub notificationsHub)
        {
            this.serviceProvider = serviceProvider;
            this.notificationsHub = notificationsHub;
            this.notificationsHub.RegisterHandler(this);
            logger = serviceProvider.GetRequiredService<ILogger<BaseBehavior>>();

            tenantAccessor = serviceProvider.GetRequiredService<ITenantAccessor>();
            tenantProvider = serviceProvider.GetRequiredService<IStateflowsTenantProvider>();
            
            Id = id;
        }

        public Task HandleNotificationAsync(EventHolder eventHolder)
        {
            if (eventHolder.SenderId == Id)
            {
                lock (handlers)
                {
                    if (handlers.TryGetValue(eventHolder.Name, out var notificationHandlers))
                    {
                        var tenantId = tenantProvider.GetCurrentTenantId();
                        foreach (var handler in notificationHandlers)
                        {
                            if (string.Equals(handler.TenantId, tenantId, StringComparison.Ordinal))
                                EnqueueNotification(handler, eventHolder);
                        }
                    }
                }
            }

            return Task.CompletedTask;
        }

        private void EnqueueNotification(Registration registration, EventHolder notification)
            => registration.Tail = InvokeHandlerAsync(registration.Tail, registration, notification);

        private async Task InvokeHandlerAsync(Task previous, Registration registration, EventHolder notification)
        {
            await previous;
            try
            {
                lock (handlers)
                {
                    if (!registration.Active)
                        return;
                }
                await registration.Handler(notification);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Notification handler failed for {BehaviorId}, notification {NotificationName}.",
                    Id, notification.Name);
            }
        }

        private Task WaitForDeliveryAsync(Registration registration)
        {
            lock (handlers)
                return registration.Tail;
        }

        protected abstract Task<ExecutionToken> ProcessEventAsync(BehaviorId id, EventHolder eventHolder);

        [DebuggerHidden]
        public async Task<SendResult> SendAsync<TEvent>(TEvent @event, IDictionary<string, object> headers = null)
        {
            var eventHolder = @event.ToTypedEventHolder(headers);
            var observer = BehaviorDispatchAmbient.Current;
            return observer == null ? await DispatchAsync() : await observer.SendAsync(Id, eventHolder, DispatchAsync);

            async Task<SendResult> DispatchAsync()
            {
                var executionToken = await ProcessEventAsync(Id, eventHolder);

                if (ResponseHolder.ResponsesAreSet())
                {
                    ResponseHolder.CopyResponses(executionToken.Responses);
                }

                return new SendResult(
                    executionToken.Status,
                    executionToken.Validation
                );
            }
        }

        public Task<SendResult> DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object> headers = null)
        {
            _ = ObserveDispatchAsync(SendAsync(@event, headers));
            return Task.FromResult(new SendResult(EventStatus.Dispatched, new EventValidation(true)));
        }

        private async Task ObserveDispatchAsync(Task<SendResult> dispatch)
        {
            try
            {
                await dispatch;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Dispatch processing failed for {BehaviorId}.", Id);
            }
        }

        [DebuggerHidden]
        public async Task<RequestResult<TResponse>> RequestAsync<TResponse>(IRequest<TResponse> request, IDictionary<string, object> headers = null)
        {
            var eventHolder = request.ToTypedEventHolder(headers);
            return await RequestEnvelopeAsync<TResponse>(eventHolder);
        }

        public async Task<RequestResult<TResponse>> RequestEnvelopeAsync<TResponse>(EventHolder eventHolder)
        {
            var observer = BehaviorDispatchAmbient.Current;
            return observer == null ? await DispatchAsync() : await observer.RequestAsync(Id, eventHolder, DispatchAsync);

            async Task<RequestResult<TResponse>> DispatchAsync()
            {
                var executionToken = await ProcessEventAsync(Id, eventHolder);

                if (ResponseHolder.ResponsesAreSet())
                {
                    ResponseHolder.CopyResponses(executionToken.Responses);
                }
                else
                {
                    ResponseHolder.SetResponses(executionToken.Responses);
                }

                var result = new RequestResult<TResponse>(
                    executionToken.EventHolder,
                    executionToken.Status,
                    executionToken.Validation
                );

                return result;
            }
        }
        
        private async Task<string> GetValidatedTenantAsync()
        {
            var tenantId = tenantProvider.GetCurrentTenantId();
            var tenants = await tenantProvider.GetAllTenantsAsync();
            if (string.IsNullOrWhiteSpace(tenantId) || !tenants.Contains(tenantId, StringComparer.Ordinal))
                throw new InvalidOperationException($"Tenant '{tenantId}' is not registered.");
            return tenantId;
        }

        public async Task<IWatcher> WatchAsync<TNotification>(Func<TNotification, Task> asyncHandler, DateTime? replayNotificationsSince = null)
        {
            var tenantId = await GetValidatedTenantAsync();
            var registration = new Registration(tenantId, eventHolder => asyncHandler(((EventHolder<TNotification>)eventHolder).Payload));
            var watcher = new Watcher(this, () => WaitForDeliveryAsync(registration));
            lock (handlers)
            {
                var notificationName = typeof(TNotification).GetEventName();
                if (!handlers.TryGetValue(notificationName, out var notificationHandlers))
                {
                    notificationHandlers = [];
                    handlers.Add(notificationName, notificationHandlers);
                }

                notificationHandlers.Add(registration);
                handlersByWatcher[watcher] = registration;
            }

            tenantAccessor.CurrentTenantId = tenantId;
            var lastNotificationCheck = replayNotificationsSince ?? DateTime.Now;
            var pendingNotifications = await notificationsHub.GetNotificationsAsync<TNotification>(
                Id,
                lastNotificationCheck
            );
            
            foreach (var pendingNotification in pendingNotifications)
            {
                lock (handlers)
                    EnqueueNotification(registration,
                        pendingNotification.ToEventHolder(Id));
            }

            return watcher;
        }

        public async Task<IWatcher> WatchAsync(string[] notificationNames, Func<EventHolder, Task> asyncHandler, DateTime? replayNotificationsSince = null)
        {
            var tenantId = await GetValidatedTenantAsync();
            var registration = new Registration(tenantId, asyncHandler);
            var watcher = new Watcher(this, () => WaitForDeliveryAsync(registration));
            lock (handlers)
            {
                foreach (var notificationName in notificationNames)
                {
                    if (!handlers.TryGetValue(notificationName, out var notificationHandlers))
                    {
                        notificationHandlers = [];
                        handlers.Add(notificationName, notificationHandlers);
                    }

                    notificationHandlers.Add(registration);
                }
                
                handlersByWatcher[watcher] = registration;
            }

            tenantAccessor.CurrentTenantId = tenantId;
            var lastNotificationCheck = replayNotificationsSince ?? DateTime.Now;
            var pendingNotifications = await notificationsHub.GetNotificationsAsync(
                Id,
                notificationNames,
                lastNotificationCheck
            );
            
            foreach (var pendingNotification in pendingNotifications)
            {
                lock (handlers)
                    EnqueueNotification(registration, pendingNotification);
            }

            return watcher;
        }

        public async Task<IWatcher> WatchAsync(NotificationWatch[] notifications, Func<EventHolder, Task> asyncHandler, DateTime? replayNotificationsSince = null)
        {
            ArgumentNullException.ThrowIfNull(asyncHandler);
            var selection = new NotificationWatchSelection(notifications);
            var tenantId = await GetValidatedTenantAsync();
            var gate = new TaskCompletionSource<EventHolder[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var replayed = new HashSet<Guid>();
            var registration = new Registration(tenantId, notification =>
            {
                if (!selection.Matches(notification) || replayed.Remove(notification.Id))
                    return Task.CompletedTask;
                return asyncHandler(notification);
            });
            registration.Tail = DeliverTopicReplayAsync(gate.Task, registration, replayed, asyncHandler);
            var watcher = new Watcher(this, () => WaitForDeliveryAsync(registration));
            lock (handlers)
            {
                foreach (var name in selection.Names)
                {
                    if (!handlers.TryGetValue(name, out var registrations))
                        handlers[name] = registrations = [];
                    registrations.Add(registration);
                }
                handlersByWatcher.Add(watcher, registration);
            }

            try
            {
                tenantAccessor.CurrentTenantId = tenantId;
                var replay = await notificationsHub.GetTopicNotificationsAsync(Id, selection.Watches, replayNotificationsSince ?? DateTime.Now);
                lock (handlers)
                    registration.Tail = ClearReplayAfterAsync(registration.Tail, replayed);
                gate.SetResult(replay.ToArray());
                return watcher;
            }
            catch
            {
                await UnwatchAsync(watcher);
                gate.TrySetResult([]);
                throw;
            }
        }

        private async Task DeliverTopicReplayAsync(Task<EventHolder[]> replay, Registration registration,
            HashSet<Guid> replayed, Func<EventHolder, Task> asyncHandler)
        {
            foreach (var notification in await replay)
            {
                replayed.Add(notification.Id);
                try
                {
                    lock (handlers)
                    {
                        if (!registration.Active) return;
                    }
                    await asyncHandler(notification);
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Notification handler failed for {BehaviorId}, notification {NotificationName}.",
                        Id, notification.Name);
                }
            }
        }

        private static async Task ClearReplayAfterAsync(Task pending, HashSet<Guid> replayed)
        {
            await pending;
            replayed.Clear();
        }

        public Task UnwatchAsync(IWatcher watcher)
        {
            lock (handlers)
            {
                if (handlersByWatcher.TryGetValue(watcher, out var handler))
                {
                    handler.Active = false;
                    foreach (var handlersList in handlers.Values)
                    {
                        handlersList.Remove(handler);
                    }

                    foreach (var emptyItem in handlers.Where(h => !h.Value.Any()).ToArray())
                    {
                        handlers.Remove(emptyItem.Key);
                    }

                    handlersByWatcher.Remove(watcher);
                }
            }

            return Task.CompletedTask;
        }

        [Obsolete("Use WatchStatusAsync instead.")]
        public async Task<IEnumerable<TNotification>> GetNotificationsAsync<TNotification>(
            DateTime? lastNotificationsCheck = null)
        {
            tenantAccessor.CurrentTenantId = await GetValidatedTenantAsync();
            return await notificationsHub.GetNotificationsAsync<TNotification>(
                Id,
                lastNotificationsCheck
            );
        }

        [Obsolete("Use WatchStatusAsync instead.")]
        public async Task<IEnumerable<EventHolder>> GetNotificationsAsync(string[] notificationNames,
            DateTime? lastNotificationsCheck = null)
        {
            tenantAccessor.CurrentTenantId = await GetValidatedTenantAsync();
            return await notificationsHub.GetNotificationsAsync(
                Id,
                notificationNames,
                lastNotificationsCheck
            );
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing)
        {
            notificationsHub?.UnregisterHandler(this);
        }

        ~BaseBehavior()
            => Dispose(false);

        public IServiceProvider ServiceProvider => serviceProvider;
    }
}
