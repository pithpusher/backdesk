using Backdesk.Core;

namespace Backdesk.Core.Tests;

public sealed class LeaseManagerTests
{
    private readonly FakeClock _clock = new();
    private readonly List<string> _events = [];
    private readonly LeaseManager _leases;

    public LeaseManagerTests()
    {
        _leases = new LeaseManager(_clock, s =>
        {
            _events.Add("releaseAll:" + s);
            return Task.CompletedTask;
        });
        _leases.LeaseEnded += (lease, reason) => _events.Add("ended:" + lease.LeaseId + ":" + reason);
    }

    [Fact]
    public async Task One_lease_per_session()
    {
        var a = await _leases.AcquireAsync("s1", "agentA", "c1", 15, 300);
        Assert.Equal("s1", a.SessionId);
        await Assertions.ThrowsCode(ErrorCodes.LeaseHeldByOther, () => _leases.AcquireAsync("s1", "agentB", "c2", 15, 300));
        var other = await _leases.AcquireAsync("s2", "agentB", "c2", 15, 300);
        Assert.NotEqual(a.LeaseId, other.LeaseId);
    }

    [Fact]
    public async Task Require_checks_holder_and_connection()
    {
        var a = await _leases.AcquireAsync("s1", "agentA", "c1", 15, 300);
        Assert.Equal(a.LeaseId, (await _leases.RequireAsync("s1", a.LeaseId, "c1")).LeaseId);
        await Assertions.ThrowsCode(ErrorCodes.LeaseRequired, () => _leases.RequireAsync("s1", null, "c1"));
        await Assertions.ThrowsCode(ErrorCodes.LeaseHeldByOther, () => _leases.RequireAsync("s1", a.LeaseId, "c2"));
        await Assertions.ThrowsCode(ErrorCodes.LeaseHeldByOther, () => _leases.RequireAsync("s1", "bogus", "c1"));
        await Assertions.ThrowsCode(ErrorCodes.LeaseRequired, () => _leases.RequireAsync("s9", "bogus", "c1"));
    }

    [Fact]
    public async Task Idle_release_after_no_input()
    {
        var a = await _leases.AcquireAsync("s1", "agentA", "c1", 15, 300);
        _clock.Advance(10);
        _leases.Touch("s1");
        _clock.Advance(10);
        await _leases.RequireAsync("s1", a.LeaseId, "c1");
        _clock.Advance(16);
        await _leases.SweepAsync();
        Assert.Null(_leases.Current("s1"));
        Assert.Equal(["releaseAll:s1", "ended:" + a.LeaseId + ":idle"], _events);
        await Assertions.ThrowsCode(ErrorCodes.LeaseExpired, () => _leases.RequireAsync("s1", a.LeaseId, "c1"));
    }

    [Fact]
    public async Task Hard_ttl_even_with_input()
    {
        var a = await _leases.AcquireAsync("s1", "agentA", "c1", 15, 30);
        for (var i = 0; i < 4; i++)
        {
            _clock.Advance(10);
            _leases.Touch("s1");
        }

        await Assertions.ThrowsCode(ErrorCodes.LeaseExpired, () => _leases.RequireAsync("s1", a.LeaseId, "c1"));
        Assert.Equal("releaseAll:s1", _events[0]);
        Assert.Contains(_events, e => e.EndsWith(":ttl", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Expires_at_is_min_of_idle_and_ttl()
    {
        var a = await _leases.AcquireAsync("s1", "agentA", "c1", 15, 20);
        Assert.Equal(_clock.UtcNow.AddSeconds(15), a.ExpiresAt);
        _clock.Advance(10);
        _leases.Touch("s1");
        Assert.Equal(a.AcquiredAt.AddSeconds(20), _leases.Current("s1")!.ExpiresAt);
    }

    [Fact]
    public async Task Release_calls_release_all_first()
    {
        var a = await _leases.AcquireAsync("s1", "agentA", "c1", 15, 300);
        await Assertions.ThrowsCode(ErrorCodes.LeaseHeldByOther, () => _leases.ReleaseAsync("s1", a.LeaseId, "c2"));
        await _leases.ReleaseAsync("s1", a.LeaseId, "c1");
        Assert.Equal(["releaseAll:s1", "ended:" + a.LeaseId + ":released"], _events);
        Assert.Null(_leases.Current("s1"));
        var b = await _leases.AcquireAsync("s1", "agentB", "c2", 15, 300);
        Assert.Equal("agentB", b.AgentId);
    }

    [Fact]
    public async Task Connection_drop_releases_only_its_leases()
    {
        await _leases.AcquireAsync("s1", "agentA", "c1", 15, 300);
        await _leases.AcquireAsync("s2", "agentA", "c1", 15, 300);
        var keep = await _leases.AcquireAsync("s3", "agentB", "c2", 15, 300);
        var n = await _leases.ReleaseConnectionAsync("c1");
        Assert.Equal(2, n);
        Assert.Null(_leases.Current("s1"));
        Assert.Null(_leases.Current("s2"));
        Assert.Equal(keep.LeaseId, _leases.Current("s3")!.LeaseId);
        Assert.Equal(2, _events.Count(e => e.StartsWith("releaseAll", StringComparison.Ordinal)));
        Assert.Contains(_events, e => e.EndsWith(":connection_closed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Release_all_failure_still_ends_lease()
    {
        var leases = new LeaseManager(_clock, _ => throw new InvalidOperationException("boom"));
        var a = await leases.AcquireAsync("s1", "agentA", "c1", 15, 300);
        await leases.ReleaseAsync("s1", a.LeaseId, "c1");
        Assert.Null(leases.Current("s1"));
    }

    [Fact]
    public async Task Drop_session_ends_lease()
    {
        await _leases.AcquireAsync("s1", "agentA", "c1", 15, 300);
        await _leases.DropSessionAsync("s1");
        Assert.Null(_leases.Current("s1"));
    }
}
