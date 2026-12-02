using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Backdesk.Core;

/// <summary>
/// A recording in progress, or a session's rolling history (when <see cref="Limit"/> is set, the oldest steps drop off).
/// Typed text stays in memory here and reaches disk only for steps saved as literals.
/// </summary>
internal sealed class WorkflowRecording(string name, string? description, DateTimeOffset startedAt, int? limit = null)
{
    public string Name { get; } = name;

    public string? Description { get; } = description;

    public DateTimeOffset StartedAt { get; } = startedAt;

    public int? Limit { get; } = limit;

    /// <summary>Each step carries "step": its number in this recording, counting from 1 and never reused.</summary>
    public List<JsonObject> Steps { get; } = [];

    /// <summary>Placeholder (text1, text2, ...) to the text that was typed.</summary>
    public Dictionary<string, string> Texts { get; } = [];

    public List<string> Warnings { get; } = [];

    public int LastStep { get; set; }

    public int LastText { get; set; }
}

/// <summary>
/// Saved workflows: steps that find their window and control again on every run, so a replay needs no screenshot.
/// Windows are found by class and title; controls by role, name and control id; points as fractions of the control
/// (or window) they hit, so a moved or resized window still works.
/// </summary>
internal static partial class Workflows
{
    public const int Version = 1;

    /// <summary>A step whose action ran but could not be described; replay stops there.</summary>
    public const string Unrecorded = "unrecorded";

    /// <summary>Operations a recording captures.</summary>
    public static readonly HashSet<string> Recordable =
        ["app_launch", "click", "double_click", "scroll", "drag", "key", "type_text", "set_text", "invoke"];

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex NamePattern();

    public static string RequireName(string name) => NamePattern().IsMatch(name)
        ? name
        : throw new BackdeskException(ErrorCodes.InvalidArgument, "Workflow name must be 1 to 64 letters, digits, '-' or '_'.");

    public static string FileOf(Broker b, string name) => Path.Combine(DataPaths.Workflows(b.Options.DataDir), RequireName(name) + ".json");

    public static JsonObject Load(Broker b, string name)
    {
        var file = FileOf(b, name);
        if (!File.Exists(file))
        {
            throw new BackdeskException(ErrorCodes.WorkflowNotFound, $"No workflow named '{name}'.");
        }

        return JsonNode.Parse(File.ReadAllText(file)) as JsonObject
            ?? throw new BackdeskException(ErrorCodes.InvalidArgument, $"Workflow file for '{name}' is not a JSON object.");
    }

    // ---------- recording ----------

    /// <summary>Describes a step from the state before the action runs (a click may close the window it hit). Null when the op is not recorded.</summary>
    public static async Task<JsonObject?> DescribeAsync(Broker b, SessionRecord s, string op, JsonObject a, CancellationToken ct)
    {
        if (!Recordable.Contains(op))
        {
            return null;
        }

        if (op == "app_launch")
        {
            return new JsonObject
            {
                ["op"] = op, ["path"] = Json.Str(a, "path"), ["args"] = a["args"]?.DeepClone() ?? new JsonArray(), ["cwd"] = Json.Str(a, "cwd"),
            };
        }

        var windows = await b.Backend.Sessions.ListWindowsAsync(s.Handle, ct);
        var step = new JsonObject { ["op"] = op };
        switch (op)
        {
            case "key":
                step["window"] = WindowLocator(RequireListed(windows, Json.RequireLong(a, "hwnd")));
                step["key"] = Json.Str(a, "key");
                step["modifiers"] = a["modifiers"]?.DeepClone() ?? new JsonArray();
                break;
            case "type_text":
                step["window"] = WindowLocator(RequireListed(windows, Json.RequireLong(a, "hwnd")));
                break;
            case "invoke" or "set_text":
                {
                    var win = RequireListed(windows, Json.RequireLong(a, "hwnd"));
                    var tree = await b.Backend.Accessibility.GetTreeAsync(s.Handle, win.Hwnd, ct);
                    var node = tree.Nodes.FirstOrDefault(n => n.Id == Json.RequireStr(a, "nodeId"))
                        ?? throw new BackdeskException(ErrorCodes.TargetNotInSession, "Control not in the window's tree.");
                    step["window"] = WindowLocator(win);
                    step["control"] = ControlLocator(tree.Nodes, node);
                    break;
                }

            case "drag":
                {
                    var (win, x1, y1) = RecordedPoint(b, s, a, "x1", "y1", windows);
                    var (_, x2, y2) = RecordedPoint(b, s, a, "x2", "y2", windows);
                    var tree = await b.Backend.Accessibility.GetTreeAsync(s.Handle, win.Hwnd, ct);
                    step["window"] = WindowLocator(win);
                    step["from"] = At(tree.Nodes, win, x1, y1);
                    step["to"] = At(tree.Nodes, win, x2, y2);
                    step["button"] = Json.Str(a, "button");
                    step["steps"] = Json.Int(a, "steps", 10);
                    step["stepDelayMs"] = Json.Int(a, "stepDelayMs", 10);
                    break;
                }

            default: // click, double_click, scroll
                {
                    var (win, x, y) = RecordedPoint(b, s, a, "x", "y", windows);
                    var tree = await b.Backend.Accessibility.GetTreeAsync(s.Handle, win.Hwnd, ct);
                    step["window"] = WindowLocator(win);
                    step["at"] = At(tree.Nodes, win, x, y);
                    if (op == "scroll")
                    {
                        step["dx"] = Json.Int(a, "dx", 0);
                        step["dy"] = Json.Int(a, "dy", 0);
                    }
                    else
                    {
                        step["button"] = Json.Str(a, "button");
                    }

                    break;
                }
        }

        return step;
    }

