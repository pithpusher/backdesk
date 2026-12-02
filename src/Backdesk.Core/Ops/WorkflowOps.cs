using System.Text.Json.Nodes;
using static Backdesk.Core.Schema;

namespace Backdesk.Core.Ops;

/// <summary>Record a session's actions as a workflow, list, delete and replay workflows.</summary>
internal static class WorkflowOps
{
    public static void Register(OperationTable t, Broker b)
    {
        t.Add(new("workflow_record_start", "Start recording this session's actions (app_launch, click, double_click, scroll, drag, key, type_text, " +
            "set_text, invoke) as a named workflow. Typed text is kept in memory and saved only for placeholders listed in literals at stop.",
            Object([Str("sessionId", "Session id."), Str("name", "Workflow name: 1 to 64 letters, digits, '-' or '_'. Saving replaces a workflow of the same name."),
                Str("description", "What the workflow does, for workflow_list.")], "sessionId", "name"),
            (_, a, _) =>
            {
                var s = b.GetSession(a);
                if (s.Recording is { } r)
                {
                    throw new BackdeskException(ErrorCodes.InvalidArgument, $"Session {s.Id} is already recording '{r.Name}'.");
                }

                s.Recording = new WorkflowRecording(Workflows.RequireName(Json.RequireStr(a, "name")), Json.Str(a, "description"), b.Clock.UtcNow);
                return Task.FromResult<JsonNode>(new JsonObject { ["recording"] = s.Recording.Name });
            }));
        t.Add(new("workflow_record_stop", "Stop recording and save the workflow (or discard it). Each typed text became a placeholder text1, text2, ...: " +
            "rename them to params with params {text1: \"customer\"}, or save a fixed value with literals [\"text2\"]. Returns {name, path, steps, params, warnings}.",
            Object([Str("sessionId", "Session id."), Obj("params", "Placeholder to param name, for example {\"text1\": \"customer\"}."),
                Arr("literals", "Placeholders whose typed text is saved in the workflow (never use for secrets).", "string"),
                Bool("discard", "Drop the recording without saving.")], "sessionId"),
            (_, a, _) =>
            {
                var s = b.GetSession(a);
                var rec = s.Recording ?? throw new BackdeskException(ErrorCodes.InvalidArgument, $"Session {s.Id} is not recording.");
                s.Recording = null;
                return Task.FromResult<JsonNode>(Json.Bool(a, "discard")
                    ? new JsonObject { ["discarded"] = rec.Name, ["steps"] = rec.Steps.Count }
                    : Workflows.Save(b, rec, a["params"] as JsonObject, Json.Strings(a, "literals")));
            }));
        t.Add(new("workflow_history", "The session's recent actions (kept in memory, without typed text): {steps: [{step, op, window, control, key, " +
            "path, param}]}. Pick a fromStep..toStep range for workflow_save.",
            Object([Str("sessionId", "Session id."), Int("last", "How many of the latest steps (default 50, at most 200).")], "sessionId"),
            (_, a, _) =>
            {
                var s = b.GetSession(a);
                var h = s.History ?? throw new BackdeskException(ErrorCodes.InvalidArgument, $"Session {s.Id} was started with history off.");
                return Task.FromResult<JsonNode>(new JsonObject { ["steps"] = Workflows.Summarize(h, Math.Clamp(Json.Int(a, "last", 50), 1, 200)) });
            }));
        t.Add(new("workflow_save", "Save steps fromStep..toStep of this session's history as a workflow, after the task worked. Leave out wrong turns " +
            "by choosing the range. Typed text becomes params (the placeholders workflow_history shows); list literals to save fixed text. " +
            "Returns {name, path, steps, params, warnings}.",
            Object([Str("sessionId", "Session id."), Str("name", "Workflow name: 1 to 64 letters, digits, '-' or '_'. Replaces a workflow of the same name."),
                Str("description", "What the workflow does and when to use it; agents choose workflows by this."),
                Int("fromStep", "First history step to include."), Int("toStep", "Last history step to include."),
                Obj("params", "Placeholder to param name, for example {\"text12\": \"customer\"}."),
                Arr("literals", "Placeholders whose typed text is saved in the workflow (never use for secrets).", "string")],
                "sessionId", "name", "description", "fromStep", "toStep"),
            (_, a, _) =>
            {
                var s = b.GetSession(a);
                var h = s.History ?? throw new BackdeskException(ErrorCodes.InvalidArgument, $"Session {s.Id} was started with history off.");
                return Task.FromResult<JsonNode>(Workflows.SaveRange(b, h, Json.RequireStr(a, "name"), Json.Str(a, "description"),
                    Json.Int(a, "fromStep", 0), Json.Int(a, "toStep", 0), a["params"] as JsonObject, Json.Strings(a, "literals")));
            }));
        t.Add(new("workflow_list", "List saved workflows: name, description, params, step count, createdAt, runs, failures, lastRunAt, lastResult.", Object([]), (_, _, _) =>
        {
            var dir = DataPaths.Workflows(b.Options.DataDir);
            var list = new JsonArray();
            foreach (var f in Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json").Order() : Enumerable.Empty<string>())
            {
                // the file name is what workflow_run takes; one bad file is reported, not fatal to the list
                var name = Path.GetFileNameWithoutExtension(f);
                try
                {
                    var doc = Workflows.Load(b, name);
                    list.Add(new JsonObject
                    {
                        ["name"] = name, ["description"] = doc["description"]?.DeepClone(), ["params"] = doc["params"]?.DeepClone(),
                        ["steps"] = (doc["steps"] as JsonArray)?.Count ?? 0, ["createdAt"] = doc["createdAt"]?.DeepClone(),
                        ["runs"] = Json.Int(doc, "runs", 0), ["failures"] = Json.Int(doc, "failures", 0),
                        ["lastRunAt"] = doc["lastRunAt"]?.DeepClone(), ["lastResult"] = doc["lastResult"]?.DeepClone(),
                    });
                }
                catch (Exception e) when (e is BackdeskException or System.Text.Json.JsonException or IOException)
                {
                    list.Add(new JsonObject { ["name"] = name, ["error"] = e.Message });
                }
            }

            return Task.FromResult<JsonNode>(new JsonObject { ["workflows"] = list });
        }));
        t.Add(new("workflow_delete", "Delete a saved workflow.", Object([Str("name", "Workflow name.")], "name"), (_, a, _) =>
        {
            var name = Json.RequireStr(a, "name");
            Workflows.Load(b, name);
            File.Delete(Workflows.FileOf(b, name));
            return Task.FromResult<JsonNode>(new JsonObject { ["deleted"] = name });
        }));
        t.Add(new("workflow_run", "Replay a saved workflow without screenshots: each step waits for its window and control, then runs as the normal " +
            "operation (lease, isolation check, journal). Stops at the first failing step with workflow_step_failed {completed, failedStep, op, cause}; " +
            "observe from there and continue by hand. Returns {name, completed, total, steps}.",
            Object([Str("sessionId", "Session id."), Str("leaseId", "Lease id from lease_acquire on this connection."), Str("name", "Workflow name."),
                Obj("params", "Values for the workflow's params, for example {\"customer\": \"Acme\"}."),
                Int("stepTimeoutMs", "How long each step waits for its window and control (default 10000).")], "sessionId", "leaseId", "name"),
            (ctx, a, ct) => Workflows.RunAsync(b, ctx, a, ct)));
    }
}
