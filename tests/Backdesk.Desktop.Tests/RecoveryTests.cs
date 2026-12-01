using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

/// <summary>Client disconnect and daemon crash in the middle of a drag, through the real daemon on a real hidden desktop.</summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class RecoveryTests(DaemonFixture f)
{
    private static JsonObject LongDrag(FixtureSession s, long hwnd, int bx, int by) => s.Args(new JsonObject
    {
        ["hwnd"] = hwnd, ["x1"] = bx + 10, ["y1"] = by + 10, ["x2"] = bx + 300, ["y2"] = by + 200, ["steps"] = 300, ["stepDelayMs"] = 20,
    });

    private static async Task<(FixtureApp App, int Bx, int By)> Canvas(FixtureSession s)
    {
        var app = await s.Launch("canvas");
        var tree = (await s.C.Ok("window_list", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["tree"] = true }, lease: false)))["tree"]!.AsArray();
        var b = tree.Single()!["bounds"]!;
        return (app, (int)b["x"]!, (int)b["y"]!);
    }

    [Fact]
    public async Task Client_disconnect_mid_drag_releases_button_and_lease()
    {
        await using var other = await f.Connect();
        var c = await f.Connect();
        var s = await FixtureSession.StartAsync(f, c);
        var (app, bx, by) = await Canvas(s);
        c.Start("drag", LongDrag(s, app.Hwnd, bx, by), out _);
        await FixtureSession.WaitState(app, x => x["strokes"]?.AsArray().Count == 1 && x["strokes"]![0]!["points"]!.AsArray().Count > 3);
        c.Kill();
        await c.DisposeAsync();

        var st = await FixtureSession.WaitState(app, x => (bool?)x["strokes"]![0]!["open"] == false);
        Assert.True(st["strokes"]![0]!["points"]!.AsArray().Count < 250, "the drag stopped when the client went away");
        Assert.Contains(FixtureSession.Events(st, "WM_LBUTTONUP"), e => (long?)e["window"]!["hwnd"] != null);
        var info = await HumanControlTests.WaitState(other, s.SessionId, "running");
        for (var i = 0; i < 50 && info["leaseHolder"] is not null; i++)
        {
            await Task.Delay(100);
            info = (await other.Ok("session_inspect", s.Args(lease: false))).AsObject();
        }

        Assert.Null(info["leaseHolder"]);
        var lease = await other.Ok("lease_acquire", s.Args(new JsonObject { ["agentId"] = "second" }, lease: false));
        await other.Ok("drag", new JsonObject
        {
            ["sessionId"] = s.SessionId, ["leaseId"] = (string)lease["leaseId"]!, ["hwnd"] = app.Hwnd,
            ["x1"] = bx + 20, ["y1"] = by + 20, ["x2"] = bx + 60, ["y2"] = by + 30, ["steps"] = 4,
        });
        st = await FixtureSession.WaitState(app, x => x["strokes"]!.AsArray().Count == 2 && (bool?)x["strokes"]![1]!["open"] == false);
        Assert.Equal("[20,20]", st["strokes"]![1]!["points"]![0]!.ToJsonString());
        await other.Ok("session_stop", s.Args(lease: false));
    }

    [Fact]
    public async Task Daemon_crash_mid_drag_kills_session_and_reports_interrupted_action()
    {
        var own = new DaemonFixture(); // its own daemon instance: this test kills it
        try
        {
            int fixturePid;
            await using (var c = await own.Connect())
            {
                var s = await FixtureSession.StartAsync(own, c);
                var (app, bx, by) = await Canvas(s);
                fixturePid = app.Pid;
                c.Start("drag", LongDrag(s, app.Hwnd, bx, by), out _);
                await FixtureSession.WaitState(app, x => x["strokes"]?.AsArray().Count == 1 && x["strokes"]![0]!["points"]!.AsArray().Count > 3);
                using var daemon = Process.GetProcessById(own.DaemonPid());
                daemon.Kill();
                await daemon.WaitForExitAsync();
            }

            Assert.True(Exited(fixturePid), "the job object ended the session's processes");
            await using var c2 = await own.Connect(); // auto-starts a fresh daemon
            var report = await c2.Ok("recover_report");
            var drag = Assert.Single(report["interrupted"]!.AsArray(), a => (string?)a!["op"] == "drag")!;
            Assert.Equal("interrupted_ambiguous", (string?)drag["code"]);
            Assert.False((bool?)drag["replayed"]);
            Assert.Empty((await c2.Ok("session_list"))["sessions"]!.AsArray());

            await using var s2 = await FixtureSession.StartAsync(own, c2);
            var form = await s2.Launch("form");
            var nameBox = (long)FixtureSession.ReadState(form)["controls"]!["nameBox"]!;
            await c2.Ok("set_text", s2.Args(new JsonObject { ["hwnd"] = form.Hwnd, ["nodeId"] = "h" + nameBox, ["text"] = "after crash" }));
            var (sx, sy) = await s2.Center(form, "saveButton");
            await s2.Click(form.Hwnd, sx, sy);
            await FixtureSession.WaitState(form, st => (int?)st["saves"] == 1);
            Assert.Equal("after crash", (string?)JsonNode.Parse(await File.ReadAllTextAsync(form.OutPath))!["name"]);
        }
        finally
        {
            await own.DisposeAsync();
        }
    }

    private static bool Exited(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WaitForExit(10000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
