using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

public sealed record FixtureApp(int Pid, long Hwnd, string StatePath, string OutPath);

/// <summary>A session (with lease) on a held connection, plus helpers to launch fixtures and read their state.</summary>
public sealed class FixtureSession : IAsyncDisposable
{
    private readonly DaemonFixture _f;

    private FixtureSession(DaemonFixture f, HoldClient c, string id, string lease, string desktop)
    {
        _f = f;
        C = c;
        SessionId = id;
        LeaseId = lease;
        DesktopName = desktop;
    }

    public HoldClient C { get; }

    public string SessionId { get; }

    public string LeaseId { get; private set; }

    public string DesktopName { get; }

    public static async Task<FixtureSession> StartAsync(DaemonFixture f, HoldClient c, bool allowFixture = true, int idleSeconds = 60, string desktop = "hidden")
    {
        var spec = new JsonObject
        {
            ["allowedApps"] = allowFixture ? new JsonArray(f.FixtureExe) : new JsonArray(),
            ["readableFolders"] = new JsonArray(f.Work),
            ["writableFolders"] = new JsonArray(f.Work),
            ["idleSeconds"] = idleSeconds,
            ["desktop"] = desktop,
        };
        var info = await c.Ok("session_start", spec);
        var id = (string)info["sessionId"]!;
        var lease = await c.Ok("lease_acquire", new JsonObject { ["sessionId"] = id, ["agentId"] = "desktop-tests" });
        return new FixtureSession(f, c, id, (string)lease["leaseId"]!, (string)info["desktopName"]!);
    }

    public JsonObject Args(JsonObject? extra = null, bool lease = true)
    {
        var a = new JsonObject { ["sessionId"] = SessionId };
        if (lease)
        {
            a["leaseId"] = LeaseId;
        }

        foreach (var (k, v) in extra ?? [])
        {
            a[k] = v?.DeepClone();
        }

        return a;
    }

    public async Task Reacquire()
    {
        var lease = await C.Ok("lease_acquire", Args(new JsonObject { ["agentId"] = "desktop-tests" }, lease: false));
        LeaseId = (string)lease["leaseId"]!;
    }

    public async Task<FixtureApp> Launch(string mode, params string[] extra)
    {
        var tag = mode + "-" + Guid.NewGuid().ToString("N")[..6];
        var state = Path.Combine(_f.Work, tag + ".state.json");
        var output = Path.Combine(_f.Work, tag + ".out.json");
        var r = await C.Ok("app_launch", Args(new JsonObject
        {
            ["path"] = _f.FixtureExe,
            ["args"] = new JsonArray([.. ((string[])[mode, "--state", state, "--out", output, .. extra]).Select(a => (JsonNode)a)]),
        }));
        Assert.NotNull(r["window"]);
        var app = new FixtureApp((int)r["pid"]!, (long)r["window"]!["hwnd"]!, state, output);
        await WaitState(app, s => (bool?)s["ready"] == true);
        return app;
    }

    public static JsonObject ReadState(FixtureApp app)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                return JsonNode.Parse(File.ReadAllText(app.StatePath))!.AsObject();
            }
            catch (Exception e) when (i < 50 && e is IOException or JsonException or UnauthorizedAccessException)
            {
                Thread.Sleep(40);
            }
        }
    }

    public static async Task<JsonObject> WaitState(FixtureApp app, Func<JsonObject, bool> condition, int timeoutMs = 10000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        JsonObject? last = null;
        while (DateTime.UtcNow < until)
        {
            if (File.Exists(app.StatePath))
            {
                last = ReadState(app);
                if (condition(last))
                {
                    return last;
                }
            }

            await Task.Delay(100);
        }

        Assert.Fail("Fixture state condition not met. Last state: " + last?.ToJsonString());
        return null!;
    }

    /// <summary>Control tree node for a child hwnd (bounds in window-px).</summary>
    public async Task<JsonObject> Node(long top, long child)
    {
        var r = await C.Ok("window_list", Args(new JsonObject { ["hwnd"] = top, ["tree"] = true }, lease: false));
        Assert.Equal("available", (string?)r["uia"]);
        return r["tree"]!.AsArray().Select(n => n!.AsObject()).Single(n => (long)n["hwnd"]! == child);
    }

    public async Task<(int X, int Y)> Center(FixtureApp app, string controlName)
    {
        var child = (long)ReadState(app)["controls"]![controlName]!;
        var b = (await Node(app.Hwnd, child))["bounds"]!;
        return ((int)b["x"]! + (int)b["width"]! / 2, (int)b["y"]! + (int)b["height"]! / 2);
    }

    public static List<JsonObject> Events(JsonObject state, string type) =>
        [.. state["events"]!.AsArray().Select(e => e!.AsObject()).Where(e => (string?)e["type"] == type)];

    public async Task<string> Observe(long hwnd)
    {
        var r = await C.Ok("observe", Args(new JsonObject { ["hwnd"] = hwnd, ["includeImage"] = false }, lease: false));
        return (string)r["observation"]!["observationId"]!;
    }

    public async Task<JsonNode> Click(long hwnd, int x, int y, string? observationId = null)
    {
        var a = Args(new JsonObject { ["x"] = x, ["y"] = y });
        if (observationId is null)
        {
            a["hwnd"] = hwnd;
        }
        else
        {
            a["observationId"] = observationId;
        }

        return await C.Ok("click", a);
    }

    public async ValueTask DisposeAsync()
    {
        await C.Send("session_stop", Args(lease: false));
    }
}
