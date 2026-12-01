using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Core.Tests;

/// <summary>Review findings: launch policy, lease recheck after the gate, drag cleanup, desktop-px staleness, journal, receipts.</summary>
public sealed class ReviewFixTests : IAsyncDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private readonly TempDir _dir = new();
    private readonly FakeClock _clock = new();
    private readonly FakeBackend _backend = new();
    private readonly Broker _broker;

    public ReviewFixTests() => _broker = new Broker(_backend.AsSet(), new BrokerOptions(_dir.Path, "machine-1"), _clock);

    public async ValueTask DisposeAsync()
    {
        _backend.BlockClick?.TrySetResult();
        _backend.BlockDragBegin?.TrySetResult();
        await _broker.DisposeAsync();
        _dir.Dispose();
    }

    private Task<JsonObject> Call(string op, JsonObject args, string conn = "c1", CancellationToken ct = default) =>
        _broker.HandleAsync(conn, op, args, ct);

    private async Task<JsonNode> Ok(string op, JsonObject args, string conn = "c1")
    {
        var r = await Call(op, args, conn);
        Assert.True((bool?)r["ok"], r.ToJsonString());
        return r["result"]!;
    }

    private static void AssertCode(string code, JsonObject r)
    {
        Assert.False((bool?)r["ok"], r.ToJsonString());
        Assert.Equal(code, (string?)r["error"]!["code"]);
    }

    private async Task<(string Session, string Lease)> Start(JsonObject? spec = null, string conn = "c1")
    {
        var s = (string)(await Ok("session_start", spec ?? []))["sessionId"]!;
        var l = (string)(await Ok("lease_acquire", new JsonObject { ["sessionId"] = s, ["agentId"] = "a" }, conn))["leaseId"]!;
        return (s, l);
    }

    private static JsonObject Click(string s, string lease) => new() { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["x"] = 1, ["y"] = 1 };

    private int Clicks => _backend.Calls.Count(c => c.StartsWith("click:", StringComparison.Ordinal));

    private static async Task Until(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Wait;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "condition not reached");
            await Task.Delay(10);
        }
    }

    // Finding 1: allowlist
    [Fact]
    public async Task Allowed_apps_must_be_fully_qualified()
    {
        AssertCode(ErrorCodes.InvalidArgument, await Call("session_start", new JsonObject { ["allowedApps"] = new JsonArray("notepad.exe") }));
        AssertCode(ErrorCodes.InvalidArgument, await Call("session_start", new JsonObject { ["allowedApps"] = new JsonArray(@"apps\ok.exe") }));
    }

    [Fact]
    public async Task App_launch_needs_a_fully_qualified_path_and_launches_the_canonical_one()
    {
        var (s, lease) = await Start(new JsonObject { ["allowedApps"] = new JsonArray(@"C:\apps\ok.exe") });
        JsonObject Launch(string path) => new() { ["sessionId"] = s, ["leaseId"] = lease, ["path"] = path, ["waitForWindowMs"] = 0 };
        AssertCode(ErrorCodes.InvalidArgument, await Call("app_launch", Launch("ok.exe")));
        AssertCode(ErrorCodes.InvalidArgument, await Call("app_launch", Launch(@"apps\ok.exe")));
        AssertCode(ErrorCodes.AppNotAllowed, await Call("app_launch", Launch(@"C:\other\ok.exe")));
        Assert.DoesNotContain(_backend.Calls, c => c.StartsWith("launch:", StringComparison.Ordinal));
        await Ok("app_launch", Launch(@"C:\apps\sub\..\ok.exe"));
        Assert.Contains(@"launch:C:\apps\ok.exe", _backend.Calls);
    }

    // Finding 10: journal keeps only the file name unless logText
    [Fact]
    public async Task Journal_stores_launch_file_name_only_by_default()
    {
        var (s, lease) = await Start(new JsonObject { ["allowedApps"] = new JsonArray(@"C:\private\folder\ok.exe") });
        await Ok("app_launch", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["path"] = @"C:\private\folder\ok.exe", ["waitForWindowMs"] = 0 });
        var journal = await File.ReadAllTextAsync(Path.Combine(_dir.Path, "journal", ActionJournal.FileName));
        Assert.Contains("ok.exe", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("private", journal, StringComparison.Ordinal);
    }

    // Finding 3: lease rechecked after the gate; lease end interrupts the holder's actions
    [Fact]
    public async Task Queued_action_of_an_ended_lease_never_reaches_input()
    {
        var (s, leaseA) = await Start(new JsonObject { ["ttlSeconds"] = 30, ["idleSeconds"] = 15 });
        _backend.AddWindow(s, 11, "Main");
        _backend.BlockClick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Call("click", Click(s, leaseA));
        await Until(() => Clicks == 1);
        var second = Call("click", Click(s, leaseA)); // queued behind the gate
        await Task.Delay(50);

        _clock.Advance(31); // hard ttl
        await _broker.SweepAsync();
        var leaseB = (string)(await Ok("lease_acquire", new JsonObject { ["sessionId"] = s, ["agentId"] = "b" }, "c2"))["leaseId"]!;

        AssertCode(ErrorCodes.LeaseExpired, await first.WaitAsync(Wait));
        AssertCode(ErrorCodes.LeaseExpired, await second.WaitAsync(Wait));
        Assert.Equal(1, Clicks);

        _backend.BlockClick = null;
        await Ok("click", Click(s, leaseB), "c2");
        Assert.Equal(2, Clicks);
    }

    [Fact]
    public async Task Long_action_does_not_idle_expire_its_own_lease()
    {
        var (s, lease) = await Start(new JsonObject { ["idleSeconds"] = 15 });
        _backend.AddWindow(s, 11, "Main");
        _backend.BlockClick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Call("click", Click(s, lease));
        await Until(() => Clicks == 1);
        _clock.Advance(20);
        await _broker.SweepAsync();
        Assert.NotNull(_broker.Leases.Current(s));
        _backend.BlockClick.SetResult();
        var r = await first.WaitAsync(Wait);
        Assert.True((bool?)r["ok"], r.ToJsonString());
        _clock.Advance(10);
        await Ok("click", Click(s, lease)); // idle counts from the end of the action
    }

    // Finding 4: drag cleanup
    [Fact]
    public async Task Drag_cancelled_during_begin_releases_held_input()
    {
        var (s, lease) = await Start();
        _backend.AddWindow(s, 11, "Main");
        _backend.BlockDragBegin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var drag = Call("drag", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["x1"] = 0, ["y1"] = 0, ["x2"] = 50, ["y2"] = 0 }, ct: cts.Token);
        await Task.Delay(50);
        await cts.CancelAsync();
        _backend.BlockDragBegin.SetResult(); // begin completes on the "session thread" after the caller gave up
        var r = await drag.WaitAsync(Wait);
        AssertCode(ErrorCodes.Cancelled, r);
        Assert.False(_backend.ButtonHeld);
        Assert.False(_backend.KeyStateAttached);
    }

    [Fact]
    public async Task Drag_window_destroyed_midway_releases_held_input()
    {
        var (s, lease) = await Start();
        _backend.AddWindow(s, 11, "Main");
        _backend.DragWindowDestroyed = true;
        var r = await Call("drag", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["x1"] = 0, ["y1"] = 0, ["x2"] = 50, ["y2"] = 0 });
        AssertCode(ErrorCodes.WindowGone, r);
        Assert.False(_backend.ButtonHeld);
        Assert.False(_backend.KeyStateAttached);
        Assert.Contains("releaseAll:" + s, _backend.Calls);
    }

    // Finding 5: desktop-px observations are stale when the window layout changed
    [Fact]
    public async Task Desktop_observation_is_stale_when_windows_change()
    {
        var (s, lease) = await Start(new JsonObject { ["idleSeconds"] = 120 });
        var w = _backend.AddWindow(s, 11, "Main");
        var obs = await Ok("observe", new JsonObject { ["sessionId"] = s, ["includeImage"] = false });
        var args = new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["observationId"] = (string)obs["observation"]!["observationId"]!, ["x"] = 10, ["y"] = 10 };
        await Ok("click", args);

        _backend.Windows[s][0] = w with { Bounds = new PixelRect(5, 0, 200, 100) };
        var moved = await Call("click", args);
        AssertCode(ErrorCodes.StaleObservation, moved);
        Assert.Equal("windows_changed", (string?)moved["error"]!["details"]!["reason"]);

        _backend.Windows[s][0] = w;
        _backend.Windows[s].Insert(0, w with { Hwnd = 12 }); // a new window on top at the same place
        AssertCode(ErrorCodes.StaleObservation, await Call("click", args));
    }

    // Finding 11: launchers
    [Fact]
    public async Task App_launch_returns_a_window_opened_by_another_job_process()
    {
        var (s, lease) = await Start(new JsonObject { ["allowedApps"] = new JsonArray(@"C:\apps\launcher.exe") });
        _backend.AddWindow(s, 5, "Already open", pid: 300);
        _backend.OnLaunch = h => _backend.AddWindow(h.SessionId, 21, "Real app", pid: 200);
        var r = await Ok("app_launch", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["path"] = @"C:\apps\launcher.exe", ["waitForWindowMs"] = 1000 });
        Assert.Equal(100, (int?)r["pid"]);
        Assert.Equal(21, (long?)r["window"]!["hwnd"]);
        Assert.Equal(200, (int?)r["windowPid"]);
    }

    // Finding 12: every input op documents where its receipt is
    [Fact]
    public void Input_op_descriptions_name_the_receipt_fields()
    {
        foreach (var name in (string[])["click", "double_click", "scroll", "type_text", "key", "drag", "invoke", "set_text"])
        {
            var d = _broker.Operations.Get(name)!.Description;
            foreach (var field in (string[])["receipt", "route", "target", "dispatched", "observed", "unverified"])
            {
                Assert.Contains(field, d, StringComparison.Ordinal);
            }
        }
    }
}
