namespace Backdesk.Core;

/// <summary>
/// One input lease per session. Input requires the holder's leaseId on the holder's connection.
/// Ends on release, idle timeout, hard ttl, connection drop or session stop; ReleaseAll always runs first.
/// </summary>
public sealed class LeaseManager
{
    private readonly IClock _clock;
    private readonly Func<string, Task> _releaseAll;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _bySession = [];
    private readonly Dictionary<string, string> _ended = []; // leaseId -> reason

    public LeaseManager(IClock clock, Func<string, Task> releaseAll)
    {
        _clock = clock;
        _releaseAll = releaseAll;
    }

    /// <summary>Raised after a lease ended, with the reason (released, idle, ttl, connection_closed, session_stopped, handoff).</summary>
    public event Action<Lease, string>? LeaseEnded;

    public async Task<Lease> AcquireAsync(string sessionId, string agentId, string connectionId, int idleSeconds, int ttlSeconds)
    {
        await SweepAsync();
        lock (_gate)
        {
            if (_bySession.TryGetValue(sessionId, out var held))
            {
                throw new BackdeskException(ErrorCodes.LeaseHeldByOther, $"Session {sessionId} is leased by agent {held.Lease.AgentId}.");
            }

            var now = _clock.UtcNow;
            var lease = new Lease("lease_" + Guid.NewGuid().ToString("N")[..16], agentId, sessionId, now, now, now)
            {
                ConnectionId = connectionId,
            };
            var entry = new Entry(lease, idleSeconds, ttlSeconds);
            entry.Lease = lease with { ExpiresAt = entry.ExpiresAt(now) };
            _bySession[sessionId] = entry;
            return entry.Lease;
        }
    }

    /// <summary>Validates that this connection holds this lease; expired leases are ended first.</summary>
    public async Task<Lease> RequireAsync(string sessionId, string? leaseId, string connectionId)
    {
        await SweepAsync();
        lock (_gate)
        {
            if (string.IsNullOrEmpty(leaseId))
            {
                throw new BackdeskException(ErrorCodes.LeaseRequired, "This operation needs a leaseId from lease_acquire.");
            }

            if (_ended.TryGetValue(leaseId, out var reason))
            {
                throw new BackdeskException(ErrorCodes.LeaseExpired, $"Lease {leaseId} ended ({reason}). Acquire a new one.");
            }

            if (!_bySession.TryGetValue(sessionId, out var entry))
            {
                throw new BackdeskException(ErrorCodes.LeaseRequired, $"Session {sessionId} has no lease. Call lease_acquire.");
            }

            if (entry.Lease.LeaseId != leaseId || entry.Lease.ConnectionId != connectionId)
            {
                throw new BackdeskException(ErrorCodes.LeaseHeldByOther, $"Session {sessionId} is leased by another holder or connection.");
            }

            return entry.Lease;
        }
    }

    /// <summary>Records input activity; extends the idle window up to the hard ttl.</summary>
    public void Touch(string sessionId)
    {
        lock (_gate)
        {
            if (_bySession.TryGetValue(sessionId, out var e))
            {
                var now = _clock.UtcNow;
                e.Lease = e.Lease with { LastInputAt = now, ExpiresAt = e.ExpiresAt(now) };
            }
        }
    }

    /// <summary>
    /// Marks an action of this lease as running: idle expiry is not counted while it runs (a long drag must not end its
    /// own lease), the hard ttl still is. Clearing it records input activity.
    /// </summary>
    public void SetBusy(string sessionId, string leaseId, bool busy)
    {
        lock (_gate)
        {
            if (_bySession.TryGetValue(sessionId, out var e) && e.Lease.LeaseId == leaseId)
            {
                e.Busy = busy;
                var now = _clock.UtcNow;
                e.Lease = e.Lease with { LastInputAt = now, ExpiresAt = e.ExpiresAt(now) };
            }
        }
    }

    public Lease? Current(string sessionId)
    {
        lock (_gate)
        {
            return _bySession.TryGetValue(sessionId, out var e) && !e.Expired(_clock.UtcNow) ? e.Lease : null;
        }
    }

    public async Task ReleaseAsync(string sessionId, string leaseId, string connectionId)
    {
        await RequireAsync(sessionId, leaseId, connectionId);
        await EndAsync(sessionId, "released");
    }

    public async Task<int> ReleaseConnectionAsync(string connectionId)
    {
        List<string> sessions;
        lock (_gate)
        {
            sessions = [.. _bySession.Where(p => p.Value.Lease.ConnectionId == connectionId).Select(p => p.Key)];
        }

        foreach (var s in sessions)
        {
            await EndAsync(s, "connection_closed");
        }

        return sessions.Count;
    }

    public Task DropSessionAsync(string sessionId) => EndAsync(sessionId, "session_stopped");

    /// <summary>Ends the session's lease for a reason such as "handoff" (ReleaseAll first).</summary>
    public Task EndSessionLeaseAsync(string sessionId, string reason) => EndAsync(sessionId, reason);

    /// <summary>Ends leases past idle or ttl. Called on every lease check and by the daemon timer.</summary>
    public async Task SweepAsync()
    {
        List<(string Session, string Reason)> due;
        lock (_gate)
        {
            var now = _clock.UtcNow;
            due = [.. _bySession.Where(p => p.Value.Expired(now)).Select(p => (p.Key, p.Value.ExpiryReason(now)))];
        }

        foreach (var (s, reason) in due)
        {
            await EndAsync(s, reason);
        }
    }

    private async Task EndAsync(string sessionId, string reason)
    {
        Lease lease;
        lock (_gate)
        {
            if (!_bySession.TryGetValue(sessionId, out var e))
            {
                return;
            }

            lease = e.Lease;
        }

        try
        {
            await _releaseAll(sessionId);
        }
#pragma warning disable CA1031 // the lease must end even when the backend cannot release input
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        lock (_gate)
        {
            if (_bySession.TryGetValue(sessionId, out var e) && e.Lease.LeaseId == lease.LeaseId)
            {
                _bySession.Remove(sessionId);
                _ended[lease.LeaseId] = reason;
            }
        }

        LeaseEnded?.Invoke(lease, reason);
    }

    private sealed class Entry(Lease lease, int idleSeconds, int ttlSeconds)
    {
        public Lease Lease { get; set; } = lease;

        /// <summary>An action is running: only the hard ttl can end the lease.</summary>
        public bool Busy { get; set; }

        public bool Expired(DateTimeOffset now) =>
            Busy ? Lease.AcquiredAt.AddSeconds(ttlSeconds) <= now : Lease.ExpiresAt <= now;

        public DateTimeOffset ExpiresAt(DateTimeOffset lastInput)
        {
            var idle = lastInput.AddSeconds(idleSeconds);
            var ttl = Lease.AcquiredAt.AddSeconds(ttlSeconds);
            return idle < ttl ? idle : ttl;
        }

        public string ExpiryReason(DateTimeOffset now) => Lease.AcquiredAt.AddSeconds(ttlSeconds) <= now ? "ttl" : "idle";
    }
}
