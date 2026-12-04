using System;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common.Initializer;

namespace Stateflows.Common.Scheduler
{
    internal class Scheduler : IHostedService, IAsyncDisposable
    {
        private readonly CancellationTokenSource CancellationTokenSource = new();
        private readonly IStateflowsTenantExecutor Executor;
        private readonly AsyncServiceScope Scope;
        private readonly ILogger<Scheduler> Logger;
        private IBehaviorLocator Locator;
        private readonly IHostApplicationLifetime Lifetime;
        private Task? timingTask;

        private IServiceProvider ServiceProvider
            => Scope.ServiceProvider;

        private readonly MethodInfo SendAsyncMethod = typeof(IBehavior).GetMethod(nameof(IBehavior.SendAsync));

        public Scheduler(IServiceProvider serviceProvider, IHostApplicationLifetime lifetime)
        {
            Scope = serviceProvider.CreateAsyncScope();
            Locator = ServiceProvider.GetRequiredService<IBehaviorLocator>();
            Executor = ServiceProvider.GetRequiredService<IStateflowsTenantExecutor>();
            Logger = ServiceProvider.GetRequiredService<ILogger<Scheduler>>();
            Lifetime = lifetime;
        }

        public void ApplicationStarted()
        {
            Executor.ExecuteByTenantsAsync(InitiateBehaviors).Wait();
            Executor.ExecuteByTenantsAsync(HandleStartupEvents).Wait();
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Lifetime.ApplicationStarted.Register(ApplicationStarted);

            timingTask = TimingLoop(CancellationTokenSource.Token);

            return Task.CompletedTask;
        }

        private static DateTime GetCurrentTick()
            => new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, DateTime.Now.Minute, 0);

        private async Task TimingLoop(CancellationToken cancellationToken)
        {
            var lastTick = GetCurrentTick();

            while (!cancellationToken.IsCancellationRequested)
            {
                var diffInSeconds = (DateTime.Now - lastTick).TotalSeconds;

                if (diffInSeconds >= 60)
                {
                    lastTick = GetCurrentTick();

                    try
                    {
                        await Executor.ExecuteByTenantsAsync(HandleTimeEvents).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        Logger.LogError(LogTemplates.ExceptionLogTemplate, typeof(Scheduler).FullName, nameof(TimingLoop), e);
                    }

                }

                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task HandleTimeEvents()
        {
            await using var scope = ServiceProvider.CreateAsyncScope();

            try
            {
                var runner = scope.ServiceProvider.GetRequiredService<ScheduleExecutor>();

                await runner.ExecuteAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Logger.LogError(LogTemplates.ExceptionLogTemplate, typeof(Scheduler).FullName, nameof(HandleTimeEvents), e);
            }
        }

        private async Task InitiateBehaviors()
        {
            var tokens = BehaviorClassesInitializations.Instance.DefaultInstanceInitializationTokens;

            await Task.WhenAll(
                tokens.Select(async token =>
                {
                    token.RefreshEnvironment();

                    if (Locator.TryLocateBehavior(new BehaviorId(token.BehaviorClass, string.Empty), out var behavior))
                    {
                        var initializationEvent = await token.InitializationRequestFactory(ServiceProvider, token.BehaviorClass).ConfigureAwait(false);
                        await (SendAsyncMethod
                            .MakeGenericMethod(initializationEvent.GetType())
                            .Invoke(behavior, new object[] { initializationEvent, null }) as Task);
                    }
                })
            ).ConfigureAwait(false);
        }

        private async Task HandleStartupEvents()
        {
            await using var scope = ServiceProvider.CreateAsyncScope();

            try
            {
                var runner = scope.ServiceProvider.GetRequiredService<StartupExecutor>();

                await runner.ExecuteAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Logger.LogError(LogTemplates.ExceptionLogTemplate, typeof(Scheduler).FullName, nameof(HandleStartupEvents), e);
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            await CancellationTokenSource.CancelAsync();
            if (timingTask != null)
            {
                try
                {
                    await timingTask.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (timingTask.IsCanceled)
                {
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Scope.DisposeAsync();
            CancellationTokenSource.Dispose();
        }
    }
}