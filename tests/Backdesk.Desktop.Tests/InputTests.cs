using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class InputTests(DaemonFixture f)
{
    private const string Text = "héllo 日本 😀";

    private static void AssertReceipt(JsonNode r, string op, long? targetHwnd = null)
    {
        var receipt = r["receipt"]!;
        Assert.Equal(op, (string?)receipt["operation"]);
        Assert.False(string.IsNullOrEmpty((string?)receipt["route"]));
        Assert.NotEmpty(receipt["dispatched"]!.AsArray());
        Assert.NotNull(receipt["observed"]!["windowsOpened"]);
        Assert.NotEmpty(receipt["unverified"]!.AsArray());
        if (targetHwnd is not null)
        {
            Assert.Equal(targetHwnd, (long?)receipt["target"]!["hwnd"]);
        }
    }

    private static List<JsonObject> Events(JsonObject state, string type) =>
        [.. state["events"]!.AsArray().Select(e => e!.AsObject()).Where(e => (string?)e["type"] == type)];

    [Fact]
    public async Task Form_type_check_and_save_by_click_and_shortcut()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var controls = FixtureSession.ReadState(app)["controls"]!;
        var obs = await s.Observe(app.Hwnd);

        var (nx, ny) = await s.Center(app, "nameBox");
        AssertReceipt(await s.Click(app.Hwnd, nx, ny, obs), "click", (long)controls["nameBox"]!);
        var typed = await c.Ok("type_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["text"] = Text }));
        AssertReceipt(typed, "type_text", (long)controls["nameBox"]!);
        Assert.DoesNotContain("日本", typed.ToJsonString(), StringComparison.Ordinal);
        Assert.True((bool?)typed["receipt"]!["observed"]!["frameChanged"]);
        await FixtureSession.WaitState(app, st => (string?)st["name"] == Text);

        var (cx, cy) = await s.Center(app, "agreeBox");
        await s.Click(app.Hwnd, cx, cy, obs);
        await FixtureSession.WaitState(app, st => (bool?)st["agree"] == true);

        var (sx, sy) = await s.Center(app, "saveButton");
        AssertReceipt(await s.Click(app.Hwnd, sx, sy, obs), "click", (long)controls["saveButton"]!);
        var st1 = await FixtureSession.WaitState(app, st => (int?)st["saves"] == 1);
        var saved = JsonNode.Parse(File.ReadAllText(app.OutPath))!;
        Assert.Equal(Text, (string?)saved["name"]);
        Assert.True((bool?)saved["agree"]);
        Assert.Equal("button", (string?)saved["via"]);
        Assert.Contains(Events(st1, "WM_LBUTTONUP"), e => (string?)e["window"]!["name"] == "saveButton");

        var key = await c.Ok("key", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["key"] = "s", ["modifiers"] = new JsonArray("ctrl") }));
        AssertReceipt(key, "key");
        Assert.Equal("keystate+posted", (string?)key["receipt"]!["route"]);
        await FixtureSession.WaitState(app, st => (int?)st["saves"] == 2);
        saved = JsonNode.Parse(File.ReadAllText(app.OutPath))!;
        Assert.Equal("shortcut", (string?)saved["via"]);
        Assert.Equal(Text, (string?)saved["name"]);
    }

    [Fact]
    public async Task Canvas_drag_draws_stroke_with_expected_endpoints()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("canvas");
        var canvasHwnd = await CanvasHwnd(s, app);
        var b = (await s.Node(app.Hwnd, canvasHwnd))["bounds"]!;
        var (bx, by) = ((int)b["x"]!, (int)b["y"]!);
        var obs = await s.Observe(app.Hwnd);
        var r = await c.Ok("drag", s.Args(new JsonObject
        {
            ["observationId"] = obs, ["x1"] = bx + 30, ["y1"] = by + 40, ["x2"] = bx + 250, ["y2"] = by + 160, ["steps"] = 8,
        }));
        AssertReceipt(r, "drag", canvasHwnd);
        var st = await FixtureSession.WaitState(app, x => x["strokes"]?.AsArray().Count == 1 && (bool?)x["strokes"]![0]!["open"] == false);
        var pts = st["strokes"]![0]!["points"]!.AsArray();
        Assert.Equal("[30,40]", pts[0]!.ToJsonString());
        Assert.Equal("[250,160]", pts[^1]!.ToJsonString());
        Assert.True(pts.Count >= 9);
    }

    [Fact]
    public async Task Cancel_mid_drag_releases_button_and_next_action_works()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("canvas");
        var canvasHwnd = await CanvasHwnd(s, app);
        var b = (await s.Node(app.Hwnd, canvasHwnd))["bounds"]!;
        var (bx, by) = ((int)b["x"]!, (int)b["y"]!);
        var id = c.Start("drag", s.Args(new JsonObject
        {
            ["hwnd"] = app.Hwnd, ["x1"] = bx + 10, ["y1"] = by + 10, ["x2"] = bx + 300, ["y2"] = by + 200, ["steps"] = 200, ["stepDelayMs"] = 20,
        }), out var pending);
        await FixtureSession.WaitState(app, x => x["strokes"]?.AsArray().Count == 1 && x["strokes"]![0]!["points"]!.AsArray().Count > 3);
        c.Cancel(id);
        var r = await pending;
        Assert.Equal("cancelled", (string?)r["error"]!["code"]);
        var st = await FixtureSession.WaitState(app, x => (bool?)x["strokes"]![0]!["open"] == false);
        Assert.True(st["strokes"]![0]!["points"]!.AsArray().Count < 150, "the drag stopped early");
        Assert.Contains(Events(st, "WM_LBUTTONUP"), e => (long?)e["window"]!["hwnd"] == canvasHwnd);

        await c.Ok("drag", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x1"] = bx + 20, ["y1"] = by + 20, ["x2"] = bx + 60, ["y2"] = by + 30, ["steps"] = 4 }));
        st = await FixtureSession.WaitState(app, x => x["strokes"]!.AsArray().Count == 2 && (bool?)x["strokes"]![1]!["open"] == false);
        Assert.Equal("[20,20]", st["strokes"]![1]!["points"]![0]!.ToJsonString());
    }

    [Fact]
    public async Task Stale_observation_is_rejected_after_move_or_resize()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var obs = await s.Observe(app.Hwnd);
        HostWin32.MoveOnDesktop(s.DesktopName, app.Hwnd, 30, 20, 0, 0);
        var err = await c.Err("stale_observation", "click", s.Args(new JsonObject { ["observationId"] = obs, ["x"] = 50, ["y"] = 50 }));
        Assert.Equal("bounds_changed", (string?)err["details"]!["reason"]);
        obs = await s.Observe(app.Hwnd);
        HostWin32.MoveOnDesktop(s.DesktopName, app.Hwnd, 0, 0, 40, 10);
        await c.Err("stale_observation", "click", s.Args(new JsonObject { ["observationId"] = obs, ["x"] = 50, ["y"] = 50 }));
        obs = await s.Observe(app.Hwnd);
        await s.Click(app.Hwnd, 50, 50, obs);
    }

    [Fact]
    public async Task Desktop_observation_composites_and_maps_desktop_coordinates()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var r = await c.Ok("observe", s.Args(lease: false));
        Assert.Equal("desktop-px", (string?)r["observation"]!["coordinateSpace"]);
        Assert.Equal("composite", (string?)r["frame"]!["route"]);
        Assert.Contains(r["frame"]!["diagnostics"]!["windows"]!.AsArray(), w => (long)w!["hwnd"]! == app.Hwnd && w["route"] is not null);
        var bounds = (await c.Ok("window_list", s.Args(lease: false)))["windows"]!.AsArray().Single(w => (long)w!["hwnd"]! == app.Hwnd)!["bounds"]!;
        var (nx, ny) = await s.Center(app, "nameBox");
        var click = await c.Ok("click", s.Args(new JsonObject
        {
            ["observationId"] = (string)r["observation"]!["observationId"]!, ["x"] = (int)bounds["x"]! + nx, ["y"] = (int)bounds["y"]! + ny,
        }));
        Assert.Equal((long)FixtureSession.ReadState(app)["controls"]!["nameBox"]!, (long?)click["receipt"]!["target"]!["hwnd"]);
    }

    [Fact]
    public async Task Click_outside_observed_frame_is_rejected()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var r = await c.Ok("observe", s.Args(new JsonObject { ["hwnd"] = app.Hwnd }, lease: false));
        var obs = (string)r["observation"]!["observationId"]!;
        var w = (int)r["frame"]!["width"]!;
        Assert.False(string.IsNullOrEmpty((string?)r["image"]!["pngBase64"]));
        await c.Err("outside_authorized_surface", "click", s.Args(new JsonObject { ["observationId"] = obs, ["x"] = w + 5, ["y"] = 10 }));
        await c.Err("outside_authorized_surface", "click", s.Args(new JsonObject { ["observationId"] = obs, ["x"] = -1, ["y"] = 10 }));
        var events = Events(FixtureSession.ReadState(app), "WM_LBUTTONDOWN");
        Assert.Empty(events);
    }

    [Fact]
    public async Task File_dialog_is_listed_as_owned_dialog_and_can_be_driven()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var pick = Path.Combine(f.Work, "pick-me.txt");
        await File.WriteAllTextAsync(pick, "x");
        var (ox, oy) = await s.Center(app, "openButton");
        var click = await s.Click(app.Hwnd, ox, oy);
        var found = await c.Ok("wait_for", s.Args(new JsonObject
        {
            ["timeoutMs"] = 15000, ["condition"] = new JsonObject { ["type"] = "window_exists", ["titleRegex"] = "^Backdesk Open$" },
        }, lease: false));
        var dlg = found["detail"]!;
        Assert.True((bool?)dlg["isDialog"]);
        Assert.Equal(app.Hwnd, (long?)dlg["ownerHwnd"]);
        var dialogHwnd = (long)dlg["hwnd"]!;
        var list = await c.Ok("window_list", s.Args(lease: false));
        Assert.Contains(list["windows"]!.AsArray(), w => (long)w!["hwnd"]! == dialogHwnd);

        var tree = (await c.Ok("window_list", s.Args(new JsonObject { ["hwnd"] = dialogHwnd, ["tree"] = true }, lease: false)))["tree"]!.AsArray();
        var edit = tree.First(n => (string?)n!["role"] == "Edit" && tree.Any(p => (string?)p!["id"] == (string?)n["parentId"] && (string?)p!["role"] == "ComboBox"))!;
        var ok = tree.First(n => (string?)n!["role"] == "Button" && (int?)n["controlId"] == 1)!;
        await c.Ok("set_text", s.Args(new JsonObject { ["hwnd"] = dialogHwnd, ["nodeId"] = (string)edit["id"]!, ["text"] = pick }));
        var invoked = await c.Ok("invoke", s.Args(new JsonObject { ["hwnd"] = dialogHwnd, ["nodeId"] = (string)ok["id"]! }));
        Assert.Equal("win32-control", (string?)invoked["receipt"]!["route"]);
        var st = await FixtureSession.WaitState(app, x => x["chosenPath"] is not null || (string?)x["dialogResult"] == "Cancel", 15000);
        Assert.Equal(pick, (string?)st["chosenPath"], ignoreCase: true);
        Assert.NotNull(click["receipt"]);
    }

    private static async Task<long> CanvasHwnd(FixtureSession s, FixtureApp app)
    {
        var tree = (await s.C.Ok("window_list", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["tree"] = true }, lease: false)))["tree"]!.AsArray();
        return (long)tree.Single()!["hwnd"]!;
    }
}
