using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stateflows.Common.Lock
{
    /// <summary>Serializes local lock contenders before they acquire an external lock.</summary>
    public sealed class LocalLockGate
    {
        private readonly Dictionary<(string TenantId, string Key), Entry> entries = new();

        /// <summary>Waits for an exclusive lease for the tenant and lock key.</summary>
        /// <param name="key">The tenant and lock identity.</param>
        /// <param name="timeout">The maximum time to wait.</param>
        /// <returns>A lease that releases the local gate.</returns>
        public async Task<IDisposable> AcquireAsync((string TenantId, string Key) key, TimeSpan timeout)
        {
            Entry entry;
            lock (entries)
            {
                if (!entries.TryGetValue(key, out entry!))
                {
                    entry = new Entry();
                    entries.Add(key, entry);
                }

                entry.References++;
            }

            try
            {
                if (!await entry.Semaphore.WaitAsync(timeout).ConfigureAwait(false))
                {
                    throw new TimeoutException($"Timed out waiting for the local behavior lock '{key.Key}'.");
                }
            }
            catch
            {
                ReleaseReference(key, entry, false);
                throw;
            }

            return new Lease(this, key, entry);
        }

        private void ReleaseReference((string TenantId, string Key) key, Entry entry, bool acquired)
        {
            lock (entries)
            {
                if (acquired)
                {
                    entry.Semaphore.Release();
                }

                // References include both holders and waiters, preventing removal during a handoff.
                if (--entry.References == 0)
                {
                    entries.Remove(key);
                    entry.Semaphore.Dispose();
                }
            }
        }

        private sealed class Entry
        {
            public readonly SemaphoreSlim Semaphore = new(1, 1);
            public int References;
        }

        private sealed class Lease(LocalLockGate owner, (string TenantId, string Key) key, Entry entry) : IDisposable
        {
            private LocalLockGate? owner = owner;

            public void Dispose()
                => Interlocked.Exchange(ref owner, null)?.ReleaseReference(key, entry, true);
        }
    }
}
