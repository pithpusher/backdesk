using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Backdesk.Core.Schema;

namespace Backdesk.Core.Ops;

/// <summary>observe and wait_for. Neither needs a lease.</summary>
internal static class ObserveOps
{
    public static void Register(OperationTable t, Broker b, ActionRunner run)
    {
        t.Add(new("observe", "Capture a session window (window-px) or the whole session desktop (desktop-px) and record an observation.",
            Object([Str("sessionId", "Session id."), Int("hwnd", "Window to capture; omit for the session desktop."),
                Obj("crop", "Optional {x, y, width, height} in the window's pixels."), Bool("includeImage", "Return the PNG (default true)."),
                Bool("includeTree", "Also return the window's control tree (needs hwnd).")],
                "sessionId"),
            (_, a, ct) => Observe(b, run, a, ct)));
        t.Add(new("wait_for", "Poll until a condition holds, without a lease. condition.type: window_exists {titleRegex}, window_gone {titleRegex|hwnd}, " +
            "control_text {nodeId|class, contains} (needs hwnd), file_exists {path in an allowed folder}, frame_changed {observationId}.",
            Object([Str("sessionId", "Session id."), Obj("condition", "Condition object."), Int("hwnd", "Window for control_text."),
                Int("timeoutMs", "Give up after this long (default 10000)."), Int("pollMs", "Poll interval (default 200).")],
                "sessionId", "condition"),
            (_, a, ct) => WaitFor(b, a, ct)));
    }

    private static async Task<JsonNode> Observe(Broker b, ActionRunner run, JsonObject a, CancellationToken ct)
    {
        var s = b.GetSession(a);
        var crop = a["crop"] is JsonObject c
            ? new CropRect(Json.Int(c, "x", 0), Json.Int(c, "y", 0), Json.Int(c, "width", 0), Json.Int(c, "height", 0))
            : null;
        Observation obs;
        Frame frame;
        if (Json.Long(a, "hwnd") is { } hwnd)
        {
            // capture first: the backend reports window_gone / target_not_in_session precisely
            frame = await b.Backend.Capture.CaptureWindowAsync(s.Handle, hwnd, crop, ct);
            var w = await run.RequireWindowAsync(s, hwnd, ct);
            var surface = new PixelRect(crop?.X ?? 0, crop?.Y ?? 0, frame.Width, frame.Height);
            obs = b.Observations.Add(s.Id, w, w.Bounds, w.Dpi, CoordinateSpaces.WindowPx, frame.Hash, surface, s.Spec.ObservationTtlSeconds);
        }
        else
        {
            var windows = await b.Backend.Sessions.ListWindowsAsync(s.Handle, ct);
            frame = await b.Backend.Capture.CaptureDesktopAsync(s.Handle, crop, ct);
            var surface = new PixelRect(crop?.X ?? 0, crop?.Y ?? 0, frame.Width, frame.Height);
            var dpi = (int?)frame.Diagnostics["dpi"] ?? 96;
            obs = b.Observations.Add(s.Id, null, surface, dpi, CoordinateSpaces.DesktopPx, frame.Hash, surface, s.Spec.ObservationTtlSeconds, windows);
        }

        var result = new JsonObject { ["observation"] = Json.ToNode(obs), ["frame"] = Json.ToNode(frame) };
        if (Json.Bool(a, "includeImage", true))
        {
            result["image"] = new JsonObject { ["format"] = "png", ["pngBase64"] = Convert.ToBase64String(frame.Png) };
        }

        if (Json.Bool(a, "includeTree") && Json.Long(a, "hwnd") is { } treeHwnd)
        {
            var tree = await b.Backend.Accessibility.GetTreeAsync(s.Handle, treeHwnd, ct);
            result["tree"] = Json.ToNode(tree.Nodes);
            result["accessibility"] = tree.Accessibility;
        }

        if (s.Spec.SaveCaptures)
        {
            var dir = DataPaths.Captures(b.Options.DataDir);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, obs.ObservationId + ".png");
            await File.WriteAllBytesAsync(file, frame.Png, ct);
            result["savedTo"] = file;
        }

