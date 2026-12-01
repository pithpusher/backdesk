using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Backdesk.Desktop.Tests;

/// <summary>
/// Geometry on the hidden desktop without touching the human's display settings: windows partly off the primary monitor,
/// at negative coordinates, occluded, and apps declaring other DPI awareness. True mixed-DPI monitors are not covered.
/// </summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class GeometryTests(DaemonFixture f, ITestOutputHelper output)
{
    [Fact]
    public async Task Control_beyond_the_right_edge_of_the_primary_monitor_is_clicked()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        var screenWidth = GetSystemMetrics(0);
        HostWin32.PlaceOnDesktop(s.DesktopName, app.Hwnd, screenWidth - 200, 100);
        var (lx, ly) = await s.Center(app, "longButton");
        var r = HostWin32.WindowRect(app.Hwnd);
        Assert.True(r.Left + lx > screenWidth, "the long-task button is beyond the monitor edge");
        var obs = await c.Ok("observe", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["includeImage"] = false }, lease: false));
        Assert.Equal(r.Right - r.Left, (int)obs["frame"]!["width"]!);
        await s.Click(app.Hwnd, lx, ly, (string)obs["observation"]!["observationId"]!);
        await FixtureSession.WaitState(app, x => ((string?)x["progress"])?.StartsWith("Working", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Window_at_negative_coordinates_is_captured_and_typed_into()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form");
        HostWin32.PlaceOnDesktop(s.DesktopName, app.Hwnd, -300, -100);
        Assert.True(HostWin32.WindowRect(app.Hwnd).Left < 0);
        var obs = await s.Observe(app.Hwnd);
        var (nx, ny) = await s.Center(app, "nameBox");
        await s.Click(app.Hwnd, nx, ny, obs);
        await c.Ok("type_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["text"] = "negative" }));
        await FixtureSession.WaitState(app, x => (string?)x["name"] == "negative");
        var desk = await c.Ok("observe", s.Args(new JsonObject { ["includeImage"] = false }, lease: false));
        Assert.Contains(desk["frame"]!["diagnostics"]!["windows"]!.AsArray(), w => (long)w!["hwnd"]! == app.Hwnd && w["route"] is not null);
    }

    [Fact]
    public async Task Occluded_window_is_captured_and_clicked_without_reaching_the_window_on_top()
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var below = await s.Launch("form");
        var above = await s.Launch("form");
        HostWin32.PlaceOnDesktop(s.DesktopName, below.Hwnd, 60, 60);
        HostWin32.PlaceOnDesktop(s.DesktopName, above.Hwnd, 60, 60, top: true);
        var top = (await c.Ok("window_list", s.Args(lease: false)))["windows"]!.AsArray()[0]!;
        Assert.Equal(above.Hwnd, (long)top["hwnd"]!);
        var obs = await s.Observe(below.Hwnd);
        var (sx, sy) = await s.Center(below, "saveButton");
        await s.Click(below.Hwnd, sx, sy, obs);
        var order = (await c.Ok("window_list", s.Args(lease: false)))["windows"]!.AsArray();
        Assert.Equal(below.Hwnd, (long)order[0]!["hwnd"]!); // like a real click, the clicked window came to the front of the agent desktop
        await FixtureSession.WaitState(below, x => (int?)x["saves"] == 1);
        Assert.Null(FixtureSession.ReadState(above)["saves"]);
    }

    [Theory]
    [InlineData("system")]
    [InlineData("unaware")]
    [InlineData("pmv2")]
    public async Task Coordinates_land_on_the_control_whatever_the_app_dpi_awareness(string dpi)
    {
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c);
        var app = await s.Launch("form", "--dpi", dpi);
        output.WriteLine($"system DPI {HostWin32.SystemDpi()}, fixture --dpi {dpi}");
        var obs = await s.Observe(app.Hwnd);
        var (sx, sy) = await s.Center(app, "saveButton");
        var click = await s.Click(app.Hwnd, sx, sy, obs);
        Assert.Equal((long)FixtureSession.ReadState(app)["controls"]!["saveButton"]!, (long?)click["receipt"]!["target"]!["hwnd"]);
        await FixtureSession.WaitState(app, x => (int?)x["saves"] == 1);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
