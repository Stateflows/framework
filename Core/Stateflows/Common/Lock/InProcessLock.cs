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
        
        public Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, string scope, TimeSpan? timeout = null)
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

            if (!@event.WaitOne(timeout ?? Timeout.InfiniteTimeSpan))
                throw new TimeoutException($"Timed out waiting for the behavior lock '{idString}'.");

            return Task.FromResult(new StateflowsLockHandle(id, scope, new AsyncDisposableHandle(@event)) as IStateflowsLockHandle);
        }
    }
}
