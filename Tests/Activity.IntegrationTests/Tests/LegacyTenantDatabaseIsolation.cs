using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stateflows;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.StateMachines;
using Stateflows.Storage.EntityFrameworkCore.EntityFrameworkCore;
using Stateflows.Storage.EntityFrameworkCore.EntityFrameworkCore.Entities;

namespace Activity.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyTenantDatabaseIsolation
{
    public sealed record Advance;
    public sealed record PublishNotice(string Value);
    public sealed record Notice(string Value);
    public sealed record TestClaim(string Type, string Value);
    public sealed record TestClaimsHeader(TestClaim[] Claims);

    private sealed class TenantProvider : IStateflowsTenantProvider
    {
        public static readonly AsyncLocal<string?> Current = new();
        public static readonly AsyncLocal<ClaimsPrincipal?> Principal = new();
        public string GetCurrentTenantId() => Current.Value ?? "host";
        public Task<IEnumerable<string>> GetAllTenantsAsync() =>
            Task.FromResult<IEnumerable<string>>(Domains.Where(domain => domain.Enabled).Select(domain => domain.Id));
    }

    private static readonly (string Id, bool Enabled)[] Domains =
        [("tenant-a", true), ("tenant-b", true), ("tenant-disabled", false)];

    private sealed class TenantInterceptor : IStateflowsTenantInterceptor
    {
        public async Task ExecuteAsync(string tenantId, Func<Task> next)
        {
            var previous = TenantProvider.Current.Value;
            var previousPrincipal = TenantProvider.Principal.Value;
            TenantProvider.Current.Value = tenantId;
            TenantProvider.Principal.Value = PrincipalFor(tenantId, "scheduler");
            try { await next(); }
            finally
            {
                TenantProvider.Current.Value = previous;
                TenantProvider.Principal.Value = previousPrincipal;
            }
        }
    }

    private static ClaimsPrincipal PrincipalFor(string domain, string user) =>
        new(new ClaimsIdentity([new Claim("domain", domain), new Claim(ClaimTypes.NameIdentifier, user)]));

    private sealed class DomainClientInterceptor : IStateflowsClientInterceptor
    {
        public async Task DispatchEventAsync<TEvent>(
            BehaviorId targetBehaviorId, TEvent @event, IDictionary<string, object> headers, Func<Task> next)
        {
            headers["test-domain"] = TenantProvider.Current.Value
                ?? throw new InvalidOperationException("No ambient domain.");
            var principal = TenantProvider.Principal.Value
                ?? throw new InvalidOperationException("No ambient principal.");
            headers["test-principal"] = new TestClaimsHeader(principal.Claims
                .Select(claim => new TestClaim(claim.Type, claim.Value)).ToArray());
            await next();
        }
    }

    private sealed class DomainExecutionInterceptor : IStateflowsExecutionInterceptor
    {
        public bool BeforeExecute(BehaviorId behaviorId, EventHolder eventHolder)
        {
            if (!eventHolder.Headers.TryGetValue("test-domain", out var domain) ||
                domain is not string domainId ||
                !eventHolder.Headers.TryGetValue("test-principal", out var principal) ||
                principal is not TestClaimsHeader claims)
                return false;

            TenantProvider.Current.Value = domainId;
            TenantProvider.Principal.Value = new ClaimsPrincipal(
                new ClaimsIdentity(claims.Claims.Select(claim => new Claim(claim.Type, claim.Value))));
            return true;
        }

        public void AfterExecute(BehaviorId behaviorId, EventHolder eventHolder) { }
    }

    private sealed class TenantLockFactory : IStateflowsLock
    {
        private readonly ConcurrentDictionary<(string Tenant, string Key), SemaphoreSlim> locks = new();
        public ConcurrentBag<string> SelectedTenants { get; } = [];

        public Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, TimeSpan? timeout = null) =>
            AquireLockAsync(id, string.Empty, timeout);

