using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Common;
using Stateflows.Common.Utilities;
using Stateflows.Common.Interfaces;
using Stateflows.Storage.EntityFrameworkCore.EntityFrameworkCore;
using Stateflows.Storage.EntityFrameworkCore.EntityFrameworkCore.Entities;

namespace Stateflows.Storage.EntityFrameworkCore.Stateflows
{
    internal class EntityFrameworkCoreNotificationsStorage<TDbContext>(IServiceProvider serviceProvider) : ITopicNotificationsStorage
        where TDbContext : DbContext, IStateflowsDbContext_v1
    {
        public async Task SaveNotificationsAsync(BehaviorId behaviorId, EventHolder[] notifications)
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var dbContextFactory = scope.ServiceProvider.GetService<IDbContextFactory<TDbContext>>() ?? new DbContextFactory<TDbContext>(scope.ServiceProvider);
            var dbContext = await dbContextFactory.CreateDbContextAsync();
            
            var retainedKeys = notifications.Where(n => n.Retained).Select(n => (n.Name, Topic(n))).ToHashSet();
            var now = DateTime.Now;
            var obsolete = await dbContext.Notifications_v1.Where(n =>
                n.SenderType == behaviorId.Type &&
                n.SenderName == behaviorId.Name &&
                n.SenderInstance == behaviorId.Instance &&
                ((!n.Retained && n.TimeToLive <= 0) ||
                    n.Retained ||
                    (n.TimeToLive > 0 && n.SentAt.AddSeconds(n.TimeToLive) <= now)))
                .ToArrayAsync();
            var storedTopics = obsolete.Where(n => n.Retained)
                .ToDictionary(n => n, n => Topic((EventHolder)StateflowsJsonConverter.DeserializeObject(n.Data)));
            var latestStored = obsolete.Where(n => n.Retained)
                .GroupBy(n => (n.Name, storedTopics[n])).Select(group => group.MaxBy(n => n.Id)!).ToHashSet();
            dbContext.Notifications_v1.RemoveRange(obsolete.Where(n =>
                !n.Retained || retainedKeys.Contains((n.Name, storedTopics[n])) || !latestStored.Contains(n) ||
                (n.TimeToLive > 0 && n.SentAt.AddSeconds(n.TimeToLive) <= now)));
            var latestRetained = notifications.Where(n => n.Retained)
                .GroupBy(n => (n.Name, Topic(n))).Select(group => group.Last()).ToHashSet();
            dbContext.Notifications_v1.AddRange(notifications.Where(n =>
                (n.Retained ? latestRetained.Contains(n) : n.TimeToLive > 0) &&
                (n.TimeToLive <= 0 || n.SentAt.AddSeconds(n.TimeToLive) > now))
                .Select(n => new Notification_v1(n)
                {
                    SenderType = behaviorId.Type,
                    SenderName = behaviorId.Name,
                    SenderInstance = behaviorId.Instance
                }));
            await dbContext.SaveChangesAsync();
                
            dbContext.ChangeTracker.Clear();
        }

        public async Task<IEnumerable<EventHolder>> GetNotificationsAsync(BehaviorId behaviorId, string[] notificationNames, DateTime lastNotificationCheck)
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var dbContextFactory = scope.ServiceProvider.GetService<IDbContextFactory<TDbContext>>() ?? new DbContextFactory<TDbContext>(scope.ServiceProvider);
            var dbContext = await dbContextFactory.CreateDbContextAsync();
            
            var now = DateTime.Now;
            var notifications = await dbContext.Notifications_v1
                .Where(n =>
                    n.SenderType == behaviorId.Type &&
                    n.SenderName == behaviorId.Name &&
                    n.SenderInstance == behaviorId.Instance &&
                    notificationNames.Contains(n.Name) &&
                    (
                        n.SentAt >= lastNotificationCheck ||
                        n.Retained
                    )
                )
                .AsNoTracking()
                .ToArrayAsync();
            
