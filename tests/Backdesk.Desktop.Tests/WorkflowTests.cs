using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

/// <summary>A workflow recorded in one session replays in a fresh one against a new app instance, with new params.</summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class WorkflowTests(DaemonFixture f)
{
    [Fact]
    public async Task Recorded_form_fill_replays_in_a_new_session_with_new_params()
    {
        var name = "test-form-" + Guid.NewGuid().ToString("N")[..6];
        await using var c = await f.Connect();
        FixtureApp app;
        await using (var rec = await FixtureSession.StartAsync(f, c))
        {
            await c.Ok("workflow_record_start", rec.Args(new JsonObject { ["name"] = name }, lease: false));
            app = await rec.Launch("form");
            var controls = FixtureSession.ReadState(app)["controls"]!;
            await c.Ok("set_text", rec.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["nameBox"]!, ["text"] = "hello" }));
            await c.Ok("set_text", rec.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["cityBox"]!, ["text"] = "Bergen" }));
            var tree = (await c.Ok("window_list", rec.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["tree"] = true }, lease: false)))["tree"]!.AsArray();
            var agree = tree.First(n => (string?)n!["id"] == "h" + (long)controls["agreeBox"]!)!["bounds"]!;
            await c.Ok("click", rec.Args(new JsonObject
            {
                ["hwnd"] = app.Hwnd, ["x"] = (int)agree["x"]! + 6, ["y"] = (int)agree["y"]! + ((int)agree["height"]! / 2),
            }));
            await FixtureSession.WaitState(app, x => (bool?)x["agree"] == true);
            await c.Ok("invoke", rec.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["saveButton"]! }));
            await FixtureSession.WaitState(app, x => (int?)x["saves"] == 1);
            var saved = await c.Ok("workflow_record_stop", rec.Args(new JsonObject
            {
                ["params"] = new JsonObject { ["text1"] = "name", ["text2"] = "city" },
            }, lease: false));
            Assert.Equal(5, (int?)saved["steps"]);
            Assert.Empty(saved["warnings"]!.AsArray());
        }

        File.Delete(app.StatePath);
        File.Delete(app.OutPath);
        try
        {
            await using var run = await FixtureSession.StartAsync(f, c);
            var r = await c.Ok("workflow_run", run.Args(new JsonObject
            {
                ["name"] = name, ["params"] = new JsonObject { ["name"] = "Ada", ["city"] = "Oslo" },
            }));
            Assert.Equal(5, (int?)r["completed"]);
            var state = await FixtureSession.WaitState(app, x => (int?)x["saves"] == 1);
            Assert.Equal("Ada", (string?)state["name"]);
            Assert.True((bool?)state["agree"]);
            Assert.Equal("Oslo", (string?)JsonNode.Parse(await File.ReadAllTextAsync(app.OutPath))!["city"]);
        }
        finally
        {
            await c.Ok("workflow_delete", new JsonObject { ["name"] = name });
        }
    }

    [Fact]
    public async Task Steps_from_history_save_after_the_fact_and_replay()
    {
        var name = "test-history-" + Guid.NewGuid().ToString("N")[..6];
        await using var c = await f.Connect();
        FixtureApp app;
        await using (var s = await FixtureSession.StartAsync(f, c))
        {
            app = await s.Launch("form");
            var controls = FixtureSession.ReadState(app)["controls"]!;
            await c.Ok("set_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["cityBox"]!, ["text"] = "wrong" }));
            await c.Ok("set_text", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["nameBox"]!, ["text"] = "hello" }));
            await c.Ok("invoke", s.Args(new JsonObject { ["hwnd"] = app.Hwnd, ["nodeId"] = "h" + (long)controls["saveButton"]! }));
            await FixtureSession.WaitState(app, x => (int?)x["saves"] == 1);

            var steps = (await c.Ok("workflow_history", s.Args(lease: false)))["steps"]!.AsArray();
            Assert.Equal(["app_launch", "set_text", "set_text", "invoke"], steps.Select(x => (string)x!["op"]!));
            var saved = await c.Ok("workflow_save", s.Args(new JsonObject
            {
                ["name"] = name, ["description"] = "Open the form, enter a name and save", ["fromStep"] = 1, ["toStep"] = 4,
                ["params"] = new JsonObject { ["text2"] = "name" }, ["literals"] = new JsonArray("text1"),
            }, lease: false));
            Assert.Equal(4, (int?)saved["steps"]);
        }

        File.Delete(app.StatePath);
        File.Delete(app.OutPath);
        try
        {
            await using var run = await FixtureSession.StartAsync(f, c);
            await c.Ok("workflow_run", run.Args(new JsonObject { ["name"] = name, ["params"] = new JsonObject { ["name"] = "Ada" } }));
            var state = await FixtureSession.WaitState(app, x => (int?)x["saves"] == 1);
            Assert.Equal("Ada", (string?)state["name"]);
        }
        finally
        {
            await c.Ok("workflow_delete", new JsonObject { ["name"] = name });
        }
    }
}
