using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stateflows.Common;
using Stateflows.Common.Interfaces;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyRuntimeWatchIsolation
{
    public sealed record Publish;
    public sealed record Notice;

    private sealed class FixedTenantProvider(string tenant) : IStateflowsTenantProvider
    {
        public string GetCurrentTenantId() => tenant;
        public Task<IEnumerable<string>> GetAllTenantsAsync() => Task.FromResult<IEnumerable<string>>([tenant]);
    }

    private static IHost CreateHost(string tenant) =>
        Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; })
            .ConfigureServices(services =>
            {
                services.AddSingleton<IStateflowsTenantProvider>(new FixedTenantProvider(tenant));
                services.AddStateflows(builder => builder.AddLegacyRuntime()
                    .AddStateMachines(machines => machines.AddStateMachine("watch-isolation", machine => machine
                        .AddInitialState("active", state => state.AddInternalTransition<Publish>(transition =>
                            transition.AddEffect(context =>
                            {
                                context.Behavior.Publish(new Notice(), _ => { });
                                return Task.CompletedTask;
                            }))))));
            })
            .Build();

    [TestMethod]
    public async Task WatchInAnotherHostAndTenantDoesNotReceiveSameIdPublication()
    {
        using var first = CreateHost("tenant-a");
        using var second = CreateHost("tenant-b");
        await first.StartAsync();
        await second.StartAsync();
        try
        {
            using var firstScope = first.Services.CreateScope();
            using var secondScope = second.Services.CreateScope();
            var id = new StateMachineId("watch-isolation", "shared");
            var firstLocator = firstScope.ServiceProvider.GetRequiredService<IStateMachineLocator>();
            var secondLocator = secondScope.ServiceProvider.GetRequiredService<IStateMachineLocator>();
            Assert.IsTrue(firstLocator.TryLocateStateMachine(id, out var publisher));
            Assert.IsTrue(secondLocator.TryLocateStateMachine(id, out var watcherBehavior));
            using (publisher)
            using (watcherBehavior)
            {
                var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var localDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await using var localWatcher = await publisher.WatchAsync<Notice>(_ =>
                {
                    localDelivered.TrySetResult();
                    return Task.CompletedTask;
                });
                await using var watcher = await watcherBehavior.WatchAsync<Notice>(_ =>
                {
                    delivered.TrySetResult();
                    return Task.CompletedTask;
                });
                Assert.AreEqual(EventStatus.Initialized, (await publisher.SendAsync(new Initialize())).Status);
                Assert.AreEqual(EventStatus.Consumed, (await publisher.SendAsync(new Publish())).Status);
                await localDelivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Task.Delay(250);
                Assert.IsFalse(delivered.Task.IsCompleted, "A watch in another tenant must not receive the publication.");
            }
        }
        finally
        {
            await second.StopAsync();
            await first.StopAsync();
        }
    }
}
