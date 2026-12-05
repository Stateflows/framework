using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stateflows.Common;
using Stateflows.Common.Engine.Interfaces;

namespace StateMachine.IntegrationTests.Tests;

[TestClass]
public sealed class LegacyRuntimeShutdown
{
    public sealed record Block;

    [TestMethod]
    public async Task ShutdownWaitsForAcceptedExecutionToFinish()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; })
            .ConfigureServices(services => services.AddStateflows(builder => builder.AddLegacyRuntime()
                .AddStateMachines(machines => machines.AddStateMachine("shutdown-drain", machine => machine
                    .AddInitialState("active", state => state.AddInternalTransition<Block>(transition =>
                        transition.AddEffect(async _ =>
                        {
                            entered.TrySetResult();
                            await release.Task;
                        })))))))
            .Build();
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IStateMachineLocator>();
            Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("shutdown-drain", "one"), out var machine));
            using (machine)
            {
                var execution = machine.SendAsync(new Block());
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                using var shutdownDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var stopping = host.StopAsync(shutdownDeadline.Token);
                try
                {
                    var completed = await Task.WhenAny(stopping, Task.Delay(500));
                    Assert.AreNotSame(stopping, completed, "Shutdown must wait for an accepted in-flight execution.");
                }
                finally
                {
                    release.TrySetResult();
                    await execution.WaitAsync(TimeSpan.FromSeconds(10));
                    await stopping.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task ShutdownCompletesWaitingCallerAsOverloaded()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; })
            .ConfigureServices(services => services.AddStateflows(builder => builder.AddLegacyRuntime()
                .AddResource("shutdown-resource", resource => resource.SetMaxConcurrentBehaviorExecutions(1)
                    .SetMaxQueuedBehaviorExecutions(1))
                .AddStateMachines(machines => machines.AddStateMachine("shutdown-queue", machine => machine
                    .SetResourceName("shutdown-resource")
                    .AddInitialState("active", state => state.AddInternalTransition<Block>(transition =>
                        transition.AddEffect(async _ =>
                        {
                            entered.TrySetResult();
                            await release.Task;
                        })))))))
            .Build();
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var locator = scope.ServiceProvider.GetRequiredService<IStateMachineLocator>();
            Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("shutdown-queue", "first"), out var first));
            Assert.IsTrue(locator.TryLocateStateMachine(new StateMachineId("shutdown-queue", "second"), out var second));
            using (first)
            using (second)
            {
                var running = first.SendAsync(new Block());
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var waiting = second.SendAsync(new Block());
                var resource = host.Services.GetRequiredService<IStateflowsResources>().Resources
                    .Single(item => item.Name == "shutdown-resource");
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (resource.WaitingExecutionsCount == 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(10);
                Assert.IsTrue(resource.WaitingExecutionsCount > 0, "The second call must be waiting before shutdown.");

                using var shutdownDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var stopping = host.StopAsync(shutdownDeadline.Token);
                try
                {
                    var completed = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(2)));
                    Assert.AreSame(waiting, completed, "Shutdown must complete waiting callers.");
                    Assert.AreEqual(EventStatus.Overloaded, (await waiting).Status);
                }
                finally
                {
                    release.TrySetResult();
                    await running.WaitAsync(TimeSpan.FromSeconds(10));
                    await stopping.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
