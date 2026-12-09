using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Interfaces
{
    /// <summary>Creates transient notification subscriptions and provides wait and stream helpers.</summary>
    /// <remarks>Watchers are not durable and remain active only while their handle is retained and undisposed.</remarks>
    public interface IWatches
    {
        /// <summary>
        /// Watches for notifications from behavior.<br/>
        /// Watch is not durable; it lasts as long as behavior handle does.
        /// </summary>
        /// <typeparam name="TNotification">Notification type</typeparam>
        /// <param name="handler">Notification handler</param>
        /// <param name="replayNotificationsSince">Notifications published after the date will be replayed</param>
        /// <returns>Task that produces IDisposable unwatcher</returns>
        Task<IWatcher> WatchAsync<TNotification>(Action<TNotification> handler, DateTime? replayNotificationsSince = null)
            => WatchAsync<TNotification>(asyncHandler: n =>
            {
                handler(n);
                return Task.CompletedTask;
            }, replayNotificationsSince);

        /// <summary>
        /// Watches for notifications from behavior.<br/>
        /// Watch is not durable; it lasts as long as behavior handle does.
        /// </summary>
        /// <typeparam name="TNotification">Notification type</typeparam>
        /// <param name="asyncHandler">Async notification handler</param>
        /// <param name="replayNotificationsSince">Notifications published after the date will be replayed</param>
        /// <returns>Task that produces IDisposable unwatcher</returns>
        Task<IWatcher> WatchAsync<TNotification>(Func<TNotification, Task> asyncHandler, DateTime? replayNotificationsSince = null);
        
        /// <summary>
        /// Watches for notifications from behavior.<br/>
        /// Watch is not durable; it lasts as long as behavior handle does.
        /// </summary>
        /// <param name="notificationNames">Names of watched notifications</param>
        /// <param name="handler">Notification handler</param>
        /// <param name="replayNotificationsSince">Notifications published after the date will be replayed</param>
        /// <returns>Task that produces IDisposable unwatcher</returns>
        Task<IWatcher> WatchAsync(string[] notificationNames, Action<EventHolder> handler, DateTime? replayNotificationsSince = null)
            => WatchAsync(notificationNames, asyncHandler: n =>
            {
                handler(n);
                return Task.CompletedTask;
            }, replayNotificationsSince);
        
        /// <summary>
        /// Watches for notifications from behavior.<br/>
        /// Watch is not durable; it lasts as long as behavior handle does.
        /// </summary>
        /// <param name="notificationNames">Names of watched notifications</param>
        /// <param name="asyncHandler">Async notification handler</param>
        /// <param name="replayNotificationsSince">Notifications published after the date will be replayed</param>
        /// <returns>Task that produces IDisposable unwatcher</returns>
        Task<IWatcher> WatchAsync(string[] notificationNames, Func<EventHolder, Task> asyncHandler, DateTime? replayNotificationsSince = null);

        /// <summary>Watches a typed notification on matching topics.</summary>
        /// <remarks>Live notifications are filtered by the client runtime. Replay includes the latest retained
        /// notification matching the pattern and eligible notifications since the optional replay time.</remarks>
        /// <param name="topicPattern">A colon-separated topic pattern; <c>*</c> matches all topics.</param>
        /// <param name="handler">Notification handler.</param>
        /// <param name="replayNotificationsSince">Optional start time for historical replay.</param>
        public Task<IWatcher> WatchAsync<TNotification>(string topicPattern, Action<TNotification> handler, DateTime? replayNotificationsSince = null)
        {
            ArgumentNullException.ThrowIfNull(handler);
            return WatchAsync<TNotification>(topicPattern, notification =>
            {
                handler(notification);
                return Task.CompletedTask;
            }, replayNotificationsSince);
        }

        /// <summary>Watches a typed notification on matching topics.</summary>
        public Task<IWatcher> WatchAsync<TNotification>(string topicPattern, Func<TNotification, Task> asyncHandler, DateTime? replayNotificationsSince = null)
        {
            ArgumentNullException.ThrowIfNull(asyncHandler);
            return WatchAsync([new NotificationWatch(Event<TNotification>.Name, topicPattern)],
                holder => asyncHandler(((EventHolder<TNotification>)holder).Payload), replayNotificationsSince);
        }

        /// <summary>Watches notifications matching any of the specified name and topic pairs.</summary>
        /// <remarks>Overlapping selections deliver each notification once per watch. Each selection replays
        /// its latest matching retained notification and eligible notifications since the optional replay time.</remarks>
        /// <param name="notifications">Notification names and topic patterns.</param>
        /// <param name="handler">Notification handler.</param>
        /// <param name="replayNotificationsSince">Optional start time for historical replay.</param>
        public Task<IWatcher> WatchAsync(NotificationWatch[] notifications, Action<EventHolder> handler, DateTime? replayNotificationsSince = null)
        {
            ArgumentNullException.ThrowIfNull(handler);
            return WatchAsync(notifications, notification =>
            {
                handler(notification);
                return Task.CompletedTask;
            }, replayNotificationsSince);
        }

        /// <summary>Watches notifications matching any of the specified name and topic pairs.</summary>
        public Task<IWatcher> WatchAsync(NotificationWatch[] notifications, Func<EventHolder, Task> asyncHandler, DateTime? replayNotificationsSince = null)
        {
            ArgumentNullException.ThrowIfNull(asyncHandler);
            var selection = new NotificationWatchSelection(notifications);
            return selection.Watches.All(watch => watch.TopicPattern == "*")
                ? WatchAsync(selection.Names, asyncHandler, replayNotificationsSince)
                : throw new NotSupportedException("This behavior does not support topic-aware watches.");
        }

        /// <summary>Waits for the next notification matching a topic pattern.</summary>
        public async Task<TNotification> NextAsync<TNotification>(string topicPattern, DateTime? replayNotificationsSince = null)
        {
            var completion = new TaskCompletionSource<TNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var watcher = await WatchAsync<TNotification>(topicPattern, notification => completion.TrySetResult(notification), replayNotificationsSince);
            return await completion.Task;
        }

        /// <summary>Streams notifications matching a topic pattern.</summary>
        public async IAsyncEnumerable<TNotification> StreamAsync<TNotification>(string topicPattern, DateTime? replayNotificationsSince = null, CancellationToken cancellationToken = default)
        {
            while (!cancellationToken.IsCancellationRequested)
                yield return await NextAsync<TNotification>(topicPattern, replayNotificationsSince);
        }

        /// <summary>
        /// Waits for the next notification from behavior.
        /// </summary>
        /// <param name="replayNotificationsSince">Notifications published after the date will be replayed</param>
        /// <typeparam name="TNotification">Notification type</typeparam>
        /// <returns>Task that awaits for next notification of given type</returns>
        public async Task<TNotification> NextAsync<TNotification>(DateTime? replayNotificationsSince = null)
        {
            var waitHandle = new EventWaitHandle(false, EventResetMode.ManualReset);
            var notification = default(TNotification);
            await using var watcher = await WatchAsync<TNotification>(n =>
            {
                notification = n;
                waitHandle.Set();
            }, replayNotificationsSince);

            await waitHandle.WaitOneAsync();
            
            return notification;
        }

        /// <summary>
        /// Streams notifications from behavior.
        /// </summary>
        /// <param name="replayNotificationsSince">Notifications published after the date will be replayed</param>
        /// <param name="cancellationToken">Stream cancellation token</param>
        /// <typeparam name="TNotification">Notification type</typeparam>
        /// <returns>IAsyncEnumerable stream of notifications</returns>
        public async IAsyncEnumerable<TNotification> StreamAsync<TNotification>(DateTime? replayNotificationsSince = null, CancellationToken cancellationToken = default)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                yield return await NextAsync<TNotification>(replayNotificationsSince);
            }
        }

        /// <summary>
        /// Streams notifications from behavior.
        /// </summary>
        /// <param name="cancellationToken">Stream cancellation token</param>
        /// <typeparam name="TNotification">Notification type</typeparam>
        /// <returns>IAsyncEnumerable stream of notifications</returns>
        public IAsyncEnumerable<TNotification> StreamAsync<TNotification>(CancellationToken cancellationToken = default)
            => StreamAsync<TNotification>(null, cancellationToken);
    }
}
