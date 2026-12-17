using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Stateflows.Tools.Dashboard.Inspection;

internal sealed class LiveDebugger(IHostApplicationLifetime lifetime, ILogger<LiveDebugger> logger)
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PauseLimit = TimeSpan.FromSeconds(8);
    private readonly object sync = new();
    private readonly Dictionary<Guid, Session> sessions = [];

    private sealed class Session(string tenant, string owner, Breakpoint target, bool values)
    {
        internal readonly string Tenant = tenant, Owner = owner;
        internal readonly InspectionScope Scope = target.Scope;
        internal readonly HashSet<Target> Breakpoints = [new(target.Operation, target.ElementId)];
        internal readonly bool Values = values;
        internal DateTimeOffset Expires = DateTimeOffset.UtcNow + Lease;
        internal string Status = "armed";
        internal string? Reason;
        internal Guid? StepAttempt;
        internal Guid? ContinueAttempt;
        internal readonly HashSet<Guid> TimedOutAttempts = [];
        internal Ticket? Ticket;
        internal Pause? Pause;
        internal TaskCompletionSource Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Publish()
        {
            var previous = Changed;
            Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    private sealed record Ticket(Guid Id, DateTimeOffset Expires, DebugOperation Operation)
    {
        internal TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void Prune()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (id, session) in sessions.Where(pair => pair.Value.Expires <= now).ToArray())
        {
            sessions.Remove(id);
            session.Ticket?.Gate.TrySetResult();
            session.Publish();
            logger.LogInformation("Inspection debugger {SessionId} expired", id);
        }
    }

    internal bool Interested(string tenant, BehaviorId id)
    {
        lock (sync)
        {
            Prune();
            return sessions.Values.Any(s => s.Tenant == tenant && s.Scope.ToId() == id &&
                (s.Status is "resuming" or "stepping" || s.Status == "armed" && s.Breakpoints.Count > 0));
        }
    }

    internal bool IsPaused(string tenant, BehaviorId id)
    {
        lock (sync)
        {
            Prune();
            return sessions.Values.Any(s => s.Tenant == tenant && s.Scope.ToId() == id && s.Ticket is not null);
        }
    }

    internal Guid? Attach(string tenant, string owner, Breakpoint target, bool values)
    {
        lock (sync)
        {
            Prune();
            if (sessions.Count >= 16 || sessions.Values.Any(s => s.Tenant == tenant &&
                s.Scope.ToId() == target.Scope.ToId())) return null;
            var id = Guid.NewGuid();
            sessions.Add(id, new(tenant, owner, target, values));
            logger.LogInformation("Inspection debugger {SessionId} armed by {Subject}", id, owner);
            return id;
        }
    }

    private Session? Find(Guid id, string tenant, string owner) =>
        sessions.TryGetValue(id, out var session) && session.Tenant == tenant && session.Owner == owner ? session : null;

    internal InspectionScope? Scope(Guid id, string tenant, string owner)
    {
        lock (sync) { Prune(); return Find(id, tenant, owner)?.Scope; }
    }

    internal LiveView? Read(Guid id, string tenant, string owner, bool values)
        => Observe(id, tenant, owner, values)?.View;

    internal (LiveView View, Task Changed)? Observe(Guid id, string tenant, string owner, bool values)
    {
        lock (sync)
        {
            Prune();
            if (Find(id, tenant, owner) is not { } session) return null;
            var pause = session.Pause;
            if (pause is not null && !values) pause = pause with { Values = [] };
            return (new(id, pause, session.Expires, session.Status, session.Reason, [.. session.Breakpoints]), session.Changed.Task);
        }
    }

    internal bool ChangeBreakpoint(Guid id, string tenant, string owner, Target target, bool enabled)
    {
        lock (sync)
        {
            Prune();
            if (Find(id, tenant, owner) is not { } session) return false;
            if (enabled) session.Breakpoints.Add(target);
            else session.Breakpoints.Remove(target);
            session.Publish();
            return true;
        }
    }

    internal bool Renew(Guid id, string tenant, string owner)
    {
        lock (sync)
        {
            Prune();
            if (Find(id, tenant, owner) is not { } session) return false;
            session.Expires = DateTimeOffset.UtcNow + Lease;
            session.Publish();
            return true;
        }
    }

    internal bool Command(Guid id, string tenant, string owner, string command, Guid? pauseId = null)
    {
        lock (sync)
        {
            Prune();
            if (Find(id, tenant, owner) is not { } session) return false;
            if (command != "detach" && (session.Pause is not { } pause || pause.Id != pauseId ||
                pause.ExpiresAt <= DateTimeOffset.UtcNow)) return false;
            if (command == "detach") sessions.Remove(id);
            session.StepAttempt = command == "step" ? session.Pause!.Operation.AttemptId : null;
            session.ContinueAttempt = command == "continue" ? session.Pause!.Operation.AttemptId : null;
            session.Status = command switch { "step" => "stepping", "continue" => "resuming", _ => "finished" };
            session.Reason = null;
            var ticket = session.Ticket;
            session.Ticket = null;
            session.Pause = null;
            session.Publish();
            ticket?.Gate.TrySetResult();
            logger.LogInformation("Inspection debugger {SessionId}: {Command} by {Subject}", id, command, owner);
            return true;
        }
    }

    internal void EndAttempt(string tenant, InspectionScope scope, Guid attempt,
        string reason = "execution ended before another supported boundary")
    {
        lock (sync)
        {
            Prune();
            foreach (var session in sessions.Values.Where(s => s.Tenant == tenant && s.Scope == scope))
            {
                session.TimedOutAttempts.Remove(attempt);
                if (!(session.Status == "stepping" && session.StepAttempt == attempt ||
                    session.Status == "resuming" && session.ContinueAttempt == attempt)) continue;
                session.Reason ??= session.Status == "resuming" ? "continued" : reason;
                session.Status = "armed";
                session.StepAttempt = null;
                session.ContinueAttempt = null;
                session.Publish();
            }
        }
    }

    internal async Task BoundaryAsync(string tenant, InspectionScope scope, DebugOperation operation,
        Func<Task<ValueSnapshot[]>> snapshot)
    {
        Session? session;
        Ticket ticket;
        lock (sync)
        {
            Prune();
            session = sessions.Values.FirstOrDefault(s => s.Tenant == tenant && s.Scope == scope &&
                ((s.Status is "armed" or "resuming" && !s.TimedOutAttempts.Contains(operation.AttemptId) &&
                    s.Breakpoints.Contains(new(operation.Name, operation.ElementId))) ||
                 (s.Status == "stepping" && s.StepAttempt == operation.AttemptId)));
            if (session is null || lifetime.ApplicationStopping.IsCancellationRequested) return;
            var until = DateTimeOffset.UtcNow + PauseLimit;
            ticket = session.Ticket = new(Guid.NewGuid(), until < session.Expires ? until : session.Expires, operation);
            session.Status = "preparing";
            session.Reason = null;
            session.Publish();
        }

        var reason = "pause expired";
        try
        {
            var values = session.Values ? await snapshot() : [];
            lock (sync)
            {
                if (session.Ticket != ticket || ticket.Gate.Task.IsCompleted) return;
                if (ticket.Expires <= DateTimeOffset.UtcNow) return;
                session.Pause = new(ticket.Id, ticket.Expires, operation, values);
                session.Status = "paused";
                session.Publish();
            }
            var delay = ticket.Expires - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await ticket.Gate.Task.WaitAsync(delay, lifetime.ApplicationStopping);
        }
        catch (TimeoutException) { }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) { reason = "host stopping"; }
        finally
        {
            lock (sync)
            {
                if (session.Ticket == ticket)
                {
                    session.Ticket = null;
                    session.Pause = null;
                    session.StepAttempt = null;
                    session.ContinueAttempt = operation.AttemptId;
                    session.TimedOutAttempts.Add(operation.AttemptId);
                    session.Status = "resuming";
                    session.Reason = reason;
                    session.Publish();
                }
            }
        }
    }
}
