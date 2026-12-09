using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stateflows.Common.Context;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;

namespace Stateflows.Common.Engine
{
    internal sealed class ContextExecution
    {
        private static readonly AsyncLocal<ContextExecution?> current = new();
        private readonly List<Func<Task>> afterCommit = [];
        public StateflowsContext Context { get; set; }
        public bool Persist { get; set; } = true;

        private ContextExecution(StateflowsContext context)
        {
            Context = context;
        }

        internal static void AfterCommit(Func<Task> action)
        {
            var execution = current.Value ?? throw new InvalidOperationException("No behavior execution is available for a post-commit operation.");
            lock (execution.afterCommit)
                execution.afterCommit.Add(action);
        }

        public static async Task<EventStatus> RunAsync(
            IStateflowsStorage storage,
            BehaviorId id,
            List<Exception> exceptions,
            Func<ContextExecution, Task<EventStatus>> executeAsync,
            bool streamed = false,
            bool deduplicate = true)
        {
            var exceptionCount = exceptions.Count;
            ContextExecution? execution = null;
            var previousExecution = current.Value;
            using var pendingTasks = new PendingTasksScope();
            using var publications = PublicationScope.IsRuntimeOwned ? null : new PublicationScope();
            try
            {
                var stored = await storage.HydrateAsync(id);
                var legacy = LegacyExecutionScope.Current;
                var useReceipts = legacy != null && legacy.Id == id && deduplicate && legacy.CanDeduplicate;
                if (useReceipts && stored.EventReceipts.TryGetValue(legacy!.Event.Id, out var expiresAt) &&
                    expiresAt > DateTime.UtcNow)
                    return EventStatus.Duplicated;

                // Runtime-backed storage can return its committed object, not a detached copy.
                var working = StateflowsJsonConverter.Clone(stored);
                working.Stored = stored.Stored && !stored.ReceiptOnly;
                working.Deleted = stored.Deleted;
                execution = new ContextExecution(working);
                current.Value = execution;
                var result = await executeAsync(execution);

                await pendingTasks.Tasks.DrainAsync();
                pendingTasks.Tasks.ThrowIfFailed();

                if (publications != null)
                    await publications.WaitForImmediateAsync();

                if (legacy != null && legacy.Id == id)
                {
                    legacy.LockLost.ThrowIfCancellationRequested();
                    legacy.AfterExecute();
                    legacy.LockLost.ThrowIfCancellationRequested();
                }

                var failed = result == EventStatus.Failed ||
                    exceptions.Count != exceptionCount ||
                    !execution.Context.ExecutionExceptions.IsEmpty;

                if (failed)
                {
                    if (streamed)
                    {
                        execution.Context.LastExecutedAt = DateTime.Now;
                        await storage.DehydrateAsync(execution.Context);
                    }
                    return EventStatus.Failed;
                }

                var recordReceipt = useReceipts && result is EventStatus.Initialized or EventStatus.Deferred or EventStatus.Consumed
                    or EventStatus.Forwarded or EventStatus.NotConsumed or EventStatus.Invalid;
                if (legacy != null && legacy.Id == id && deduplicate &&
                    (recordReceipt || (execution.Persist && result != EventStatus.Undelivered)))
                {
                    var now = DateTime.UtcNow;
                    foreach (var receipt in stored.EventReceipts.Where(receipt => receipt.Value > now))
                        execution.Context.EventReceipts.TryAdd(receipt.Key, receipt.Value);
                    foreach (var receiptId in execution.Context.EventReceipts.Where(receipt => receipt.Value <= now)
                        .Select(receipt => receipt.Key).ToArray())
                        execution.Context.EventReceipts.Remove(receiptId);
                    if (recordReceipt)
                    {
                        execution.Context.EventReceipts[legacy.Event.Id] = legacy.Event.TimeToLive > 0
                            ? legacy.Event.SentAt.ToUniversalTime().AddSeconds(legacy.Event.TimeToLive)
                            : now.AddHours(1);
                        execution.Persist = true;
                    }
                    if (execution.Context.Deleted && execution.Context.EventReceipts.Count != 0)
                        execution.Context = new StateflowsContext(id) { EventReceipts = execution.Context.EventReceipts, ReceiptOnly = true };
                    else if (execution.Context.Status is BehaviorStatus.Initialized or BehaviorStatus.Finalized)
                        execution.Context.ReceiptOnly = false;
                }

                if (execution.Persist && result != EventStatus.Undelivered)
                {
                    execution.Context.LastExecutedAt = DateTime.Now;
                    await storage.DehydrateAsync(execution.Context);
                }

                if (result != EventStatus.Undelivered)
                {
                    Func<Task>[] callbacks;
                    lock (execution.afterCommit)
                        callbacks = execution.afterCommit.ToArray();
                    foreach (var callback in callbacks)
                        await callback();
                }

                return result;
            }
            catch (Exception exception)
            {
                exceptions.Add(exception);
                if (streamed && execution != null)
                {
                    try
                    {
                        execution.Context.LastExecutedAt = DateTime.Now;
                        await storage.DehydrateAsync(execution.Context);
                    }
                    catch (Exception persistenceException)
                    {
                        exceptions.Add(persistenceException);
                    }
                }
                return EventStatus.Failed;
            }
            finally
            {
                current.Value = previousExecution;
                await pendingTasks.Tasks.DrainAsync();
                foreach (var exception in pendingTasks.Tasks.Exceptions)
                {
                    if (!exceptions.Any(existing => ReferenceEquals(existing, exception)))
                        exceptions.Add(exception);
                }
                if (publications != null)
                {
                    try
                    {
                        await publications.WaitForImmediateAsync();
                    }
                    catch (Exception exception)
                    {
                        if (!exceptions.Any(existing => ReferenceEquals(existing, exception)))
                            exceptions.Add(exception);
                    }
                }
                if (execution != null)
                {
                    foreach (var exception in execution.Context.ExecutionExceptions)
                    {
                        if (!exceptions.Any(existing => ReferenceEquals(existing, exception)))
                        {
                            exceptions.Add(exception);
                        }
                    }
                }
            }
        }
    }
}
