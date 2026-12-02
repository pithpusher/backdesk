using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Core.Tests;

public sealed class WorkflowTests : IAsyncDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeBackend _backend = new();
    private readonly Broker _broker;

    public WorkflowTests() => _broker = new Broker(_backend.AsSet(), new BrokerOptions(_dir.Path, "m"), new FakeClock());

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync();
        _dir.Dispose();
    }

    private async Task<JsonNode> Ok(string op, JsonObject args)
    {
        var r = await _broker.HandleAsync("c1", op, args, CancellationToken.None);
        Assert.True((bool?)r["ok"], r.ToJsonString());
        return r["result"]!;
    }

    private async Task<JsonObject> Fail(string code, string op, JsonObject args)
    {
        var r = await _broker.HandleAsync("c1", op, args, CancellationToken.None);
        Assert.False((bool?)r["ok"], r.ToJsonString());
        Assert.Equal(code, (string?)r["error"]!["code"]);
        return r["error"]!.AsObject();
    }

    private async Task<(string S, string L)> Start()
    {
        var s = (string)(await Ok("session_start", new JsonObject { ["settleMs"] = 0 }))["sessionId"]!;
        var l = (string)(await Ok("lease_acquire", new JsonObject { ["sessionId"] = s }))["leaseId"]!;
        _backend.AddWindow(s, 10, "Form", new PixelRect(100, 100, 200, 100));
        return (s, l);
    }

    private async Task RecordSample(string s, string l)
    {
        await Ok("workflow_record_start", new JsonObject { ["sessionId"] = s, ["name"] = "fill-form", ["description"] = "Fill the form" });
        JsonObject Act(JsonObject extra)
        {
            extra["sessionId"] = s;
            extra["leaseId"] = l;
            extra["hwnd"] = 10;
            return extra;
        }

        await Ok("set_text", Act(new JsonObject { ["nodeId"] = "n1", ["text"] = "secret customer" }));
        await Ok("click", Act(new JsonObject { ["x"] = 150, ["y"] = 80 })); // no control there: a fraction of the window
        await Ok("type_text", Act(new JsonObject { ["text"] = "fixed note" }));
        await Ok("key", Act(new JsonObject { ["key"] = "enter" }));
        await Ok("observe", new JsonObject { ["sessionId"] = s, ["hwnd"] = 10, ["includeImage"] = false }); // not recorded
    }

    [Fact]
    public async Task Recording_saves_steps_params_and_literals_but_not_param_text()
    {
        var (s, l) = await Start();
        await RecordSample(s, l);
        var saved = await Ok("workflow_record_stop", new JsonObject
        {
            ["sessionId"] = s, ["params"] = new JsonObject { ["text1"] = "customer" }, ["literals"] = new JsonArray("text2"),
        });

        Assert.Equal(4, (int?)saved["steps"]);
        Assert.Equal(["customer"], saved["params"]!.AsArray().Select(p => (string)p!));
        var file = File.ReadAllText((string)saved["path"]!);
        Assert.DoesNotContain("secret customer", file, StringComparison.Ordinal);
        Assert.Contains("fixed note", file, StringComparison.Ordinal);
        var doc = JsonNode.Parse(file)!.AsObject();
        var steps = doc["steps"]!.AsArray();
        Assert.Equal(["set_text", "click", "type_text", "key"], steps.Select(x => (string)x!["op"]!));
        Assert.Equal("Edit", (string?)steps[0]!["control"]!["role"]);
        Assert.Equal(200, (int?)steps[1]!["window"]!["width"]);
        Assert.Equal(96, (int?)steps[1]!["window"]!["dpi"]);
        Assert.Null(steps[1]!["at"]!["control"]);

        var list = (await Ok("workflow_list", []))["workflows"]!.AsArray();
        Assert.Equal("fill-form", (string?)Assert.Single(list)!["name"]);
    }

    [Fact]
    public async Task Replay_finds_targets_again_and_scales_points_to_a_resized_window()
    {
        var (s, l) = await Start();
        await RecordSample(s, l);
        await Ok("workflow_record_stop", new JsonObject { ["sessionId"] = s, ["params"] = new JsonObject { ["text1"] = "customer" } });

        // the window moved and doubled in size, and has a new handle
        _backend.Windows[s].Clear();
        _backend.AddWindow(s, 20, "Form", new PixelRect(0, 0, 400, 200));
        _backend.Calls.Clear();
        await Fail(ErrorCodes.InvalidArgument, "workflow_run", new JsonObject { ["sessionId"] = s, ["leaseId"] = l, ["name"] = "fill-form" });

        var r = await Ok("workflow_run", new JsonObject
        {
            ["sessionId"] = s, ["leaseId"] = l, ["name"] = "fill-form",
            ["params"] = new JsonObject { ["customer"] = "Acme", ["text2"] = "note" },
        });
        Assert.Equal(4, (int?)r["completed"]);
        Assert.Equal(["settext:n1", "click:301,161:Left", "type:4", "key:enter"], _backend.Calls.Where(c => !c.StartsWith("releaseAll", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Replay_stops_at_a_step_whose_window_is_missing()
    {
        var (s, l) = await Start();
        await RecordSample(s, l);
        await Ok("workflow_record_stop", new JsonObject { ["sessionId"] = s, ["literals"] = new JsonArray("text1", "text2") });
        _backend.Windows[s].Clear();

        var err = await Fail(ErrorCodes.WorkflowStepFailed, "workflow_run",
            new JsonObject { ["sessionId"] = s, ["leaseId"] = l, ["name"] = "fill-form", ["stepTimeoutMs"] = 0 });
        Assert.Equal(0, (int?)err["details"]!["completed"]);
        Assert.Equal(ErrorCodes.WaitTimeout, (string?)err["details"]!["cause"]!["code"]);
    }

    [Fact]
    public async Task Text_held_by_an_edit_never_reaches_the_file_through_its_locator()
    {
        var (s, l) = await Start();
        await Ok("workflow_record_start", new JsonObject { ["sessionId"] = s, ["name"] = "edit-click" });
        // the fake tree's Edit n1 is named by its content ("hello world"), as Win32 edits are
        await Ok("click", new JsonObject { ["sessionId"] = s, ["leaseId"] = l, ["hwnd"] = 10, ["x"] = 5, ["y"] = 5 });
        await Ok("set_text", new JsonObject { ["sessionId"] = s, ["leaseId"] = l, ["hwnd"] = 10, ["nodeId"] = "n1", ["text"] = "x" });
        var saved = await Ok("workflow_record_stop", new JsonObject { ["sessionId"] = s });
        var file = File.ReadAllText((string)saved["path"]!);
        Assert.DoesNotContain("hello world", file, StringComparison.Ordinal);

        _backend.Calls.Clear();
        await Ok("workflow_run", new JsonObject
        {
            ["sessionId"] = s, ["leaseId"] = l, ["name"] = "edit-click", ["params"] = new JsonObject { ["text1"] = "y" },
        });
        Assert.Equal(["click:5,5:Left", "settext:n1"], _backend.Calls.Where(c => !c.StartsWith("releaseAll", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Damaged_files_fail_their_step_and_do_not_break_the_list()
    {
        var (s, l) = await Start();
        var dir = Path.Combine(_dir.Path, "workflows");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "broken.json"), """{"name":"broken","params":[],"steps":[null,{"op":"click","window":{"class":"FakeClass","title":"Form"},"at":{"fx":"oops"}}]}""");
        File.WriteAllText(Path.Combine(dir, "not json.json"), "{");

        var list = (await Ok("workflow_list", []))["workflows"]!.AsArray();
        Assert.Equal(2, list.Count);
        Assert.Contains(list, w => (string?)w!["name"] == "not json" && w["error"] is not null);

        var err = await Fail(ErrorCodes.WorkflowStepFailed, "workflow_run", new JsonObject { ["sessionId"] = s, ["leaseId"] = l, ["name"] = "broken" });
        Assert.Equal(ErrorCodes.InvalidArgument, (string?)err["details"]!["cause"]!["code"]);
        await Fail(ErrorCodes.InvalidArgument, "workflow_record_start", new JsonObject { ["sessionId"] = s, ["name"] = "abc\n" });
    }

    [Fact]
    public async Task History_range_saves_as_a_workflow_and_runs_are_counted()
    {
        var (s, l) = await Start();
        JsonObject Act(JsonObject extra)
        {
            extra["sessionId"] = s;
            extra["leaseId"] = l;
            extra["hwnd"] = 10;
            return extra;
        }

        await Ok("key", Act(new JsonObject { ["key"] = "escape" })); // a wrong turn, left out of the range
        await Ok("set_text", Act(new JsonObject { ["nodeId"] = "n1", ["text"] = "Acme" }));
        await Ok("key", Act(new JsonObject { ["key"] = "enter" }));
        var history = (await Ok("workflow_history", new JsonObject { ["sessionId"] = s }))["steps"]!.AsArray();
        Assert.Equal([1, 2, 3], history.Select(h => (int)h!["step"]!));
        Assert.Equal("text1", (string?)history[1]!["param"]);
        Assert.DoesNotContain("Acme", history.ToJsonString(), StringComparison.Ordinal);

        var saved = await Ok("workflow_save", new JsonObject
        {
            ["sessionId"] = s, ["name"] = "enter-customer", ["description"] = "Type a customer and confirm",
            ["fromStep"] = 2, ["toStep"] = 3, ["params"] = new JsonObject { ["text1"] = "customer" },
        });
        Assert.Equal(2, (int?)saved["steps"]);
        Assert.DoesNotContain("Acme", File.ReadAllText((string)saved["path"]!), StringComparison.Ordinal);
        await Fail(ErrorCodes.InvalidArgument, "workflow_save", new JsonObject
        {
            ["sessionId"] = s, ["name"] = "x", ["description"] = "d", ["fromStep"] = 50, ["toStep"] = 60,
        });

        _backend.Calls.Clear();
        await Ok("workflow_run", new JsonObject { ["sessionId"] = s, ["leaseId"] = l, ["name"] = "enter-customer", ["params"] = new JsonObject { ["customer"] = "B" } });
        Assert.Equal(["settext:n1", "key:enter"], _backend.Calls.Where(c => !c.StartsWith("releaseAll", StringComparison.Ordinal)));
        _backend.Windows[s].Clear();
        await Fail(ErrorCodes.WorkflowStepFailed, "workflow_run", new JsonObject
        {
            ["sessionId"] = s, ["leaseId"] = l, ["name"] = "enter-customer", ["params"] = new JsonObject { ["customer"] = "B" }, ["stepTimeoutMs"] = 0,
        });
        var entry = (await Ok("workflow_list", []))["workflows"]!.AsArray().Single()!;
        Assert.Equal(2, (int?)entry["runs"]);
        Assert.Equal(1, (int?)entry["failures"]);
        Assert.StartsWith("failed at step 1", (string?)entry["lastResult"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task History_keeps_the_last_200_steps_and_can_be_turned_off()
    {
        var (s, l) = await Start();
        for (var i = 0; i < 205; i++)
        {
            await Ok("key", new JsonObject { ["sessionId"] = s, ["leaseId"] = l, ["hwnd"] = 10, ["key"] = "a" });
        }

        var steps = (await Ok("workflow_history", new JsonObject { ["sessionId"] = s, ["last"] = 200 }))["steps"]!.AsArray();
        Assert.Equal(200, steps.Count);
        Assert.Equal(6, (int?)steps[0]!["step"]);

        var off = (string)(await Ok("session_start", new JsonObject { ["history"] = false }))["sessionId"]!;
        await Fail(ErrorCodes.InvalidArgument, "workflow_history", new JsonObject { ["sessionId"] = off });
    }

    [Fact]
    public async Task Bad_names_unknown_workflows_and_empty_recordings_are_rejected()
    {
        var (s, _) = await Start();
        await Fail(ErrorCodes.InvalidArgument, "workflow_record_start", new JsonObject { ["sessionId"] = s, ["name"] = "../evil" });
        await Fail(ErrorCodes.WorkflowNotFound, "workflow_delete", new JsonObject { ["name"] = "nope" });
        await Ok("workflow_record_start", new JsonObject { ["sessionId"] = s, ["name"] = "empty" });
        await Fail(ErrorCodes.InvalidArgument, "workflow_record_stop", new JsonObject { ["sessionId"] = s });
        await Fail(ErrorCodes.InvalidArgument, "workflow_record_stop", new JsonObject { ["sessionId"] = s }); // no longer recording
    }
}
