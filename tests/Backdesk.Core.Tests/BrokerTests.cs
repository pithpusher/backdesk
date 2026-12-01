using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Core.Tests;

public sealed class BrokerTests : IAsyncDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeClock _clock = new();
    private readonly FakeBackend _backend = new();
    private readonly Broker _broker;

    public BrokerTests() => _broker = new Broker(_backend.AsSet(), new BrokerOptions(_dir.Path, "machine-1"), _clock);

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync();
        _dir.Dispose();
    }

    private async Task<JsonNode> Ok(string op, JsonObject? args = null, string conn = "c1")
    {
        var r = await _broker.HandleAsync(conn, op, args ?? [], CancellationToken.None);
        Assert.True((bool?)r["ok"], r.ToJsonString());
        return r["result"]!;
    }

    private async Task<JsonObject> Fail(string code, string op, JsonObject? args = null, string conn = "c1")
    {
        var r = await _broker.HandleAsync(conn, op, args ?? [], CancellationToken.None);
        Assert.False((bool?)r["ok"], r.ToJsonString());
        var err = r["error"]!.AsObject();
        Assert.Equal(code, (string?)err["code"]);
        return err;
    }

    private async Task<(string Session, string Lease)> StartWithLease(string conn = "c1", JsonObject? spec = null)
    {
        var s = (string)(await Ok("session_start", spec ?? []))["sessionId"]!;
        var l = (string)(await Ok("lease_acquire", new JsonObject { ["sessionId"] = s, ["agentId"] = "a" }, conn))["leaseId"]!;
        return (s, l);
    }

    [Fact]
    public async Task Wrong_machine_is_rejected_for_every_op()
    {
        var err = await Fail(ErrorCodes.WrongMachine, "session_list", new JsonObject { ["machineId"] = "other" });
        Assert.False((bool?)err["retryable"]);
        await Ok("session_list", new JsonObject { ["machineId"] = "machine-1" });
    }

    [Fact]
    public async Task Unknown_op_and_bad_args_are_invalid()
    {
        await Fail(ErrorCodes.InvalidArgument, "no_such_op");
        await Fail(ErrorCodes.InvalidArgument, "session_inspect");
        await Fail(ErrorCodes.InvalidArgument, "session_inspect", new JsonObject { ["sessionId"] = 5 });
        await Fail(ErrorCodes.SessionNotFound, "session_inspect", new JsonObject { ["sessionId"] = "nope" });
    }

    [Fact]
    public async Task Session_lifecycle()
    {
        var info = await Ok("session_start");
        var id = (string)info["sessionId"]!;
        Assert.Equal("machine-1", (string?)info["machineId"]);
        Assert.Equal(SessionStates.Running, (string?)info["state"]);
        Assert.Single((await Ok("session_list"))["sessions"]!.AsArray());
        await Ok("session_pause", new JsonObject { ["sessionId"] = id });
        Assert.Equal(SessionStates.Paused, (string?)(await Ok("session_inspect", new JsonObject { ["sessionId"] = id }))["state"]);
        await Ok("session_resume", new JsonObject { ["sessionId"] = id });
        await Ok("session_stop", new JsonObject { ["sessionId"] = id });
        Assert.Contains("stop:" + id, _backend.Calls);
        await Fail(ErrorCodes.SessionNotFound, "session_inspect", new JsonObject { ["sessionId"] = id });
    }

    [Fact]
    public async Task Input_requires_lease_and_records_receipt()
    {
        var (s, lease) = await StartWithLease();
        var w = _backend.AddWindow(s, 11, "Main");
        var click = new JsonObject { ["sessionId"] = s, ["hwnd"] = w.Hwnd, ["x"] = 5, ["y"] = 6 };
        await Fail(ErrorCodes.LeaseRequired, "click", click);
        click["leaseId"] = lease;
        var r = await Ok("click", click);
        Assert.Contains("click:5,6:Left", _backend.Calls);
        var receipt = r["receipt"]!;
        Assert.Equal("fake-route", (string?)receipt["route"]);
        Assert.Equal(11, (long?)receipt["target"]!["hwnd"]);
        Assert.True((bool?)receipt["observed"]!["frameChanged"]);
        Assert.NotNull(receipt["unverified"]);
        Assert.Empty(ActionJournal.Open(Path.Combine(_dir.Path, "journal"), _clock).Interrupted);
    }

    [Fact]
    public async Task Other_connection_cannot_use_lease()
    {
        var (s, lease) = await StartWithLease();
        var w = _backend.AddWindow(s, 11, "Main");
        await Fail(ErrorCodes.LeaseHeldByOther, "click", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = w.Hwnd, ["x"] = 1, ["y"] = 1 }, "c2");
        await Fail(ErrorCodes.LeaseHeldByOther, "lease_acquire", new JsonObject { ["sessionId"] = s, ["agentId"] = "b" }, "c2");
    }

    [Fact]
    public async Task Observation_checks_apply_to_clicks()
    {
        var (s, lease) = await StartWithLease(spec: new JsonObject { ["idleSeconds"] = 120 });
        var w = _backend.AddWindow(s, 11, "Main");
        var obs = await Ok("observe", new JsonObject { ["sessionId"] = s, ["hwnd"] = w.Hwnd });
        Assert.NotNull((string?)obs["image"]!["pngBase64"]);
        var id = (string)obs["observation"]!["observationId"]!;
        var args = new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["observationId"] = id, ["x"] = 250, ["y"] = 6 };
        await Fail(ErrorCodes.OutsideAuthorizedSurface, "click", args);
        args["x"] = 10;
        await Ok("click", args);
        _backend.Windows[s][0] = w with { Bounds = new PixelRect(1, 0, 200, 100) };
        await Fail(ErrorCodes.StaleObservation, "click", args);
        _clock.Advance(31);
        await Fail(ErrorCodes.ObservationExpired, "click", args);
    }

    [Fact]
    public async Task Target_outside_session_and_isolation_fail_closed()
    {
        var (s, lease) = await StartWithLease();
        var args = new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 999, ["x"] = 1, ["y"] = 1 };
        await Fail(ErrorCodes.TargetNotInSession, "click", args);
        _backend.AddWindow(s, 999, "Main");
        _backend.IsolationOk = false;
        var calls = _backend.Calls.Count;
        await Fail(ErrorCodes.IsolationCheckFailed, "click", args);
        Assert.Equal(calls, _backend.Calls.Count);
    }

    [Fact]
    public async Task Paused_session_rejects_input()
    {
        var (s, lease) = await StartWithLease();
        _backend.AddWindow(s, 11, "Main");
        await Ok("session_pause", new JsonObject { ["sessionId"] = s });
        await Fail(ErrorCodes.SessionPaused, "type_text", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["text"] = "x" });
    }

    [Fact]
    public async Task Typed_text_is_length_only_unless_opted_in()
    {
        var (s, lease) = await StartWithLease();
        _backend.AddWindow(s, 11, "Main");
        var r = await Ok("type_text", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["text"] = "secret" });
        Assert.DoesNotContain("secret", r.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("6", r["receipt"]!["dispatched"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_launch_is_policy_checked()
    {
        var (s, lease) = await StartWithLease(spec: new JsonObject { ["allowedApps"] = new JsonArray("C:\\apps\\ok.exe") });
        await Fail(ErrorCodes.AppNotAllowed, "app_launch", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["path"] = "C:\\apps\\bad.exe" });
        await Ok("app_launch", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["path"] = "C:\\apps\\ok.exe" });
        Assert.Contains("launch:C:\\apps\\ok.exe", _backend.Calls);
    }

    [Fact]
    public async Task Connection_drop_releases_lease_with_release_all()
    {
        var (s, _) = await StartWithLease();
        await _broker.ConnectionClosedAsync("c1");
        Assert.Contains("releaseAll:" + s, _backend.Calls);
        Assert.True((await Ok("session_inspect", new JsonObject { ["sessionId"] = s }))["leaseHolder"] is null);
    }

    [Fact]
    public async Task Drag_runs_begin_moves_end()
    {
        var (s, lease) = await StartWithLease();
        _backend.AddWindow(s, 11, "Main");
        await Ok("drag", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["x1"] = 0, ["y1"] = 0, ["x2"] = 40, ["y2"] = 20, ["steps"] = 4 });
        Assert.Equal(["down:0,0", "move:10,5", "move:20,10", "move:30,15", "move:40,20", "up:40,20"],
            _backend.Calls.Where(c => c.StartsWith("down", StringComparison.Ordinal) || c.StartsWith("move", StringComparison.Ordinal) || c.StartsWith("up", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Cancelled_drag_posts_cancel_and_reports_cancelled()
    {
        var (s, lease) = await StartWithLease();
        _backend.AddWindow(s, 11, "Main");
        using var cts = new CancellationTokenSource();
        var task = _broker.HandleAsync("c1", "drag", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["x1"] = 0, ["y1"] = 0, ["x2"] = 100, ["y2"] = 0, ["steps"] = 50, ["stepDelayMs"] = 20 }, cts.Token);
        await Task.Delay(100);
        await cts.CancelAsync();
        var r = await task;
        Assert.Equal(ErrorCodes.Cancelled, (string?)r["error"]!["code"]);
        Assert.Contains("cancel", _backend.Calls);
    }

    [Fact]
    public async Task Wait_for_conditions_poll_without_lease()
    {
        var s = (string)(await Ok("session_start"))["sessionId"]!;
        _backend.AddWindow(s, 11, "Main");
        await Ok("wait_for", new JsonObject { ["sessionId"] = s, ["timeoutMs"] = 500, ["condition"] = new JsonObject { ["type"] = "window_exists", ["titleRegex"] = "^Ma" } });
        await Fail(ErrorCodes.WaitTimeout, "wait_for", new JsonObject { ["sessionId"] = s, ["timeoutMs"] = 200, ["condition"] = new JsonObject { ["type"] = "window_exists", ["titleRegex"] = "Nope" } });
        await Ok("wait_for", new JsonObject { ["sessionId"] = s, ["hwnd"] = 11, ["timeoutMs"] = 500, ["condition"] = new JsonObject { ["type"] = "control_text", ["nodeId"] = "n2", ["contains"] = "Done" } });
        await Ok("wait_for", new JsonObject { ["sessionId"] = s, ["timeoutMs"] = 200, ["condition"] = new JsonObject { ["type"] = "window_gone", ["titleRegex"] = "Other" } });
        await Fail(ErrorCodes.PermissionDenied, "wait_for", new JsonObject { ["sessionId"] = s, ["timeoutMs"] = 200, ["condition"] = new JsonObject { ["type"] = "file_exists", ["path"] = _dir.Path } });
        await Fail(ErrorCodes.InvalidArgument, "wait_for", new JsonObject { ["sessionId"] = s, ["timeoutMs"] = 200, ["condition"] = new JsonObject { ["type"] = "bogus" } });
    }

    [Fact]
    public async Task File_exists_inside_allowed_folder()
    {
        var spec = new JsonObject { ["readableFolders"] = new JsonArray(_dir.Path) };
        var s = (string)(await Ok("session_start", spec))["sessionId"]!;
        var file = Path.Combine(_dir.Path, "x.txt");
        await File.WriteAllTextAsync(file, "x");
        await Ok("wait_for", new JsonObject { ["sessionId"] = s, ["timeoutMs"] = 500, ["condition"] = new JsonObject { ["type"] = "file_exists", ["path"] = file } });
    }

    [Fact]
    public async Task Invoke_and_set_text_use_accessibility()
    {
        var (s, lease) = await StartWithLease();
        _backend.AddWindow(s, 11, "Main");
        var tree = await Ok("window_list", new JsonObject { ["sessionId"] = s, ["hwnd"] = 11, ["tree"] = true });
        Assert.Equal("not_implemented", (string?)tree["uia"]);
        await Ok("invoke", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["nodeId"] = "n1" });
        await Ok("set_text", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["nodeId"] = "n1", ["text"] = "abc" });
        Assert.Contains("settext:n1", _backend.Calls);
    }

    [Fact]
    public async Task Recover_report_and_doctor()
    {
        var r = await Ok("recover_report");
        Assert.Empty(r["interrupted"]!.AsArray());
        var d = await Ok("doctor");
        Assert.NotNull(d["dataDir"]);
        Assert.Equal("machine-1", (string?)d["machineId"]);
    }
}
