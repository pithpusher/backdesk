using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

/// <summary>UI Automation provider with Win32 fallback, receipt textDiff, and the viewer's snapshot mode.</summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class AccessibilityTests(DaemonFixture f)
{
    [Fact]
    public async Task Uia_tree_sees_windowless_parts_and_drives_text_and_invoke()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var r = await c.Ok("window_list", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["tree"] = true }, lease: false));
        Assert.Equal("uia", (string?)r["accessibility"]);
        var tree = r["tree"]!.AsArray().Select(n => n!.AsObject()).ToList();
        Assert.DoesNotContain(tree, n => (string?)n["role"] == "TitleBar");
        var comboOpen = tree.First(n => (long)n["hwnd"]! == 0 && (string?)n["role"] == "Button"); // the combo box's windowless drop-down button
        Assert.StartsWith("u", (string)comboOpen["id"]!, StringComparison.Ordinal);

        var controls = FixtureSession.ReadState(app)["controls"]!;
        var name = "h" + (long)controls["nameBox"]!;
        var set = await c.Ok("set_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = name, ["text"] = "hello" }));
        Assert.Equal("win32", (string?)set["receipt"]!["accessibility"]); // edit-class window: WM_SETTEXT (UIA SetValue costs about 2 s here)
        Assert.Equal("length 0 -> 5", (string?)set["receipt"]!["observed"]!["textDiff"]);
        await FixtureSession.WaitState(app, x => (string?)x["name"] == "hello");
        var city = await c.Ok("set_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["cityBox"]!, ["text"] = "Bergen" }));
        Assert.Equal("uia", (string?)city["receipt"]!["accessibility"]); // editable combo box: UIA ValuePattern
        Assert.Equal("length 0 -> 6", (string?)city["receipt"]!["observed"]!["textDiff"]);
        await c.Ok("invoke", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["saveButton"]! }));
        await FixtureSession.WaitState(app, x => (int?)x["saves"] == 1);
        Assert.Equal("Bergen", (string?)JsonNode.Parse(await File.ReadAllTextAsync(app.OutPath))!["city"]);

        var agree = await c.Ok("invoke", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["agreeBox"]! }));
        Assert.Equal("win32", (string?)agree["receipt"]!["accessibility"]); // button-class window: posted BM_CLICK, never blocks
        await FixtureSession.WaitState(app, x => (bool?)x["agree"] == true);

        var open = await c.Ok("invoke", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = (string)comboOpen["id"]! }));
        Assert.Equal("uia", (string?)open["receipt"]!["accessibility"]);
        Assert.Equal("uia", (string?)open["receipt"]!["route"]);

        await c.Ok("click", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x"] = 5, ["y"] = 5 })); // close the drop-down
        var (nx, ny) = await s.Center(app, "notesBox");
        await s.Click(app.Hwnd, nx, ny);
        var typed = await c.Ok("type_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["text"] = "abc" }));
        Assert.Equal("length 0 -> 3", (string?)typed["receipt"]!["observed"]!["textDiff"]);
    }

    [Fact]
    public async Task Win32_accessibility_option_skips_uia()
    {
        await using var c = await f.Connect();
        var info = await c.Ok("session_start", new JsonObject { ["allowedApps"] = new JsonArray(f.FixtureExe), ["accessibility"] = "win32", ["desktop"] = "hidden" });
        var id = (string)info["sessionId"]!;
        var lease = (string)(await c.Ok("lease_acquire", new JsonObject { ["sessionId"] = id }))["leaseId"]!;
        var tag = Path.Combine(f.Work, "w32-" + Guid.NewGuid().ToString("N")[..6]);
        var launched = await c.Ok("app_launch", new JsonObject
        {
            ["sessionId"] = id, ["leaseId"] = lease, ["path"] = f.FixtureExe, ["args"] = new JsonArray("form", "--state", tag + ".state.json"),
        });
        var hwnd = (long)launched["window"]!["hwnd"]!;
        var r = await c.Ok("observe", new JsonObject { ["sessionId"] = id, ["hwnd"] = hwnd, ["includeImage"] = false, ["includeTree"] = true });
        Assert.Equal("win32", (string?)r["accessibility"]);
        Assert.All(r["tree"]!.AsArray(), n => Assert.NotEqual(0, (long)n!["hwnd"]!));
        await c.Ok("session_stop", new JsonObject { ["sessionId"] = id });
    }

    [Fact]
    public async Task Viewer_snapshot_shows_state_and_frame()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var (sx, sy) = await s.Center(app, "saveButton");
        await s.Click(app.Hwnd, sx, sy);
        var file = Path.Combine(f.Work, "viewer-" + Guid.NewGuid().ToString("N")[..6] + ".json");
        var (exit, _) = await f.RunCli("view", s.SessionId, "--snapshot", file);
        Assert.Equal(0, exit);
        var snap = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        Assert.Equal(s.SessionId, (string?)snap["sessionId"]);
        Assert.Equal("running", (string?)snap["state"]);
        Assert.Equal("desktop-tests", (string?)snap["leaseHolder"]);
        Assert.Equal("Backdesk Fixture Form", (string?)snap["activeWindow"]!["title"]);
        Assert.Equal("click", (string?)snap["lastReceipt"]!["operation"]);
        Assert.False(string.IsNullOrEmpty((string?)snap["machineId"]));
        var png = await File.ReadAllBytesAsync((string)snap["framePng"]!);
        Assert.Equal(0x89, png[0]);
    }
}
