using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Backdesk.Desktop.Tests;

/// <summary>`backdesk mcp` as a child process, driven by the official MCP C# client over stdio.</summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class McpTests(DaemonFixture f)
{
    private async Task<McpClient> Start(string name)
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = name,
            Command = f.BackdeskExe,
            Arguments = ["mcp"],
            EnvironmentVariables = f.Env(),
        });
        return await McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new Implementation { Name = name, Version = "1.0" } });
    }

    private static async Task<(bool IsError, JsonObject Json, CallToolResult Raw)> Call(McpClient c, string tool, JsonObject args, CancellationToken ct = default)
    {
        var dict = args.ToDictionary(p => p.Key, p => (object?)JsonSerializer.SerializeToElement(p.Value));
        var r = await c.CallToolAsync(tool, dict, cancellationToken: ct);
        var text = r.Content.OfType<TextContentBlock>().Last().Text;
        return (r.IsError == true, JsonNode.Parse(text)!.AsObject(), r);
    }

    private static async Task<JsonObject> Ok(McpClient c, string tool, JsonObject args)
    {
        var (err, json, _) = await Call(c, tool, args);
        Assert.False(err, tool + ": " + json.ToJsonString());
        return json;
    }

    private static async Task Refused(McpClient c, string code, string tool, JsonObject args)
    {
        var (err, json, _) = await Call(c, tool, args);
        Assert.True(err, tool + " should fail: " + json.ToJsonString());
        Assert.Equal(code, (string?)json["code"]);
    }

    private JsonObject Spec() => new()
    {
        ["allowedApps"] = new JsonArray(f.FixtureExe), ["readableFolders"] = new JsonArray(f.Work), ["writableFolders"] = new JsonArray(f.Work), ["idleSeconds"] = 120, ["desktop"] = "hidden",
    };

    private async Task<FixtureApp> Launch(McpClient c, string session, string lease, string mode)
    {
        var tag = mode + "-mcp-" + Guid.NewGuid().ToString("N")[..6];
        var state = Path.Combine(f.Work, tag + ".state.json");
        var output = Path.Combine(f.Work, tag + ".out.json");
        var r = await Ok(c, "app_launch", new JsonObject
        {
            ["sessionId"] = session, ["leaseId"] = lease, ["path"] = f.FixtureExe, ["args"] = new JsonArray(mode, "--state", state, "--out", output),
        });
        var app = new FixtureApp((int)r["pid"]!, (long)r["window"]!["hwnd"]!, state, output);
        await FixtureSession.WaitState(app, s => (bool?)s["ready"] == true);
        return app;
    }

    [Fact]
    public async Task Two_mcp_agents_each_complete_work_and_cannot_touch_the_other()
    {
        await using var a = await Start("agent-a");
        await using var b = await Start("agent-b");
        Assert.Contains("observe", a.ServerInstructions ?? "", StringComparison.OrdinalIgnoreCase);
        var tools = (await a.ListToolsAsync()).Select(t => t.Name).ToList();
        Assert.Contains("observe", tools);
        Assert.Contains("handoff_request", tools);
        Assert.DoesNotContain("takeover", tools);
        Assert.DoesNotContain("handback", tools);

        var sa = (string)(await Ok(a, "session_start", Spec()))["sessionId"]!;
        var sb = (string)(await Ok(b, "session_start", Spec()))["sessionId"]!;
        var la = await Ok(a, "lease_acquire", new JsonObject { ["sessionId"] = sa });
        Assert.Equal("agent-a", (string?)la["agentId"]);
        var leaseA = (string)la["leaseId"]!;
        var leaseB = (string)(await Ok(b, "lease_acquire", new JsonObject { ["sessionId"] = sb }))["leaseId"]!;

        var app = await Launch(a, sa, leaseA, "form");
        var (_, obs, raw) = await Call(a, "observe", new JsonObject { ["sessionId"] = sa, ["hwnd"] = app.Hwnd, ["includeTree"] = true });
        var image = Assert.Single(raw.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(0x89, image.DecodedData.Span[0]);
        Assert.Null(obs["image"]);
        var controls = FixtureSession.ReadState(app)["controls"]!;
        var tree = obs["tree"]!.AsArray();
        var name = tree.Single(n => (long)n!["hwnd"]! == (long)controls["nameBox"]!)!;
        var save = tree.Single(n => (long)n!["hwnd"]! == (long)controls["saveButton"]!)!["bounds"]!;
        await Ok(a, "set_text", new JsonObject { ["sessionId"] = sa, ["leaseId"] = leaseA, ["hwnd"] = app.Hwnd, ["nodeId"] = (string)name["id"]!, ["text"] = "from mcp" });
        await Ok(a, "click", new JsonObject
        {
            ["sessionId"] = sa, ["leaseId"] = leaseA, ["observationId"] = (string)obs["observation"]!["observationId"]!,
            ["x"] = (int)save["x"]! + (int)save["width"]! / 2, ["y"] = (int)save["y"]! + (int)save["height"]! / 2,
        });
        await FixtureSession.WaitState(app, s => (int?)s["saves"] == 1);
        Assert.Equal("from mcp", (string?)JsonNode.Parse(await File.ReadAllTextAsync(app.OutPath))!["name"]);

        await Refused(b, "lease_held_by_other", "lease_acquire", new JsonObject { ["sessionId"] = sa });
        await Refused(b, "lease_held_by_other", "click", new JsonObject { ["sessionId"] = sa, ["leaseId"] = leaseA, ["hwnd"] = app.Hwnd, ["x"] = 5, ["y"] = 5 });
        await Refused(a, "lease_held_by_other", "lease_acquire", new JsonObject { ["sessionId"] = sb });
        await Refused(b, "target_not_in_session", "click", new JsonObject { ["sessionId"] = sb, ["leaseId"] = leaseB, ["hwnd"] = app.Hwnd, ["x"] = 5, ["y"] = 5 });

        await a.DisposeAsync(); // stdin closes: the MCP process exits and the daemon releases agent-a's lease
        JsonObject info = [];
        for (var i = 0; i < 50; i++)
        {
            info = await Ok(b, "session_inspect", new JsonObject { ["sessionId"] = sa });
            if (info["leaseHolder"] is null)
            {
                break;
            }

            await Task.Delay(100);
        }

        Assert.Null(info["leaseHolder"]);
        await Ok(b, "session_stop", new JsonObject { ["sessionId"] = sa });
        await Ok(b, "session_stop", new JsonObject { ["sessionId"] = sb });
    }

    [Fact]
    public async Task Mcp_cancel_during_drag_releases_the_button()
    {
        await using var a = await Start("agent-cancel");
        var s = (string)(await Ok(a, "session_start", Spec()))["sessionId"]!;
        var lease = (string)(await Ok(a, "lease_acquire", new JsonObject { ["sessionId"] = s }))["leaseId"]!;
        var app = await Launch(a, s, lease, "canvas");
        var tree = (await Ok(a, "window_list", new JsonObject { ["sessionId"] = s, ["hwnd"] = app.Hwnd, ["tree"] = true }))["tree"]!.AsArray();
        var b = tree.Single()!["bounds"]!;
        var (bx, by) = ((int)b["x"]!, (int)b["y"]!);
        using var cts = new CancellationTokenSource();
        var drag = Call(a, "drag", new JsonObject
        {
            ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = app.Hwnd, ["x1"] = bx + 10, ["y1"] = by + 10, ["x2"] = bx + 300, ["y2"] = by + 200,
            ["steps"] = 300, ["stepDelayMs"] = 20,
        }, cts.Token);
        await FixtureSession.WaitState(app, x => x["strokes"]?.AsArray().Count == 1 && x["strokes"]![0]!["points"]!.AsArray().Count > 3);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drag);
        var st = await FixtureSession.WaitState(app, x => (bool?)x["strokes"]![0]!["open"] == false);
        Assert.True(st["strokes"]![0]!["points"]!.AsArray().Count < 250, "the drag stopped early");
        Assert.NotEmpty(FixtureSession.Events(st, "WM_LBUTTONUP"));
        await Ok(a, "drag", new JsonObject
        {
            ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = app.Hwnd, ["x1"] = bx + 20, ["y1"] = by + 20, ["x2"] = bx + 60, ["y2"] = by + 30, ["steps"] = 4,
        });
        await Ok(a, "session_stop", new JsonObject { ["sessionId"] = s });
    }
}
