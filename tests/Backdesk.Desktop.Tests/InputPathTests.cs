using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

/// <summary>Input paths beyond milestone 1: other buttons, double click, Alt mnemonic, native menu, minimized and hung windows.</summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class InputPathTests(DaemonFixture f)
{
    private static JsonObject Pt(FixtureSession s, long hwnd, (int X, int Y) p, string? button = null)
    {
        var a = s.Args(new JsonObject { ["hwnd"] = hwnd, ["x"] = p.X, ["y"] = p.Y });
        if (button is not null)
        {
            a["button"] = button;
        }

        return a;
    }

    [Fact]
    public async Task Middle_click_and_double_click_reach_the_pad_with_the_right_button()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var pad = await s.Center(app, "pad");
        await c.Ok("click", Pt(s, app.Hwnd, pad, "middle"));
        await FixtureSession.WaitState(app, st => st["padButtons"]?.AsArray().Any(b => (string?)b == "Middle") == true);
        var dbl = await c.Ok("double_click", Pt(s, app.Hwnd, pad));
        Assert.Contains("WM_LBUTTONDBLCLK", dbl["receipt"]!["dispatched"]!.ToJsonString(), StringComparison.Ordinal);
        var st = await FixtureSession.WaitState(app, x => (int?)x["padDoubleClicks"] == 1);
        Assert.Contains(FixtureSession.Events(st, "WM_MBUTTONDOWN"), e => (string?)e["window"]!["name"] == "pad");
        Assert.Contains(FixtureSession.Events(st, "WM_LBUTTONDBLCLK"), e => (string?)e["window"]!["name"] == "pad");
    }

    [Fact]
    public async Task Right_click_opens_a_native_menu_and_an_item_is_chosen()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var pad = await s.Center(app, "pad");
        var right = await c.Ok("click", Pt(s, app.Hwnd, pad, "right"));
        Assert.Contains("WM_RBUTTONDOWN", right["receipt"]!["dispatched"]!.ToJsonString(), StringComparison.Ordinal);
        await FixtureSession.WaitState(app, st => (bool?)st["menuOpen"] == true);
        JsonNode? popup = null;
        for (var i = 0; i < 50 && popup is null; i++)
        {
            var windows = (await c.Ok("window_list", s.Args(lease: false)))["windows"]!.AsArray();
            popup = windows.SingleOrDefault(w => (string?)w!["class"] == "#32768");
            await Task.Delay(popup is null ? 100 : 0);
        }

        Assert.NotNull(popup);
        var hwnd = (long)popup["hwnd"]!;
        var obs = await c.Ok("observe", s.Args(new JsonObject { ["hwnd"] = hwnd, ["includeImage"] = false }, lease: false));
        Assert.True((int)obs["frame"]!["height"]! > 20, "the open menu is captured");
        var (w, h) = ((int)obs["frame"]!["width"]!, (int)obs["frame"]!["height"]!);
        var err = await c.Err("unsupported", "click", s.Args(new JsonObject { ["observationId"] = (string)obs["observation"]!["observationId"]!, ["x"] = w / 2, ["y"] = h / 2 }));
        Assert.True((bool?)err["handoffRecommended"]);
        Assert.True((bool?)FixtureSession.ReadState(app)["menuOpen"], "the refused click left the menu open");
        foreach (var k in (string[])["down", "down", "enter"])
        {
            await c.Ok("key", s.Args(new JsonObject { ["hwnd"] = hwnd, ["key"] = k }));
        }

        var st2 = await FixtureSession.WaitState(app, x => x["menuChoice"] is not null);
        Assert.Equal("Beta", (string?)st2["menuChoice"]);
    }

    [Fact]
    public async Task Alt_mnemonic_presses_the_button()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var r = await c.Ok("key", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["key"] = "m", ["modifiers"] = new JsonArray("alt") }));
        Assert.Contains("KEYDOWN(0x12)", r["receipt"]!["dispatched"]!.ToJsonString(), StringComparison.Ordinal);
        var st = await FixtureSession.WaitState(app, x => (int?)x["marks"] == 1);
        Assert.NotEmpty(FixtureSession.Events(st, "WM_SYSKEYDOWN"));
    }

    [Fact]
    public async Task Minimized_window_reports_window_minimized()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var tree = await c.Ok("window_list", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["tree"] = true }, lease: false));
        var min = (long)FixtureSession.ReadState(app)["controls"]!["minimizeButton"]!;
        var node = tree["tree"]!.AsArray().Single(n => (long)n!["hwnd"]! == min)!;
        await c.Ok("invoke", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = (string)node["id"]! }));
        var err = await c.Err("window_minimized", "observe", s.Args(new JsonObject { ["hwnd"] = app.Hwnd }, lease: false));
        Assert.True((bool?)err["handoffRecommended"]);
    }

    [Fact]
    public async Task Hung_window_gives_capture_timeout_and_session_stays_usable()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var hung = await s.Launch("hang");
        await FixtureSession.WaitState(hung, x => x["hung"] is not null);

        var sw = Stopwatch.StartNew();
        await c.Err("capture_timeout", "observe", s.Args(new JsonObject { ["hwnd"] = hung.Hwnd, ["includeImage"] = false }, lease: false));
        Assert.True(sw.ElapsedMilliseconds < 8000, $"capture_timeout took {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        var form = await s.Launch("form");
        var obs = await s.Observe(form.Hwnd);
        var (sx, sy) = await s.Center(form, "saveButton");
        await s.Click(form.Hwnd, sx, sy, obs);
        await FixtureSession.WaitState(form, x => (int?)x["saves"] == 1);
        Assert.True(sw.ElapsedMilliseconds < 15000, $"later calls queued behind the hung capture ({sw.ElapsedMilliseconds} ms)");
        sw.Restart();
        await c.Err("capture_timeout", "observe", s.Args(new JsonObject { ["hwnd"] = hung.Hwnd, ["includeImage"] = false }, lease: false));
        Assert.True(sw.ElapsedMilliseconds < 8000);
    }
}
