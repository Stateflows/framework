using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Lock
{
    internal class InProcessLock : IStateflowsLock
    {
        private readonly ITenantAccessor tenantAccessor;
        private Dictionary<(string TenantId, string Key), EventWaitHandle> Events { get; } = new();

        public InProcessLock(ITenantAccessor tenantAccessor) => this.tenantAccessor = tenantAccessor;

        public Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, TimeSpan? timeout = null)
            => AquireLockAsync(id, string.Empty, timeout);
        
        public async Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, string scope, TimeSpan? timeout = null)
        {
            EventWaitHandle @event = null;
            var idString = scope == string.Empty ? id.ToString() : $"{id.ToString()}.{scope}";
            var key = (tenantAccessor.CurrentTenantId, idString);
            
            lock (Events)
            {
                if (!Events.TryGetValue(key, out @event))
                {
                    @event = new EventWaitHandle(true, EventResetMode.AutoReset);
                    Events.Add(key, @event);
                }
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ThreadPool.RegisterWaitForSingleObject(
                @event, (_, timedOut) => completion.TrySetResult(!timedOut), null,
                timeout ?? Timeout.InfiniteTimeSpan, true);
            try
            {
                if (!await completion.Task.ConfigureAwait(false))
                    throw new TimeoutException($"Timed out waiting for the behavior lock '{idString}'.");
            }
            finally
            {
                registration.Unregister(null);
            }

            return new StateflowsLockHandle(id, scope, new AsyncDisposableHandle(@event));
        }
    }
}
