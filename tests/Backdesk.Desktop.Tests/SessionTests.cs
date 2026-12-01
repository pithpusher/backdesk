using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class SessionTests(DaemonFixture f)
{
    [Fact]
    public async Task Doctor_passes()
    {
        var (exit, stdout) = await f.RunCli("doctor");
        Assert.Equal(0, exit);
        var r = JsonNode.Parse(stdout)!;
        Assert.Equal("verified", (string?)r["supported"]);
        var checks = r["checks"]!.AsArray().ToDictionary(c => (string)c!["name"]!, c => (string)c!["verdict"]!);
        Assert.Equal("pass", checks["create_hidden_desktop"]);
        Assert.Equal("pass", checks["capture_non_black"]);
        Assert.Equal("pass", checks["posted_text_round_trip"]);
        Assert.Equal("pass", checks["no_host_input_api"]);
    }

    [Fact]
    public async Task Cli_reports_contract_errors_with_exit_code_2()
    {
        var (exit, stdout) = await f.RunCli("call", "session_inspect", "--arg", "sessionId=nope");
        Assert.Equal(2, exit);
        Assert.Equal("session_not_found", (string?)JsonNode.Parse(stdout)!["code"]);
        (exit, stdout) = await f.RunCli("ops");
        Assert.Equal(0, exit);
        Assert.Equal(27, JsonNode.Parse(stdout)!["operations"]!.AsArray().Count);
    }

    [Fact]
    public async Task Session_start_inspect_stop()
    {
        await using var c = await f.Connect();
        var info = await c.Ok("session_start", new JsonObject { ["desktop"] = "hidden" });
        var id = (string)info["sessionId"]!;
        Assert.Equal("hidden-desktop", (string?)info["backend"]);
        Assert.Equal("backdesk_" + id, (string?)info["desktopName"]);
        var inspect = await c.Ok("session_inspect", new JsonObject { ["sessionId"] = id });
        Assert.Equal("running", (string?)inspect["state"]);
        Assert.Equal(0, (int)inspect["windows"]!);
        await c.Err("wrong_machine", "session_inspect", new JsonObject { ["sessionId"] = id, ["machineId"] = "m_other" });
        await c.Ok("session_stop", new JsonObject { ["sessionId"] = id });
        await c.Err("session_not_found", "session_inspect", new JsonObject { ["sessionId"] = id });
    }

    [Fact]
    public async Task App_launch_denied_when_not_allowlisted()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c, allowFixture: false);
        var err = await c.Err("app_not_allowed", "app_launch", s.Args(new JsonObject { ["path"] = f.FixtureExe }));
        Assert.False((bool?)err["retryable"]);
        Assert.Equal(0, (int)(await c.Ok("session_inspect", s.Args(lease: false)))["windows"]!);
    }

    [Fact]
    public async Task App_launch_by_bare_or_relative_name_is_refused()
    {
        await using var c = await f.Connect();
        await c.Err("invalid_argument", "session_start", new JsonObject { ["allowedApps"] = new JsonArray(Path.GetFileName(f.FixtureExe)) });
        await using var s = await FixtureSession.StartAsync(f, c);
        await c.Err("invalid_argument", "app_launch", s.Args(new JsonObject { ["path"] = Path.GetFileName(f.FixtureExe) }));
        var sameNameElsewhere = Path.Combine(f.Work, Path.GetFileName(f.FixtureExe));
        await c.Err("app_not_allowed", "app_launch", s.Args(new JsonObject { ["path"] = sameNameElsewhere }));
        Assert.Equal(0, (int)(await c.Ok("session_inspect", s.Args(lease: false)))["windows"]!);
    }

    [Fact]
    public async Task Other_session_and_other_connection_cannot_act()
    {
        await using var c1 = await f.Connect();
        await using var c2 = await f.Connect();
        await using var a = await FixtureSession.StartAsync(f, c1);
        var app = await a.Launch("form");
        await using var b = await FixtureSession.StartAsync(f, c2);
        await c2.Err("target_not_in_session", "click", b.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x"] = 10, ["y"] = 10 }));
        await c2.Err("target_not_in_session", "observe", b.Args(new JsonObject { ["hwnd"] = app.Hwnd }, lease: false));
        await c2.Err("lease_held_by_other", "click", a.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x"] = 10, ["y"] = 10 }));
        await c2.Err("lease_held_by_other", "lease_acquire", a.Args(lease: false));
    }

    [Fact]
    public async Task Connection_drop_releases_lease()
    {
        await using var c1 = await f.Connect();
        string sessionId;
        await using (var c0 = await f.Connect())
        {
            var s = await FixtureSession.StartAsync(f, c0);
            sessionId = s.SessionId;
        }

        await Task.Delay(500);
        var lease = await c1.Ok("lease_acquire", new JsonObject { ["sessionId"] = sessionId, ["agentId"] = "second" });
        Assert.Equal("second", (string?)lease["agentId"]);
        await c1.Ok("session_stop", new JsonObject { ["sessionId"] = sessionId });
    }

    [Fact]
    public async Task Long_task_completes_while_no_lease_is_held()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var (x, y) = await s.Center(app, "longButton");
        await s.Click(app.Hwnd, x, y);
        await c.Ok("lease_release", s.Args());
        var label = (long)FixtureSession.ReadState(app)["controls"]!["progressLabel"]!;
        var sw = Stopwatch.StartNew();
        var r = await c.Ok("wait_for", s.Args(new JsonObject
        {
            ["hwnd"] = app.Hwnd,
            ["timeoutMs"] = 15000,
            ["condition"] = new JsonObject { ["type"] = "control_text", ["nodeId"] = "h" + label, ["contains"] = "Done" },
        }, lease: false));
        Assert.True((bool?)r["satisfied"]);
        Assert.True(sw.ElapsedMilliseconds > 2000, "the long task takes about 5 s");
        await c.Ok("wait_for", s.Args(new JsonObject
        {
            ["timeoutMs"] = 5000,
            ["condition"] = new JsonObject { ["type"] = "file_exists", ["path"] = app.OutPath + ".long.txt" },
        }, lease: false));
        Assert.Null((await c.Ok("session_inspect", s.Args(lease: false)))["leaseHolder"]);
    }

    [Fact]
    public async Task Black_window_is_diagnosed_as_capture_black()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("black");
        var err = await c.Err("capture_black", "observe", s.Args(new JsonObject { ["hwnd"] = app.Hwnd }, lease: false));
        Assert.True((bool?)err["handoffRecommended"]);
        var attempts = err["details"]!["attempts"]!.AsArray();
        Assert.Equal(["printwindow-full", "printwindow", "bitblt"], attempts.Select(a => (string)a!["route"]!));
        Assert.All(attempts, a => Assert.True((bool)a!["black"]!));
    }

    [Fact]
    public async Task Capture_of_closed_window_is_window_gone()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        await s.Observe(app.Hwnd);
        using (var p = Process.GetProcessById(app.Pid))
        {
            p.Kill();
            await p.WaitForExitAsync();
        }

        await c.Err("window_gone", "observe", s.Args(new JsonObject { ["hwnd"] = app.Hwnd }, lease: false));
    }
}