        public async Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, string scope, TimeSpan? timeout = null)
        {
            var tenant = TenantProvider.Current.Value ?? throw new InvalidOperationException("No ambient domain for lock.");
            SelectedTenants.Add(tenant);
            var gate = locks.GetOrAdd((tenant, $"{id}.{scope}"), _ => new SemaphoreSlim(1, 1));
            if (!await gate.WaitAsync(timeout ?? Timeout.InfiniteTimeSpan))
                throw new TimeoutException("Timed out acquiring the test lock.");
            return new StateflowsLockHandle(id, scope, new LockLease(gate));
        }

        private sealed class LockLease(SemaphoreSlim gate) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                gate.Release();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class TenantDbContext(DbContextOptions<TenantDbContext> options)
        : DbContext(options), IStateflowsDbContext_v1
    {
        public DbSet<Context_v1> Contexts_v1 { get; set; } = null!;
        public DbSet<Notification_v1> Notifications_v1 { get; set; } = null!;
        public DbSet<Value_v1> Values_v1 { get; set; } = null!;
    }

    private sealed class TenantDbContextFactory(InMemoryDatabaseRoot root) : IDbContextFactory<TenantDbContext>
    {
        public TenantDbContext CreateDbContext()
        {
            var tenant = TenantProvider.Current.Value ?? "host";
            var options = new DbContextOptionsBuilder<TenantDbContext>()
                .UseInMemoryDatabase(tenant, root).Options;
            return new TenantDbContext(options);
        }
    }

    private static IHost CreateHost(InMemoryDatabaseRoot root, TenantLockFactory locks, ConcurrentBag<string> observed) => Host.CreateDefaultBuilder()
        .UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; })
        .ConfigureServices(services =>
        {
            services.AddSingleton<IStateflowsTenantProvider, TenantProvider>();
            services.AddSingleton<IStateflowsTenantInterceptor, TenantInterceptor>();
            services.AddSingleton<IStateflowsClientInterceptor, DomainClientInterceptor>();
            services.AddSingleton<IStateflowsExecutionInterceptor, DomainExecutionInterceptor>();
            services.AddSingleton<IStateflowsLock>(locks);
            services.AddSingleton<IDbContextFactory<TenantDbContext>>(new TenantDbContextFactory(root));
            services.AddScoped(provider => provider.GetRequiredService<IDbContextFactory<TenantDbContext>>().CreateDbContext());
            services.AddStateflows(builder => builder.AddLegacyRuntime()
                .AddEntityFrameworkCoreStorage<TenantDbContext>()
                .AddStateMachines(machines => machines.AddStateMachine("tenant-database", machine => machine
                    .AddInitialState("active", state => state
                        .AddTransition<Advance>("done", transition => transition.AddEffect(_ =>
                        {
                            observed.Add($"{TenantProvider.Current.Value}:{TenantProvider.Principal.Value?.FindFirst(ClaimTypes.NameIdentifier)?.Value}");
                            return Task.CompletedTask;
                        }))
                        .AddInternalTransition<PublishNotice>(transition => transition.AddEffect(context =>
                        {
                            context.Behavior.Publish(new Notice(context.Event.Value),
                                builder => builder.Retain(), new Dictionary<string, object>
                                {
                                    [EventHeaderNames.Topic] = "shared:notice",
                                    [EventHeaderNames.GlobalPublish] = true
                                });
                            return Task.CompletedTask;
                        }))
                        .AddInternalTransition<Notice>(transition => transition.AddEffect(context =>
                        {
                            observed.Add($"notice:{context.Event.Value}");
                            return Task.CompletedTask;
                        })))
                    .AddState("done"))));
        })
        .Build();

    [TestMethod]
    public async Task TwoHostsUseTheCorrectTenantDatabaseForTheSameBehaviorId()
    {
        var root = new InMemoryDatabaseRoot();
        var locks = new TenantLockFactory();
        var observed = new ConcurrentBag<string>();
        using var first = CreateHost(root, locks, observed);
        using var second = CreateHost(root, locks, observed);
        await first.StartAsync();
        await second.StartAsync();
        try
        {
            using var firstScope = first.Services.CreateScope();
            using var secondScope = second.Services.CreateScope();
            var id = new StateMachineId("tenant-database", "shared");
            TenantProvider.Current.Value = "tenant-a";
            TenantProvider.Principal.Value = PrincipalFor("tenant-a", "alice");
            Assert.IsTrue(firstScope.ServiceProvider.GetRequiredService<IStateMachineLocator>().TryLocateStateMachine(id, out var a));
            using (a)
                Assert.AreEqual(EventStatus.Consumed, (await a.SendAsync(new Advance())).Status);
            Assert.AreEqual("alice", TenantProvider.Principal.Value.FindFirst(ClaimTypes.NameIdentifier)?.Value);

            TenantProvider.Current.Value = "tenant-b";
            TenantProvider.Principal.Value = PrincipalFor("tenant-b", "bob");
            Assert.IsTrue(secondScope.ServiceProvider.GetRequiredService<IStateMachineLocator>().TryLocateStateMachine(id, out var b));
            using (b)
            {
                Assert.AreEqual("active", (await b.GetStatusAsync()).Response.CurrentStates.Value);
                Assert.AreEqual(EventStatus.Consumed, (await b.SendAsync(new Advance())).Status);
            }
            CollectionAssert.AreEquivalent(new[] { "tenant-a:alice", "tenant-b:bob" }, observed.ToArray());
            CollectionAssert.AreEquivalent(new[] { "tenant-a", "tenant-b" }, locks.SelectedTenants.Distinct().ToArray());

            TenantProvider.Current.Value = "tenant-disabled";
            TenantProvider.Principal.Value = PrincipalFor("tenant-disabled", "user");
            Assert.IsTrue(firstScope.ServiceProvider.GetRequiredService<IStateMachineLocator>().TryLocateStateMachine(id, out var disabled));
            using (disabled)
                await Assert.ThrowsAsync<InvalidOperationException>(() => disabled.SendAsync(new Advance()));

            var factory = first.Services.GetRequiredService<IDbContextFactory<TenantDbContext>>();
            TenantProvider.Current.Value = "tenant-a";
            await using var aDb = await factory.CreateDbContextAsync();
            TenantProvider.Current.Value = "tenant-b";
            await using var bDb = await factory.CreateDbContextAsync();
            TenantProvider.Current.Value = "host";
            await using var hostDb = await factory.CreateDbContextAsync();
            var behaviorKey = id.BehaviorId.ToString();
            Assert.AreEqual(1, await aDb.Contexts_v1.CountAsync(context => context.BehaviorId == behaviorKey));
            Assert.AreEqual(1, await bDb.Contexts_v1.CountAsync(context => context.BehaviorId == behaviorKey));
            Assert.AreEqual(0, await hostDb.Contexts_v1.CountAsync());
        }
        finally
        {
            TenantProvider.Current.Value = null;
            TenantProvider.Principal.Value = null;
            await second.StopAsync();
            await first.StopAsync();
        }
    }

    [TestMethod]
    public async Task OpenSubscriptionAndRetainedReplayWorkAcrossHosts()
    {
        var root = new InMemoryDatabaseRoot();
        var locks = new TenantLockFactory();
        var observed = new ConcurrentBag<string>();
        using var first = CreateHost(root, locks, observed);
        using var second = CreateHost(root, locks, observed);
        await first.StartAsync();
        await second.StartAsync();
        try
        {
            TenantProvider.Current.Value = "tenant-a";
            TenantProvider.Principal.Value = PrincipalFor("tenant-a", "alice");
            using var firstScope = first.Services.CreateScope();
            using var secondScope = second.Services.CreateScope();
            var publisherId = new StateMachineId("tenant-database", "publisher");
            var receiverId = new StateMachineId("tenant-database", "receiver");
            Assert.IsTrue(firstScope.ServiceProvider.GetRequiredService<IStateMachineLocator>().TryLocateStateMachine(publisherId, out var publisher));
            Assert.IsTrue(secondScope.ServiceProvider.GetRequiredService<IStateMachineLocator>().TryLocateStateMachine(receiverId, out var receiver));
            using (publisher)
            using (receiver)
            {
                Assert.AreEqual(EventStatus.Initialized, (await receiver.SendAsync(new Initialize())).Status);
                Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new PublishNotice("retained"))).Status);
                secondScope.ServiceProvider.GetRequiredService<ITenantAccessor>().CurrentTenantId = "tenant-a";
                await secondScope.ServiceProvider.GetRequiredService<IStateflowsSubscriber>()
                    .SubscribeAsync<Notice>(receiverId, "shared:*");
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!observed.Contains("notice:retained") && DateTime.UtcNow < deadline)
                    await Task.Delay(20);
                Assert.IsTrue(observed.Contains("notice:retained"));
                Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new PublishNotice("live"))).Status);
                deadline = DateTime.UtcNow.AddSeconds(10);
                while (!observed.Contains("notice:live") && DateTime.UtcNow < deadline)
                    await Task.Delay(20);
                Assert.IsTrue(observed.Contains("notice:live"));
            }
        }
        finally
        {
            TenantProvider.Current.Value = null;
            TenantProvider.Principal.Value = null;
            await second.StopAsync();
            await first.StopAsync();
        }
    }
}
