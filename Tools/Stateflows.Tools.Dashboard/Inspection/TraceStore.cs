using Stateflows.Common;
using Microsoft.Extensions.Logging;
using System.Text;

namespace Stateflows.Tools.Dashboard.Inspection;

/// <summary>A trace observation with optional obfuscated execution input.</summary>
public sealed record TraceEntry(
    Guid TraceId, string Tenant, DateTimeOffset Timestamp, string Kind,
    Guid? AttemptId = null, BehaviorId? Behavior = null, int? Version = null,
    string? Name = null, string? ElementId = null, string? Outcome = null,
    Guid? DeliveryId = null, BehaviorId? Sender = null, string? Actor = null, Guid? EntryId = null,
    Guid? SpanId = null, Guid? ParentSpanId = null, double? DurationMilliseconds = null,
    TraceEventData? Data = null, BehaviorId? OwnerId = null, BehaviorId? ParentId = null);

/// <summary>A snapshot and change notification for a trace store.</summary>
public sealed record TraceStoreSnapshot(IReadOnlyList<TraceEntry> Entries, long Evicted, Task Changed);

/// <summary>Storage boundary for dashboard traces. Implementations must be thread-safe.</summary>
public interface IDashboardTraceStore
{
    void Append(TraceEntry entry);
    TraceStoreSnapshot Snapshot();
    void Clear();
}

internal sealed class MemoryTraceStore(InspectionOptions options) : IDashboardTraceStore
{
    private readonly object sync = new();
    private readonly Queue<TraceEntry> entries = new();
    private long evicted;
    private long dataBytes;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Append(TraceEntry entry)
    {
        lock (sync)
        {
            if (!Fits(entry)) evicted++;
            else
            {
                entries.Enqueue(entry);
                dataBytes += DataSize(entry);
            }
            while (entries.Count > options.TraceEntryLimit || dataBytes > 64 * 1024 * 1024)
            {
                dataBytes -= DataSize(entries.Dequeue());
                evicted++;
            }
            var previous = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    public TraceStoreSnapshot Snapshot()
    {
        lock (sync) return new(entries.ToArray(), evicted, changed.Task);
    }

    public void Clear()
    {
        lock (sync)
        {
            entries.Clear();
            evicted = 0;
            dataBytes = 0;
            var previous = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    private static long DataSize(TraceEntry entry)
        => (entry.Data?.Event is { } payload ? Encoding.UTF8.GetByteCount(payload.GetRawText()) : 0L)
            + (entry.Data?.Headers is { } headers ? Encoding.UTF8.GetByteCount(headers.GetRawText()) : 0L);

    private static bool Fits(TraceEntry entry)
        => entry.Tenant is { Length: > 0 and <= 256 } && entry.Kind is { Length: > 0 and <= 64 }
            && (entry.Name?.Length ?? 0) <= 256 && (entry.ElementId?.Length ?? 0) <= 2048
            && (entry.Outcome?.Length ?? 0) <= 128 && (entry.Actor?.Length ?? 0) <= 128
            && FitsBehavior(entry.Behavior) && FitsBehavior(entry.Sender) && FitsBehavior(entry.OwnerId) && FitsBehavior(entry.ParentId)
            && DataSize(entry) <= TraceEventCapture.ByteLimit;

    private static bool FitsBehavior(BehaviorId? id)
        => id is null || id.Value.Type is { Length: > 0 and <= 128 }
            && id.Value.Name is { Length: > 0 and <= 1024 } && id.Value.Instance is { Length: <= 1024 };
}

internal sealed class TraceCollection(IDashboardTraceStore store, InspectionOptions options, ILogger<TraceCollection> logger)
{
    private readonly object sync = new();
    private readonly Dictionary<Guid, TraceEntry> activeAttempts = [];
    private bool enabled;
    private long epoch;
    private long failures;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public (bool Enabled, long Epoch, long Failures, Task Changed) State { get { lock (sync) return (enabled, epoch, failures, changed.Task); } }
    public void Clear()
    {
        lock (sync)
        {
            store.Clear();
            activeAttempts.Clear();
            epoch++;
            failures = 0;
            var previous = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }
    public void SetEnabled(bool value)
    {
        lock (sync)
        {
            if (enabled == value) return;
            if (!value)
            {
                foreach (var start in activeAttempts.Values)
                    Append(start with { Timestamp = DateTimeOffset.UtcNow, Kind = "execution.interrupted", Outcome = "Collection paused", EntryId = null });
                activeAttempts.Clear();
            }
            enabled = value;
            epoch++;
            var previous = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    public bool Append(TraceEntry entry, long? expectedEpoch = null)
    {
        lock (sync)
        {
            if (!enabled || expectedEpoch.HasValue && expectedEpoch != epoch) return false;
            try
            {
                entry = entry with { EntryId = entry.EntryId ?? Guid.NewGuid() };
                store.Append(entry);
                if (entry.AttemptId is { } id)
                {
                    if (entry.Kind == "execution.start" && activeAttempts.Count < options.TraceEntryLimit)
                        activeAttempts[id] = entry with { Data = null };
                    else if (entry.Kind == "execution.end")
                        activeAttempts.Remove(id);
                }
                return true;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                failures++;
                logger.LogError(error, "Dashboard trace metadata could not be stored; the trace may be incomplete.");
                var previous = changed;
                changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                previous.TrySetResult();
                return false;
            }
        }
    }
}