    /// <summary>Adds a described step after its action succeeded; typed text becomes the next placeholder.</summary>
    public static void Commit(WorkflowRecording rec, string op, JsonObject a, JsonObject step)
    {
        lock (rec.Warnings)
        {
            if (op is "type_text" or "set_text")
            {
                var placeholder = "text" + (++rec.LastText).ToString(CultureInfo.InvariantCulture);
                rec.Texts[placeholder] = Json.RequireStr(a, "text");
                step["param"] = placeholder;
            }

            step["step"] = ++rec.LastStep;
            rec.Steps.Add(step);
            while (rec.Limit is { } max && rec.Steps.Count > max)
            {
                if (Json.Str(rec.Steps[0], "param") is { } gone)
                {
                    rec.Texts.Remove(gone);
                }

                rec.Steps.RemoveAt(0);
            }
        }
    }

    /// <summary>Turns placeholders into named params or saved literals and writes the file.</summary>
    public static JsonObject Save(Broker b, WorkflowRecording rec, JsonObject? rename, IReadOnlyList<string> literals)
    {
        if (rec.Steps.Count == 0)
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, "Nothing was recorded; no workflow was saved.");
        }

        foreach (var p in literals.Concat(rename?.Select(kv => kv.Key) ?? []))
        {
            if (!rec.Texts.ContainsKey(p))
            {
                throw new BackdeskException(ErrorCodes.InvalidArgument, $"'{p}' is not a recorded text placeholder ({string.Join(", ", rec.Texts.Keys)}).");
            }
        }

        var steps = new JsonArray();
        var paramNames = new List<string>();
        foreach (var step in rec.Steps)
        {
            var copy = step.DeepClone().AsObject();
            copy.Remove("step");
            if (Json.Str(copy, "param") is { } placeholder)
            {
                if (literals.Contains(placeholder))
                {
                    copy.Remove("param");
                    copy["text"] = rec.Texts[placeholder];
                }
                else
                {
                    var name = rename is not null && Json.Str(rename, placeholder) is { } n ? RequireName(n) : placeholder;
                    copy["param"] = name;
                    if (!paramNames.Contains(name))
                    {
                        paramNames.Add(name);
                    }
                }
            }

            steps.Add(copy);
        }

        var doc = new JsonObject
        {
            ["version"] = Version, ["name"] = rec.Name, ["description"] = rec.Description, ["createdAt"] = b.Clock.UtcNow,
            ["params"] = new JsonArray([.. paramNames.Select(p => (JsonNode)p)]), ["steps"] = steps,
        };
        var file = FileOf(b, rec.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, doc.ToJsonString(Json.Pretty));
        return new JsonObject
        {
            ["name"] = rec.Name, ["path"] = file, ["steps"] = steps.Count, ["params"] = doc["params"]!.DeepClone(),
            ["warnings"] = new JsonArray([.. rec.Warnings.Select(w => (JsonNode)w)]),
        };
    }

    /// <summary>
    /// Saves steps fromStep..toStep of a session's history as a workflow. Placeholders are renumbered text1.. in the new
    /// workflow; params and literals may name them by their history names (as workflow_history shows them) or the new ones.
    /// </summary>
    public static JsonObject SaveRange(Broker b, WorkflowRecording history, string name, string? description, int from, int to,
        JsonObject? rename, IReadOnlyList<string> literals)
    {
        var rec = new WorkflowRecording(RequireName(name), description, b.Clock.UtcNow);
        var map = new Dictionary<string, string>();
        lock (history.Warnings)
        {
            var slice = history.Steps.Where(s => Json.Int(s, "step", 0) >= from && Json.Int(s, "step", 0) <= to).ToList();
            if (slice.Count == 0)
            {
                var first = history.Steps.Count == 0 ? 0 : Json.Int(history.Steps[0], "step", 0);
                throw new BackdeskException(ErrorCodes.InvalidArgument,
                    $"No history steps in {from}..{to} (the history holds steps {first}..{history.LastStep}).");
            }

            foreach (var step in slice)
            {
                var copy = step.DeepClone().AsObject();
                if (Json.Str(copy, "param") is { } old)
                {
                    var fresh = "text" + (++rec.LastText).ToString(CultureInfo.InvariantCulture);
                    map[old] = fresh;
                    rec.Texts[fresh] = history.Texts[old];
                    copy["param"] = fresh;
                }

                rec.Steps.Add(copy);
            }
        }

        string Fresh(string key) => map.GetValueOrDefault(key, key);
        JsonObject? renamed = rename is null ? null : new JsonObject(rename.Select(kv => KeyValuePair.Create(Fresh(kv.Key), kv.Value?.DeepClone())));
        return Save(b, rec, renamed, [.. literals.Select(Fresh)]);
    }

    /// <summary>The history without typed text: step number, op, where it acted, and its text placeholder.</summary>
    public static JsonArray Summarize(WorkflowRecording history, int last)
    {
        lock (history.Warnings)
        {
            return [.. history.Steps.TakeLast(Math.Max(1, last)).Select(s => (JsonNode)new JsonObject
            {
                ["step"] = Json.Int(s, "step", 0), ["op"] = Json.Str(s, "op"),
                ["window"] = s["window"]?["title"]?.DeepClone(),
                ["control"] = (s["control"] ?? s["at"]?["control"] ?? s["from"]?["control"]) is JsonObject c
                    ? $"{Json.Str(c, "role")} {Json.Str(c, "name")}".Trim() : null,
                ["key"] = s["key"]?.DeepClone(), ["path"] = s["path"] is { } p ? Path.GetFileName((string?)p) : null,
                ["param"] = s["param"]?.DeepClone(),
            })];
        }
    }

    private static WindowRef RequireListed(IReadOnlyList<WindowRef> windows, long hwnd) =>
        windows.FirstOrDefault(w => w.Hwnd == hwnd)
            ?? throw new BackdeskException(ErrorCodes.TargetNotInSession, $"Window {hwnd} is not a session window.");

    /// <summary>The window and window-px point an action aimed at, the way <see cref="ActionRunner.ResolvePointAsync"/> reads it.</summary>
    private static (WindowRef Win, int X, int Y) RecordedPoint(Broker b, SessionRecord s, JsonObject a, string xName, string yName, IReadOnlyList<WindowRef> windows)
    {
        var x = Json.Int(a, xName, 0);
        var y = Json.Int(a, yName, 0);
        if (Json.Str(a, "observationId") is not { } obsId)
        {
            return (RequireListed(windows, Json.RequireLong(a, "hwnd")), x, y);
        }

        var obs = b.Observations.Get(obsId, s.Id);
        var (px, py) = ObservationStore.ToWindowPoint(obs, x, y);
        if (obs.Window is not null)
        {
            return (RequireListed(windows, obs.Window.Hwnd), px, py);
        }

        var hit = windows.FirstOrDefault(w => w.Bounds.Contains(px, py))
            ?? throw new BackdeskException(ErrorCodes.TargetNotInSession, $"No session window at desktop point ({px},{py}).");
        return (hit, px - hit.Bounds.X, py - hit.Bounds.Y);
    }

    /// <summary>Window size and DPI are kept for the record; matching uses class, dialog flag and title.</summary>
    private static JsonObject WindowLocator(WindowRef w) => new()
    {
        ["class"] = w.Class, ["title"] = w.Title, ["isDialog"] = w.IsDialog, ["width"] = w.Bounds.Width, ["height"] = w.Bounds.Height, ["dpi"] = w.Dpi,
    };

    /// <summary>
    /// The name is left out when it is the control's text (a Win32 edit's name is its content; a UIA name equal to its value),
    /// so typed text never reaches the file through a locator. Such controls are found by role and control id, or role and position.
    /// </summary>
    private static JsonObject ControlLocator(IReadOnlyList<AccessNode> nodes, AccessNode n)
    {
        var name = HoldsText(n) ? null : n.Name;
        return new JsonObject
        {
            ["role"] = n.Role, ["name"] = name, ["controlId"] = n.ControlId,
            ["index"] = name is null ? -1 : nodes.Where(m => m.Role == n.Role && m.Name == name).ToList().IndexOf(n),
            ["idIndex"] = nodes.Where(m => m.Role == n.Role && m.ControlId == n.ControlId).ToList().IndexOf(n),
            ["roleIndex"] = nodes.Where(m => m.Role == n.Role).ToList().IndexOf(n),
        };
    }

    /// <summary>Fails closed: without a separate value, only label-like roles keep their name (a Win32 role is a class name, and custom editors exist).</summary>
    private static bool HoldsText(AccessNode n) => n.Value is { Length: > 0 } v
        ? v == n.Name
        : !LabelRoles.Any(r => n.Role.Contains(r, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] LabelRoles =
        ["Button", "Static", "Text", "Label", "MenuItem", "MenuBar", "TabItem", "CheckBox", "RadioButton", "Hyperlink", "ListItem", "TreeItem",
         "Group", "Pane", "Window", "ToolBar", "Header", "Image", "Tab"];

    /// <summary>A point as a fraction of the smallest visible control under it, or of the window when no control is.</summary>
    private static JsonObject At(IReadOnlyList<AccessNode> nodes, WindowRef win, int x, int y)
    {
        var hit = nodes.Where(n => n.Visible && n.Bounds.Width > 0 && n.Bounds.Height > 0 && n.Bounds.Contains(x, y))
            .OrderBy(n => (long)n.Bounds.Width * n.Bounds.Height).FirstOrDefault();
        var box = hit?.Bounds ?? new PixelRect(0, 0, win.Bounds.Width, win.Bounds.Height);
        return new JsonObject
        {
            ["control"] = hit is null ? null : ControlLocator(nodes, hit),
            ["fx"] = Math.Round((x - box.X + 0.5) / box.Width, 4), ["fy"] = Math.Round((y - box.Y + 0.5) / box.Height, 4),
        };
    }

    // ---------- replay ----------

    /// <summary>Runs every step through the normal operations (lease, isolation, journal), finding each target again first.</summary>
    public static async Task<JsonNode> RunAsync(Broker b, OpContext ctx, JsonObject a, CancellationToken ct)
    {
        var s = b.GetSession(a);
        var name = Json.RequireStr(a, "name");
        var doc = Load(b, name);
        var values = a["params"] as JsonObject ?? [];
        var missing = (doc["params"] as JsonArray ?? []).Select(p => p?.ToString() ?? "").Where(p => Json.Str(values, p) is null).ToList();
        if (missing.Count > 0)
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, $"Missing params: {string.Join(", ", missing)}.",
                new JsonObject { ["missing"] = new JsonArray([.. missing.Select(m => (JsonNode)m)]) });
        }

        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(Json.Int(a, "stepTimeoutMs", 10000), 0, 120000));
        var steps = doc["steps"] as JsonArray ?? [];
        var done = new JsonArray();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i] as JsonObject;
            var op = step is null ? "" : Json.Str(step, "op") ?? "";
            var started = b.Clock.UtcNow;
            try
            {
                JsonObject args;
                try
                {
                    args = await StepArgsAsync(b, s, step ?? throw Malformed(), values, timeout, ct);
                }
                catch (Exception e) when (e is InvalidOperationException or NullReferenceException or InvalidCastException or FormatException)
                {
                    throw Malformed(); // a hand-edited or damaged file: invalid_argument, not an internal error
                }

                args["sessionId"] = s.Id;
                args["leaseId"] = Json.Str(a, "leaseId");
                await b.RunOpAsync(ctx, op, args, ct);
            }
            catch (BackdeskException e)
            {
                var cause = e.Error;
                RecordRun(b, name, doc, $"failed at step {i + 1} ({op}): {cause.Code}");
                throw new BackdeskException(ErrorCodes.WorkflowStepFailed, $"Step {i + 1} of {steps.Count} ({op}) failed: {cause.Message}", new JsonObject
                {
                    ["completed"] = i, ["total"] = steps.Count, ["failedStep"] = i + 1, ["op"] = op, ["cause"] = cause.ToJson(), ["done"] = done,
                });
            }

            done.Add(new JsonObject { ["step"] = i + 1, ["op"] = op, ["ms"] = (long)(b.Clock.UtcNow - started).TotalMilliseconds });
        }

        RecordRun(b, name, doc, "ok");
        return new JsonObject { ["name"] = doc["name"]?.DeepClone(), ["completed"] = steps.Count, ["total"] = steps.Count, ["steps"] = done };
    }

    /// <summary>Counts runs and failures in the workflow file, so stale or broken workflows show up in workflow_list.</summary>
    private static void RecordRun(Broker b, string name, JsonObject doc, string result)
    {
        doc["runs"] = Json.Int(doc, "runs", 0) + 1;
        doc["failures"] = Json.Int(doc, "failures", 0) + (result == "ok" ? 0 : 1);
        doc["lastRunAt"] = b.Clock.UtcNow;
        doc["lastResult"] = result;
        try
        {
            File.WriteAllText(FileOf(b, name), doc.ToJsonString(Json.Pretty));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BackdeskException)
        {
            // the counts are a convenience; a run never fails because they could not be written
        }
    }

    private static BackdeskException Malformed() =>
        new(ErrorCodes.InvalidArgument, "The workflow step is malformed (the file was edited or damaged); record the workflow again.");

    private static async Task<JsonObject> StepArgsAsync(Broker b, SessionRecord s, JsonObject step, JsonObject values, TimeSpan timeout, CancellationToken ct)
    {
        var op = Json.Str(step, "op");
        if (op == "app_launch")
        {
            var launch = new JsonObject { ["path"] = Json.Str(step, "path"), ["args"] = step["args"]?.DeepClone() ?? new JsonArray() };
            if (Json.Str(step, "cwd") is { } cwd)
            {
                launch["cwd"] = cwd;
            }

            return launch;
        }

        if (op == Unrecorded)
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument,
                $"This {Json.Str(step, "original")} step could not be recorded ({Json.Str(step, "reason")}); do it by hand, then record the workflow again.");
        }

        if (op is null || !Recordable.Contains(op) || step["window"] is not JsonObject winLoc)
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, $"Step '{op}' cannot be replayed.");
        }

        var (win, nodes) = await FindAsync(b, s, winLoc, step, timeout, ct);
        var args = new JsonObject { ["hwnd"] = win.Hwnd };
        switch (op)
        {
            case "key":
                args["key"] = Json.Str(step, "key");
                args["modifiers"] = step["modifiers"]?.DeepClone() ?? new JsonArray();
                break;
            case "type_text":
                args["text"] = Text(step, values);
                break;
            case "invoke" or "set_text":
                args["nodeId"] = Match(nodes, step["control"]!.AsObject())!.Id;
                if (op == "set_text")
                {
                    args["text"] = Text(step, values);
                }

                break;
            case "drag":
                (args["x1"], args["y1"]) = Point(nodes, win, step["from"]!.AsObject());
                (args["x2"], args["y2"]) = Point(nodes, win, step["to"]!.AsObject());
                CopyIfSet(step, args, "button", "steps", "stepDelayMs");
                break;
            default:
                (args["x"], args["y"]) = Point(nodes, win, step["at"]!.AsObject());
                CopyIfSet(step, args, "button", "dx", "dy");
                break;
        }

        return args;
    }

    private static void CopyIfSet(JsonObject from, JsonObject to, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (from[k] is { } v)
            {
                to[k] = v.DeepClone();
            }
        }
    }

    private static string Text(JsonObject step, JsonObject values) =>
        Json.Str(step, "text") ?? Json.Str(values, Json.RequireStr(step, "param"))!;

    /// <summary>Polls until the step's window and every control it names are present, visible and enabled.</summary>
    private static async Task<(WindowRef Win, IReadOnlyList<AccessNode> Nodes)> FindAsync(
        Broker b, SessionRecord s, JsonObject winLoc, JsonObject step, TimeSpan timeout, CancellationToken ct)
    {
        var controls = new[] { step["control"], step["at"]?["control"], step["from"]?["control"], step["to"]?["control"] }.OfType<JsonObject>().ToList();
        var until = DateTime.UtcNow + timeout;
        var problem = "window not found";
        while (true)
        {
            var win = MatchWindow(await b.Backend.Sessions.ListWindowsAsync(s.Handle, ct), winLoc);
            if (win is not null)
            {
                if (controls.Count == 0)
                {
                    return (win, []);
                }

                var nodes = (await b.Backend.Accessibility.GetTreeAsync(s.Handle, win.Hwnd, ct)).Nodes;
                var unready = controls.FirstOrDefault(c => Match(nodes, c) is not { Visible: true, Enabled: true });
                if (unready is null)
                {
                    return (win, nodes);
                }

                problem = $"control {Json.Str(unready, "role")} '{Json.Str(unready, "name")}' not found or not enabled";
            }

            if (DateTime.UtcNow >= until)
            {
                throw new BackdeskException(ErrorCodes.WaitTimeout,
                    $"{problem} within {timeout.TotalMilliseconds:0} ms (window class {Json.Str(winLoc, "class")}, title '{Json.Str(winLoc, "title")}').");
            }

            await Task.Delay(150, ct);
        }
    }

    /// <summary>Same class and dialog flag; the exact title wins, else the only such window.</summary>
    private static WindowRef? MatchWindow(IReadOnlyList<WindowRef> windows, JsonObject loc)
    {
        var same = windows.Where(w => w.Class == Json.Str(loc, "class") && w.IsDialog == Json.Bool(loc, "isDialog")).ToList();
        return same.FirstOrDefault(w => w.Title == Json.Str(loc, "title")) ?? (same.Count == 1 ? same[0] : null);
    }

    /// <summary>
    /// Role and name at the recorded index; else role and a nonzero control id. Win32 edit names change with their text;
    /// WinForms control ids change with every instance, so neither alone is enough.
    /// </summary>
    private static AccessNode? Match(IReadOnlyList<AccessNode> nodes, JsonObject loc)
    {
        var role = Json.Str(loc, "role");
        var name = Json.Str(loc, "name");
        var cid = Json.Int(loc, "controlId", 0);
        if (name is not null
            && nodes.Where(n => n.Role == role && n.Name == name).ElementAtOrDefault(Math.Max(0, Json.Int(loc, "index", 0))) is { } e)
        {
            return e;
        }

        if (cid != 0 && nodes.Where(n => n.Role == role && n.ControlId == cid).ElementAtOrDefault(Math.Max(0, Json.Int(loc, "idIndex", 0))) is { } byId)
        {
            return byId;
        }

        // a control saved without its name (it held text): its position among controls of the same role
        return name is null ? nodes.Where(n => n.Role == role).ElementAtOrDefault(Math.Max(0, Json.Int(loc, "roleIndex", 0))) : null;
    }

    private static (JsonNode X, JsonNode Y) Point(IReadOnlyList<AccessNode> nodes, WindowRef win, JsonObject at)
    {
        var box = at["control"] is JsonObject c ? Match(nodes, c)!.Bounds : new PixelRect(0, 0, win.Bounds.Width, win.Bounds.Height);
        var fx = (double?)at["fx"] ?? 0.5;
        var fy = (double?)at["fy"] ?? 0.5;
        var x = Math.Clamp(box.X + (int)(fx * box.Width), 0, win.Bounds.Width - 1);
        var y = Math.Clamp(box.Y + (int)(fy * box.Height), 0, win.Bounds.Height - 1);
        return (x, y);
    }
}
