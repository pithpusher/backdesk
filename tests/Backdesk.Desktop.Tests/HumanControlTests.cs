using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

/// <summary>Handoff, approval outcomes and the takeover guard. Every takeover here is a dry run: no real desktop switch.</summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class HumanControlTests(DaemonFixture f)
{
    private const uint WmHotkey = 0x0312;

    [Fact]
    public async Task Handoff_blocks_agent_input_until_handback()
    {
        await using var c = await f.Connect();
        await using var viewer = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var r = await c.Ok("handoff_request", s.Args(new JsonObject { ["reason"] = "please sign in" }, lease: false));
        Assert.Equal("awaiting_human", (string?)r["state"]);
        Assert.Equal("please sign in", (string?)r["reason"]);
        Assert.Null(r["leaseHolder"]);
        var err = await c.Err("human_in_control", "click", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x"] = 20, ["y"] = 20 }));
        Assert.True((bool?)err["retryable"]);
        await c.Err("human_in_control", "lease_acquire", s.Args(lease: false));
        Assert.Empty(FixtureSession.Events(FixtureSession.ReadState(app), "WM_LBUTTONDOWN"));

        await viewer.Ok("handback", s.Args(lease: false));
        await s.Reacquire();
        var (sx, sy) = await s.Center(app, "saveButton");
        await s.Click(app.Hwnd, sx, sy);
        await FixtureSession.WaitState(app, st => (int?)st["saves"] == 1);
    }

    [Fact]
    public async Task Approval_outcomes_are_distinct()
    {
        await using var c = await f.Connect();
        await using var viewer = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var id = c.Start("handoff_request", s.Args(new JsonObject { ["reason"] = "approve payment", ["waitSeconds"] = 30 }, lease: false), out var pending);
        await WaitState(viewer, s.SessionId, "awaiting_human");
        await viewer.Ok("handoff_decline", s.Args(lease: false));
        var denied = await pending;
        Assert.Equal("permission_denied", (string?)denied["error"]!["code"]);
        Assert.NotNull(id);

        var timedOut = await c.Send("handoff_request", s.Args(new JsonObject { ["reason"] = "approve payment", ["waitSeconds"] = 1 }, lease: false));
        Assert.Equal("approval_timeout", (string?)timedOut["error"]!["code"]);
        Assert.Equal("running", (string?)(await viewer.Ok("session_inspect", s.Args(lease: false)))["state"]);

        c.Start("handoff_request", s.Args(new JsonObject { ["reason"] = "captcha", ["waitSeconds"] = 30 }, lease: false), out pending);
        await WaitState(viewer, s.SessionId, "awaiting_human");
        await viewer.Ok("handback", s.Args(lease: false));
        Assert.Equal("handed_back", (string?)(await pending)["result"]!["outcome"]);
    }

    [Fact]
    public async Task Dry_run_takeover_runs_guard_on_agent_desktop_and_hotkey_returns()
    {
        await using var c = await f.Connect();
        await using var viewer = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var r = await viewer.Ok("takeover", s.Args(new JsonObject { ["dryRun"] = true, ["timeoutSeconds"] = 60 }, lease: false));
        Assert.Equal("human_control", (string?)r["state"]);
        var guardPid = (int)r["takeover"]!["guardPid"]!;
        await c.Err("human_in_control", "click", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x"] = 20, ["y"] = 20 }));

        var bar = await WaitFor(() => HostWin32.FindOnDesktop(s.DesktopName, "Backdesk Takeover Guard"));
        Assert.DoesNotContain(HostWin32.VisibleWindows(), w => w.Title == "Backdesk Takeover Guard"); // not on the host desktop
        HostWin32.PostOnDesktop(s.DesktopName, bar, WmHotkey, 1, 0);
        var info = await WaitState(viewer, s.SessionId, "running");
        Assert.Equal("hotkey", (string?)info["lastTakeoverEnd"]);
        Assert.True(ProcessGone(guardPid));
        var log = await File.ReadAllTextAsync(GuardLog(s.SessionId));
        Assert.Contains("dry-run: would SwitchDesktop to " + s.DesktopName, log, StringComparison.Ordinal);
        Assert.Contains("dry-run: would SwitchDesktop back to", log, StringComparison.Ordinal);
        Assert.Contains("reason hotkey", log, StringComparison.Ordinal);
        Assert.DoesNotContain("switched to", log, StringComparison.Ordinal);
        var watch = await WaitForLog(WatchLog(s.SessionId), "nothing to restore"); // the guard returned and cleared the switch record
        Assert.Contains("guard-watch start", watch, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(f.Home, "takeover-" + s.SessionId + ".json")));
    }

    [Fact]
    public async Task Takeover_ends_on_timeout_on_takeover_end_and_on_session_stop()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        await c.Ok("takeover", s.Args(new JsonObject { ["dryRun"] = true, ["timeoutSeconds"] = 5 }, lease: false));
        var info = await WaitState(c, s.SessionId, "running", 20000);
        Assert.Equal("timeout", (string?)info["lastTakeoverEnd"]);

        await c.Ok("takeover", s.Args(new JsonObject { ["dryRun"] = true }, lease: false));
        info = (await c.Ok("takeover_end", s.Args(lease: false))).AsObject();
        Assert.Equal("running", (string?)info["state"]);
        Assert.Equal("session_end", (string?)info["lastTakeoverEnd"]);

        var r = await c.Ok("takeover", s.Args(new JsonObject { ["dryRun"] = true }, lease: false));
        var guardPid = (int)r["takeover"]!["guardPid"]!;
        await c.Ok("session_stop", s.Args(lease: false));
        Assert.True(ProcessGone(guardPid));
        Assert.Contains("reason session_end", await File.ReadAllTextAsync(GuardLog(s.SessionId)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Killed_guard_restores_state_and_daemon_checks_the_desktop()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var r = await c.Ok("takeover", s.Args(new JsonObject { ["dryRun"] = true }, lease: false));
        await WaitForLog(GuardLog(s.SessionId), "dry-run: would SwitchDesktop to"); // the (dry) switch is recorded
        using (var guard = Process.GetProcessById((int)r["takeover"]!["guardPid"]!))
        {
            guard.Kill();
        }

        var info = await WaitState(c, s.SessionId, "running");
        Assert.Equal("guard_died", (string?)info["lastTakeoverEnd"]);

        // the independent restorer saw the guard die while the switch was still recorded
        var watch = await WaitForLog(WatchLog(s.SessionId), "dry-run: would restore input desktop");
        Assert.Contains("while a switch to backdesk_" + s.SessionId, watch, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Takeover_help_prints_manual_recovery_steps()
    {
        var (exit, stdout) = await f.RunCli("takeover", "--help");
        Assert.Equal(0, exit);
        Assert.Contains("Ctrl+Alt+Backspace", stdout, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Alt+Del", stdout, StringComparison.Ordinal);
        Assert.Contains("guard-watch", stdout, StringComparison.Ordinal);
    }

    /// <summary>A real 3-second takeover and return. Switches the physical display; never runs unless BACKDESK_TEST_TAKEOVER=1.</summary>
    [SkippableTakeoverFact]
    [Trait("Category", "Takeover")]
    public async Task Real_takeover_switches_and_returns()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        await s.Launch("form");
        await c.Ok("takeover", s.Args(new JsonObject { ["timeoutSeconds"] = 5 }, lease: false));
        await Task.Delay(3000);
        var info = (await c.Ok("takeover_end", s.Args(lease: false))).AsObject();
        Assert.Equal("running", (string?)info["state"]);
        Assert.Contains("switched back to", await File.ReadAllTextAsync(GuardLog(s.SessionId)), StringComparison.Ordinal);
    }

    private string GuardLog(string sessionId) => Path.Combine(f.Home, "logs", "guard-" + sessionId + ".log");

    private string WatchLog(string sessionId) => Path.Combine(f.Home, "logs", "guard-watch-" + sessionId + ".log");

    private static async Task<string> WaitForLog(string file, string text, int timeoutMs = 10000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var content = "";
        while (DateTime.UtcNow < until)
        {
            try
            {
                content = await File.ReadAllTextAsync(file);
                if (content.Contains(text, StringComparison.Ordinal))
                {
                    return content;
                }
            }
            catch (IOException)
            {
                // not written yet, or being appended to
            }

            await Task.Delay(100);
        }

        Assert.Fail($"'{text}' not in {file}: {content}");
        return content;
    }

    private static bool ProcessGone(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WaitForExit(5000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static async Task<long> WaitFor(Func<long> probe, int timeoutMs = 10000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if (probe() is var v and not 0)
            {
                return v;
            }

            await Task.Delay(100);
        }

        Assert.Fail("probe never succeeded");
        return 0;
    }

    internal static async Task<JsonObject> WaitState(HoldClient c, string sessionId, string state, int timeoutMs = 10000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        JsonObject info;
        do
        {
            info = (await c.Ok("session_inspect", new JsonObject { ["sessionId"] = sessionId })).AsObject();
            if ((string?)info["state"] == state)
            {
                return info;
            }

            await Task.Delay(100);
        }
        while (DateTime.UtcNow < until);
        Assert.Fail($"state {state} not reached: {info.ToJsonString()}");
        return info;
    }
}

/// <summary>Skipped unless BACKDESK_TEST_TAKEOVER=1: these tests switch the physical display.</summary>
public sealed class SkippableTakeoverFactAttribute : FactAttribute
{
    public SkippableTakeoverFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BACKDESK_TEST_TAKEOVER") != "1")
        {
            Skip = "Real desktop switch; set BACKDESK_TEST_TAKEOVER=1 to run (switches the display for about 3 s).";
        }
    }
}
