using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Enums;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.StateMachines;
using Stateflows.Storage.EntityFrameworkCore.EntityFrameworkCore;
using Stateflows.Storage.EntityFrameworkCore.EntityFrameworkCore.Entities;

namespace Activity.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyEntityFrameworkHardening
{
    public sealed record Notice(int Value);

    private sealed class FailureSwitch
    {
        public bool FailWrites { get; set; }
    }

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options, FailureSwitch failures)
        : DbContext(options), IStateflowsDbContext_v1
    {
        public DbSet<Context_v1> Contexts_v1 { get; set; } = null!;
        public DbSet<Notification_v1> Notifications_v1 { get; set; } = null!;
        public DbSet<Value_v1> Values_v1 { get; set; } = null!;

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => failures.FailWrites
                ? Task.FromException<int>(new InvalidOperationException("Injected write failure"))
                : base.SaveChangesAsync(cancellationToken);
    }

    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<FailureSwitch>();
        services.AddDbContextFactory<TestDbContext>(options =>
            options.UseInMemoryDatabase($"legacy-hardening-{Guid.NewGuid():N}"));
        services.AddStateflows(builder => builder.AddLegacyRuntime()
            .AddEntityFrameworkCoreStorage<TestDbContext>(StorageKind.All)
            .AddStateMachines(machines => machines.AddStateMachine("hardening", machine =>
                machine.AddInitialState("active"))));
        return services.BuildServiceProvider();
    }

    private static readonly BehaviorId Id = new(BehaviorType.StateMachine, "hardening", "same-id");

    private static EventHolder<Notice> Notification(int value, DateTime sentAt, int ttl, bool retained)
    {
        var holder = new Notice(value).ToEventHolder(senderId: Id);
        holder.Headers[EventHeaderNames.SentAt] = sentAt;
        holder.Headers[EventHeaderNames.TimeToLive] = ttl;
        holder.Headers[EventHeaderNames.Retain] = retained;
        return holder;
    }

    [TestMethod]
    public async Task NotificationStorageUsesOwnerWithoutChangingOriginalSender()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsNotificationsStorage>();
        var owner = new BehaviorId(BehaviorType.StateMachine, "relay", "notice");
        var notification = Notification(1, DateTime.Now, 0, retained: true);

        await storage.SaveNotificationsAsync(owner, [notification]);

        var stored = (await storage.GetNotificationsAsync(owner, [notification.Name], DateTime.MaxValue)).Single();
        Assert.AreEqual(Id, stored.SenderId);
        Assert.AreEqual(notification.Id, stored.Id);
        Assert.AreEqual(0, (await storage.GetNotificationsAsync(Id, [notification.Name], DateTime.MaxValue)).Count());
    }

    [TestMethod]
    public async Task LatestRetainedNotificationExpiresAfterPositiveTtl()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsNotificationsStorage>();
        var notification = Notification(1, DateTime.Now.AddMinutes(-2), 1, retained: true);
        await storage.SaveNotificationsAsync(Id, [notification]);

        var replay = (await storage.GetNotificationsAsync(Id, [notification.Name], DateTime.Now)).ToArray();
        Assert.AreEqual(0, replay.Length, "A retained value with positive TTL must expire.");
    }

    [TestMethod]
    public async Task ReplacedRetainedNotificationIsRemovedFromHistory()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsNotificationsStorage>();
        var since = DateTime.Now.AddMinutes(-1);
        var previous = Notification(1, DateTime.Now.AddSeconds(-10), 300, retained: true);
        var latest = Notification(2, DateTime.Now, 300, retained: true);
        await storage.SaveNotificationsAsync(Id, [previous]);
        await storage.SaveNotificationsAsync(Id, [latest]);

        var replay = (await storage.GetNotificationsAsync(Id, [latest.Name], since))
            .Cast<EventHolder<Notice>>().Select(holder => holder.Payload.Value).ToArray();
        CollectionAssert.AreEqual(new[] { 2 }, replay);
    }

    [TestMethod]
    public async Task TopicWatchReplaysLatestMatchingRetainedValueFromStorage()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsNotificationsStorage>();
        var first = Notification(1, DateTime.Now.AddSeconds(-20), 300, retained: true);
        first.Headers[EventHeaderNames.Topic] = "alpha:one";
        var replacement = Notification(2, DateTime.Now.AddSeconds(-10), 300, retained: true);
        replacement.Headers[EventHeaderNames.Topic] = "alpha:one";
        var other = Notification(3, DateTime.Now, 300, retained: true);
        other.Headers[EventHeaderNames.Topic] = "beta:one";
        await storage.SaveNotificationsAsync(Id, [first]);
        await storage.SaveNotificationsAsync(Id, [replacement, other]);

        Assert.IsTrue(provider.GetRequiredService<IStateMachineLocator>()
            .TryLocateStateMachine(new StateMachineId("hardening", "same-id"), out var machine));
        using (machine)
        {
            var received = new List<int>();
            await using var watcher = await machine.WatchAsync<Notice>("alpha:*", notice => received.Add(notice.Value));
            await watcher.WaitForDeliveryAsync();
            CollectionAssert.AreEqual(new[] { 2 }, received);
        }
        var nameOnly = (await storage.GetNotificationsAsync(Id, [other.Name], DateTime.MaxValue))
            .Cast<EventHolder<Notice>>().Select(holder => holder.Payload.Value).ToArray();
        CollectionAssert.AreEqual(new[] { 3 }, nameOnly);
    }

    [TestMethod]
    public async Task TypedWatchReplaysOnlyLatestRetainedValue()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsNotificationsStorage>();
        var since = DateTime.Now.AddMinutes(-1);
        var previous = Notification(1, DateTime.Now.AddSeconds(-10), 300, retained: true);
        var latest = Notification(2, DateTime.Now, 300, retained: true);
        await storage.SaveNotificationsAsync(Id, [previous]);
        await storage.SaveNotificationsAsync(Id, [latest]);
        Assert.IsTrue(provider.GetRequiredService<IStateMachineLocator>()
            .TryLocateStateMachine(new StateMachineId("hardening", "same-id"), out var machine));
        using (machine)
        {
            var received = new List<int>();
            await using var watcher = await machine.WatchAsync<Notice>(notice =>
            {
                received.Add(notice.Value);
                return Task.CompletedTask;
            }, since);
            await watcher.WaitForDeliveryAsync();
            CollectionAssert.AreEqual(new[] { 2 }, received);
        }
    }

    [TestMethod]
    public async Task UntypedWatchReplaysOnlyLatestRetainedValue()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsNotificationsStorage>();
        var since = DateTime.Now.AddMinutes(-1);
        var previous = Notification(1, DateTime.Now.AddSeconds(-10), 300, retained: true);
        var latest = Notification(2, DateTime.Now, 300, retained: true);
        await storage.SaveNotificationsAsync(Id, [previous]);
        await storage.SaveNotificationsAsync(Id, [latest]);
        Assert.IsTrue(provider.GetRequiredService<IStateMachineLocator>()
            .TryLocateStateMachine(new StateMachineId("hardening", "same-id"), out var machine));
        using (machine)
        {
            var received = new List<int>();
            await using var watcher = await machine.WatchAsync([latest.Name], notification =>
            {
                received.Add(((EventHolder<Notice>)notification).Payload.Value);
                return Task.CompletedTask;
            }, since);
            await watcher.WaitForDeliveryAsync();
            CollectionAssert.AreEqual(new[] { 2 }, received);
        }
    }

    [TestMethod]
    public async Task FailedContextWriteIsReportedToCaller()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsStorage>();
        provider.GetRequiredService<FailureSwitch>().FailWrites = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => storage.DehydrateAsync(new StateflowsContext(Id)));
    }

    [TestMethod]
    public async Task CorruptPersistedContextDoesNotBecomeAnEmptyContext()
    {
        await using var provider = CreateProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<TestDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Contexts_v1.Add(new Context_v1(Id.BehaviorClass.ToString(), Id.ToString(), null, false, "{invalid json"));
            await db.SaveChangesAsync();
        }

        var storage = provider.GetRequiredService<IStateflowsStorage>();
        await Assert.ThrowsAsync<Exception>(() => storage.HydrateAsync(Id));
    }

    [TestMethod]
    public async Task CorruptScheduledContextDoesNotBecomeAnEmptyScan()
    {
        await using var provider = CreateProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<TestDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Contexts_v1.Add(new Context_v1(Id.BehaviorClass.ToString(), Id.ToString(), DateTime.UtcNow.AddMinutes(-1), false, "{invalid json"));
            await db.SaveChangesAsync();
        }

        var storage = provider.GetRequiredService<IStateflowsStorage>();
        await Assert.ThrowsAsync<Exception>(() => storage.GetTimeTriggeredContextsAsync([Id.BehaviorClass]));
    }

    [TestMethod]
    public async Task NonRetainedExpiredNotificationIsNotReplayed()
    {
        await using var provider = CreateProvider();
        var storage = provider.GetRequiredService<IStateflowsNotificationsStorage>();
        var expired = Notification(1, DateTime.Now.AddMinutes(-2), 1, retained: false);
        await storage.SaveNotificationsAsync(Id, [expired]);
        var replay = await storage.GetNotificationsAsync(Id, [expired.Name], DateTime.Now.AddHours(-1));
        Assert.IsFalse(replay.Any());
    }
}
