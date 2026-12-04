using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Stateflows.Common.Classes;

namespace Stateflows.Common
{
    internal class StateflowsService(StateflowsEngine stateflowsEngine, StateflowsResources resources) : IHostedService
    {
        private readonly object sync = new();
        private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool stopping;
        private int active;

        public async ValueTask<ExecutionToken> EnqueueEventAsync(BehaviorId id, EventHolder eventHolder, IServiceProvider serviceProvider)
        {
            var token = await ExecutionToken.CreateAsync(id, eventHolder, serviceProvider);
            IDisposable? lease = null;
            if (eventHolder.BoxedPayload is not BehaviorOutput)
            {
                var resource = resources.ResourcesByName[resources.ResourcesByBehaviorClass[id.BehaviorClass].Name];
                var admission = await resource.TryAcquireAsync();
                if (!admission.IsAdmitted)
                {
                    Reject(token);
                    return token;
                }
                lease = admission.Lease;
            }

            lock (sync)
            {
                if (stopping)
                {
                    lease?.Dispose();
                    Reject(token);
                    return token;
                }
                active++;
            }

            _ = ExecuteAsync(token, lease);
            return token;
        }

        private static void Reject(ExecutionToken token)
        {
            token.Status = EventStatus.Overloaded;
            token.Validation = new EventValidation(true);
            token.Handled.Set();
        }

        private async Task ExecuteAsync(ExecutionToken token, IDisposable? lease)
        {
            try
            {
                await stateflowsEngine.HandleEventAsync(token);
            }
            finally
            {
                lease?.Dispose();
                lock (sync)
                {
                    active--;
                    if (stopping && active == 0)
                        drained.TrySetResult();
                }
            }
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            lock (sync)
            {
                stopping = true;
                resources.BeginShutdown();
                if (active == 0)
                    drained.TrySetResult();
            }
            await drained.Task.WaitAsync(cancellationToken);
        }
    }
}