        return result;
    }

    private static async Task<JsonNode> WaitFor(Broker b, JsonObject a, CancellationToken ct)
    {
        var s = b.GetSession(a);
        var cond = a["condition"]!.AsObject();
        var check = Condition(b, s, a, cond);
        var timeout = Math.Clamp(Json.Int(a, "timeoutMs", 10000), 0, 600000);
        var poll = Math.Clamp(Json.Int(a, "pollMs", 200), 20, 10000);
        var started = DateTime.UtcNow;
        while (true)
        {
            var detail = await check(ct);
            var elapsed = (long)(DateTime.UtcNow - started).TotalMilliseconds;
            if (detail is not null)
            {
                return new JsonObject { ["satisfied"] = true, ["elapsedMs"] = elapsed, ["detail"] = detail };
            }

            if (elapsed >= timeout)
            {
                throw new BackdeskException(ErrorCodes.WaitTimeout, $"Condition {Json.Str(cond, "type")} not met within {timeout} ms.");
            }

            await Task.Delay(poll, ct);
        }
    }

    private static Func<CancellationToken, Task<JsonNode?>> Condition(Broker b, SessionRecord s, JsonObject a, JsonObject cond)
    {
        var list = b.Backend.Sessions;
        switch (Json.Str(cond, "type"))
        {
            case "window_exists":
                {
                    var re = new Regex(Json.RequireStr(cond, "titleRegex"), RegexOptions.None, TimeSpan.FromSeconds(1));
                    return async ct => Json.ToNode((await list.ListWindowsAsync(s.Handle, ct)).FirstOrDefault(w => re.IsMatch(w.Title)));
                }

            case "window_gone":
                {
                    var re = Json.Str(cond, "titleRegex") is { } r ? new Regex(r, RegexOptions.None, TimeSpan.FromSeconds(1)) : null;
                    var hwnd = Json.Long(cond, "hwnd") ?? Json.Long(a, "hwnd");
                    return async ct => (await list.ListWindowsAsync(s.Handle, ct)).Any(w => w.Hwnd == hwnd || (re?.IsMatch(w.Title) ?? false))
                        ? null : JsonValue.Create("gone");
                }

            case "control_text":
                return ControlText(b, s, a, cond);
            case "file_exists":
                {
                    var path = Json.RequireStr(cond, "path");
                    if (!s.Policy.CanRead(path))
                    {
                        throw new BackdeskException(ErrorCodes.PermissionDenied, "Path is outside the session's readable folders.");
                    }

                    return _ => Task.FromResult<JsonNode?>(File.Exists(path) ? JsonValue.Create(path) : null);
                }

            case "frame_changed":
                {
                    var obs = b.Observations.Get(Json.RequireStr(cond, "observationId"), s.Id);
                    return async ct =>
                    {
                        var f = obs.Window is null
                            ? await b.Backend.Capture.CaptureDesktopAsync(s.Handle, null, ct)
                            : await b.Backend.Capture.CaptureWindowAsync(s.Handle, obs.Window.Hwnd, null, ct);
                        return f.Hash != obs.FrameHash ? JsonValue.Create(f.Hash) : null;
                    };
                }

            default:
                throw new BackdeskException(ErrorCodes.InvalidArgument, "condition.type must be window_exists, window_gone, control_text, file_exists or frame_changed.");
        }
    }

    private static Func<CancellationToken, Task<JsonNode?>> ControlText(Broker b, SessionRecord s, JsonObject a, JsonObject cond)
    {
        var hwnd = Json.RequireLong(a, "hwnd");
        var nodeId = Json.Str(cond, "nodeId");
        var cls = Json.Str(cond, "class");
        var contains = Json.RequireStr(cond, "contains");
        if (nodeId is null && cls is null)
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, "control_text needs nodeId or class.");
        }

        return async ct =>
        {
            var tree = await b.Backend.Accessibility.GetTreeAsync(s.Handle, hwnd, ct);
            var hit = tree.Nodes.FirstOrDefault(n => (nodeId is null || n.Id == nodeId)
                && (cls is null || n.Role.Contains(cls, StringComparison.OrdinalIgnoreCase))
                && ((n.Value ?? n.Name).Contains(contains, StringComparison.Ordinal) || n.Name.Contains(contains, StringComparison.Ordinal)));
            return hit is null ? null : Json.ToNode(hit);
        };
    }
}