            var latestRetained = notifications.Where(n => n.Retained)
                .GroupBy(n => n.Name)
                .Select(group => group.MaxBy(n => n.Id)!)
                .ToHashSet();
            notifications = notifications.OrderBy(n => n.Id).Where(n =>
                (n.Retained ? latestRetained.Contains(n) : n.TimeToLive > 0) &&
                (n.TimeToLive <= 0 || n.SentAt.AddSeconds(n.TimeToLive) > now) &&
                (n.SentAt >= lastNotificationCheck || latestRetained.Contains(n))).ToArray();
            
            var result = notifications.Select(n => (EventHolder)StateflowsJsonConverter.DeserializeObject(n.Data));
            
            return result;
        }

        public async Task<IEnumerable<EventHolder>> GetTopicNotificationsAsync(BehaviorId behaviorId, NotificationWatch[] watches, DateTime since)
        {
            ArgumentNullException.ThrowIfNull(watches);
            if (watches.Length == 0 || watches.Any(watch => watch == null || string.IsNullOrWhiteSpace(watch.Name)))
                throw new ArgumentException("At least one named notification is required.", nameof(watches));
            var patterns = watches.Select(watch => (watch.Name, Pattern: NotificationTopics.ParsePattern(watch.TopicPattern))).ToArray();
            var names = watches.Select(watch => watch.Name).Distinct().ToArray();
            var rows = await LoadAsync(behaviorId, names, since);
            var retained = rows.Where(row => row.Row.Retained).ToArray();
            var latest = patterns.Select(pattern => retained.LastOrDefault(row =>
                    row.Holder.Name == pattern.Name && pattern.Pattern.MatchesTopic(Topic(row.Holder))))
                .Where(row => row.Holder != null).Select(row => row.Row.Id).ToHashSet();
            return rows.Where(row => patterns.Any(pattern => row.Holder.Name == pattern.Name &&
                        pattern.Pattern.MatchesTopic(Topic(row.Holder))) &&
                    (row.Row.SentAt >= since || latest.Contains(row.Row.Id)))
                .Select(row => row.Holder).ToArray();
        }

        public async Task<IEnumerable<EventHolder>> GetRetainedNotificationsAsync(BehaviorId behaviorId, string name)
            => (await LoadAsync(behaviorId, [name], DateTime.MaxValue))
                .Where(row => row.Row.Retained).Select(row => row.Holder).ToArray();

        private async Task<(Notification_v1 Row, EventHolder Holder)[]> LoadAsync(BehaviorId behaviorId, string[] names, DateTime since)
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var factory = scope.ServiceProvider.GetService<IDbContextFactory<TDbContext>>() ?? new DbContextFactory<TDbContext>(scope.ServiceProvider);
            await using var db = await factory.CreateDbContextAsync();
            var rows = await db.Notifications_v1.AsNoTracking().Where(n =>
                n.SenderType == behaviorId.Type && n.SenderName == behaviorId.Name &&
                n.SenderInstance == behaviorId.Instance && names.Contains(n.Name) &&
                (n.Retained || n.SentAt >= since)).OrderBy(n => n.Id).ToArrayAsync();
            var decoded = rows.Select(row => (Row: row, Holder: (EventHolder)StateflowsJsonConverter.DeserializeObject(row.Data))).ToArray();
            var latest = decoded.Where(row => row.Row.Retained).GroupBy(row => (row.Holder.Name, Topic(row.Holder)))
                .Select(group => group.Last().Row.Id).ToHashSet();
            var now = DateTime.Now;
            return decoded.Where(row => (row.Row.Retained ? latest.Contains(row.Row.Id) : row.Row.TimeToLive > 0) &&
                (row.Row.TimeToLive <= 0 || row.Row.SentAt.AddSeconds(row.Row.TimeToLive) > now)).ToArray();
        }

        private static string Topic(EventHolder notification)
            => EventHeaderValues.Get<string>(notification.Headers, EventHeaderNames.Topic) ?? "";

        public void Dispose()
        { }
    }
}
