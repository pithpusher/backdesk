using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Backdesk.Desktop.Tests;

[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class IsolationTests(DaemonFixture f, ITestOutputHelper output)
{
    [Theory]
    [InlineData("hidden")]
    [InlineData("visible")]
    public async Task Hundred_mixed_operations_send_nothing_to_the_host(string desktop)
    {
        var sentinel = await StartSentinel();
        await using var c = await f.Connect();
        await using var s = await FixtureSession.StartAsync(f, c, desktop: desktop);
        var app = await s.Launch("form");
        var (nx, ny) = await s.Center(app, "nameBox");
        var (tx, ty) = await s.Center(app, "notesBox");
        var cityNode = "h" + (long)FixtureSession.ReadState(app)["controls"]!["cityBox"]!; // set_text on a combo box takes the UI Automation route

        var fgBefore = HostWin32.Foreground();
        var hostBefore = HostWin32.VisibleWindows();
        var latencies = new Dictionary<string, List<double>>();
        var (fgChanges, cursorMoves) = (0, 0);
        var (fg, cursor) = (fgBefore, HostWin32.Cursor());
        var injectedByOp = new Dictionary<string, int>();
        var injected = Injected(sentinel.App);
        for (var i = 0; i < 100; i++)
        {
            var (op, args) = (i % 7) switch
            {
                0 => ("observe", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["includeImage"] = false }, lease: false)),
                1 => ("click", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x"] = nx, ["y"] = ny })),
                2 => ("type_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["text"] = "ab" })),
                3 => ("key", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["key"] = "end", ["modifiers"] = new JsonArray("shift") })),
                4 => ("scroll", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x"] = tx, ["y"] = ty, ["dy"] = -1 })),
                5 => ("set_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = cityNode, ["text"] = "uia " + i })),
                _ => ("drag", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["x1"] = tx - 40, ["y1"] = ty, ["x2"] = tx + 40, ["y2"] = ty, ["steps"] = 3 })),
            };
            var sw = Stopwatch.StartNew();
            await c.Ok(op, args);
            (latencies.TryGetValue(op, out var l) ? l : latencies[op] = []).Add(sw.Elapsed.TotalMilliseconds);
            if (HostWin32.Foreground() is var nowFg && nowFg != fg)
            {
                (fgChanges, fg) = (fgChanges + 1, nowFg);
            }

            if (HostWin32.Cursor() is var nowCursor && nowCursor != cursor)
            {
                (cursorMoves, cursor) = (cursorMoves + 1, nowCursor);
            }

            await Task.Delay(250); // let the sentinel publish, so an injected event can be attributed to the op before it
            var nowInjected = Injected(sentinel.App);
            injectedByOp[op] = injectedByOp.GetValueOrDefault(op) + nowInjected - injected;
            injected = nowInjected;
        }

        await Task.Delay(500); // the sentinel publishes hook counters every 200 ms
        var fgAfter = HostWin32.Foreground();
        var hostAfter = HostWin32.VisibleWindows();
        var sentinelState = FixtureSession.ReadState(sentinel.App);
        var counters = new Counters(
            (int?)sentinelState["inputEvents"] ?? -1, (int?)sentinelState["injectedKeyboard"] ?? -1, (int?)sentinelState["injectedMouse"] ?? -1,
            fgChanges, cursorMoves);
        var minimizedChanges = hostBefore.Join(hostAfter, b => b.Hwnd, a => a.Hwnd, (b, a) => (b, a))
            .Where(p => p.b.Minimized != p.a.Minimized).Select(p => p.a.Title).ToList();
        var leaked = hostAfter.Where(w => w.Title.StartsWith("Backdesk Fixture", StringComparison.Ordinal)).ToList();
        output.WriteLine($"foreground before={fgBefore} after={fgAfter}; {counters}; minimized changes={minimizedChanges.Count}");
        output.WriteLine("injected events seen after each op type: " + string.Join(", ", injectedByOp.Select(p => $"{p.Key}={p.Value}")));
        WriteBench(desktop, latencies, counters, fgBefore, fgAfter, minimizedChanges.Count, injectedByOp);

        Assert.Equal(0, counters.InjectedKeyboard); // whole host desktop, from the low-level hooks
        Assert.Equal(0, counters.InjectedMouse);
        Assert.Equal(0, counters.SentinelMessages);
        if (desktop == "hidden")
        {
            Assert.Empty(leaked);
        }
        else
        {
            Assert.Contains(leaked, w => w.Hwnd == app.Hwnd); // visible mode: the app is on the host desktop by design
        }

        Assert.Empty(minimizedChanges);
        if (fgChanges > 0 || cursorMoves > 0)
        {
            // Reported, not asserted: the human uses this PC during the run. No injected input was seen, so these are theirs.
            output.WriteLine($"Human activity during the run: {fgChanges} foreground changes, {cursorMoves} cursor movements (no injected events).");
        }

        Assert.Contains((await c.Ok("window_list", s.Args(lease: false)))["windows"]!.AsArray(), w => (long)w!["hwnd"]! == app.Hwnd);
        DaemonFixture.Kill(sentinel.Process);
    }

    private async Task<(Process Process, FixtureApp App)> StartSentinel()
    {
        var state = Path.Combine(f.Work, "sentinel-" + Guid.NewGuid().ToString("N")[..6] + ".state.json");
        var psi = new ProcessStartInfo(f.FixtureExe) { UseShellExecute = false };
        psi.ArgumentList.Add("sentinel");
        psi.ArgumentList.Add("--state");
        psi.ArgumentList.Add(state);
        var p = Process.Start(psi)!;
        f.HostProcesses.Add(p);
        var app = new FixtureApp(p.Id, 0, state, "");
        var ready = await FixtureSession.WaitState(app, x => (bool?)x["ready"] == true && x["inputEvents"] is not null && x["injectedMouse"] is not null);
        Assert.True((bool?)ready["hooksInstalled"], "the sentinel could not install its low-level hooks");
        return (p, app);
    }

    /// <summary>Detector self-check without sending host input: the hook's flag filter on synthetic hook structs.</summary>
    [Fact]
    public void Injected_flag_filter_counts_only_injected_events()
    {
        var buf = Marshal.AllocHGlobal(64);
        try
        {
            void Flags(int offset, uint flags)
            {
                for (var i = 0; i < 64; i += 4)
                {
                    Marshal.WriteInt32(buf, i, 0);
                }

                Marshal.WriteInt32(buf, offset, (int)flags);
            }

            Flags(8, 0x10); // KBDLLHOOKSTRUCT.flags = LLKHF_INJECTED
            Assert.True(Backdesk.Fixtures.InjectedInput.IsInjectedKeyboard(buf));
            Flags(8, 0x10 | 0x02); // plus LLKHF_LOWER_IL_INJECTED
            Assert.True(Backdesk.Fixtures.InjectedInput.IsInjectedKeyboard(buf));
            Flags(8, 0x01 | 0x20 | 0x80); // extended, alt down, key up: real keyboard
            Assert.False(Backdesk.Fixtures.InjectedInput.IsInjectedKeyboard(buf));

            Flags(12, 0x01); // MSLLHOOKSTRUCT.flags = LLMHF_INJECTED
            Assert.True(Backdesk.Fixtures.InjectedInput.IsInjectedMouse(buf));
            Flags(12, 0);
            Assert.False(Backdesk.Fixtures.InjectedInput.IsInjectedMouse(buf));
            Flags(8, 0x01); // a value in another field must not count as the mouse flag
            Assert.False(Backdesk.Fixtures.InjectedInput.IsInjectedMouse(buf));
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private sealed record Counters(int SentinelMessages, int InjectedKeyboard, int InjectedMouse, int ForegroundChanges, int CursorMoves);

    private static int Injected(FixtureApp sentinel)
    {
        var st = FixtureSession.ReadState(sentinel);
        return ((int?)st["injectedKeyboard"] ?? 0) + ((int?)st["injectedMouse"] ?? 0);
    }

    private void WriteBench(string desktop, Dictionary<string, List<double>> latencies, Counters counters, long fgBefore, long fgAfter, int minimizedChanges,
        Dictionary<string, int> injectedByOp)
    {
        static double Pct(List<double> v, double p)
        {
            var sorted = v.Order().ToList();
            return Math.Round(sorted[(int)Math.Min(sorted.Count - 1, Math.Ceiling(p * sorted.Count) - 1)], 1);
        }

        var all = latencies.Values.SelectMany(v => v).ToList();
        var perOp = new JsonObject();
        foreach (var (op, v) in latencies)
        {
            perOp[op] = new JsonObject { ["count"] = v.Count, ["p50Ms"] = Pct(v, 0.5), ["p95Ms"] = Pct(v, 0.95), ["samplesMs"] = new JsonArray([.. v.Select(x => (JsonNode)Math.Round(x, 1))]) };
        }

        var report = new JsonObject
        {
            ["at"] = DateTimeOffset.UtcNow,
            ["desktop"] = desktop,
            ["operations"] = all.Count,
            ["p50Ms"] = Pct(all, 0.5),
            ["p95Ms"] = Pct(all, 0.95),
            ["perOperation"] = perOp,
            ["sentinelInputEvents"] = counters.SentinelMessages,
            ["injectedKeyboardEvents"] = counters.InjectedKeyboard,
            ["injectedMouseEvents"] = counters.InjectedMouse,
            ["injectedEventsAfterOp"] = new JsonObject([.. injectedByOp.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))]),
            ["humanForegroundChanges"] = counters.ForegroundChanges,
            ["humanCursorMoves"] = counters.CursorMoves,
            ["hostForegroundChanged"] = fgBefore != fgAfter,
            ["hostMinimizedStateChanges"] = minimizedChanges,
        };
        var dir = Path.Combine(f.RepoRoot, "artifacts", "bench");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, desktop == "hidden" ? "isolation-run.json" : $"isolation-run-{desktop}.json"), report.ToJsonString(new() { WriteIndented = true }));
    }
}
