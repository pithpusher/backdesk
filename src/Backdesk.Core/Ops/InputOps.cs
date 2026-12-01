using System.Text.Json.Nodes;
using static Backdesk.Core.Schema;

namespace Backdesk.Core.Ops;

/// <summary>Input operations. All need the caller's lease and pass through <see cref="ActionRunner"/>.</summary>
internal static class InputOps
{
    private static readonly (string, JsonObject)[] Common =
    [
        Str("sessionId", "Session id."),
        Str("leaseId", "Lease id from lease_acquire on this connection."),
        Int("hwnd", "Target window handle from window_list (when no observationId)."),
        Str("observationId", "Observation the coordinates refer to; the action is rejected if the window changed since."),
    ];

    /// <summary>Appended to every input op description: where the receipt is in the result.</summary>
    private const string Returns = " Returns {receipt: {operation, route, target, dispatched, activated, observed: {frameChanged, textDiff, windowsOpened, " +
        "windowsClosed}, unverified, durationMs, accessibility}, isolation}.";

    public static void Register(OperationTable t, Broker b, ActionRunner run)
    {
        var input = b.Backend.Input;
        t.Add(new("click", "Click at (x, y) in the observation's coordinate space (posted mouse messages)." + Returns,
            Object([.. Common, Int("x", "X in frame pixels."), Int("y", "Y in frame pixels."), Button()], "sessionId", "x", "y"),
            (ctx, a, ct) => Point(run, ctx, a, "click", ct, (s, p, c) => input.ClickAsync(s.Handle, p.Hwnd, p.X, p.Y, ParseButton(a), c))));
        t.Add(new("double_click", "Double-click at (x, y) in the observation's coordinate space." + Returns,
            Object([.. Common, Int("x", "X in frame pixels."), Int("y", "Y in frame pixels."), Button()], "sessionId", "x", "y"),
            (ctx, a, ct) => Point(run, ctx, a, "double_click", ct, (s, p, c) => input.DoubleClickAsync(s.Handle, p.Hwnd, p.X, p.Y, ParseButton(a), c))));
        t.Add(new("scroll", "Scroll at (x, y): dy > 0 scrolls up (wheel away), dx > 0 scrolls right. Units are wheel notches." + Returns,
            Object([.. Common, Int("x", "X in frame pixels."), Int("y", "Y in frame pixels."), Int("dx", "Horizontal notches."), Int("dy", "Vertical notches.")], "sessionId", "x", "y"),
            (ctx, a, ct) => Point(run, ctx, a, "scroll", ct, (s, p, c) => input.ScrollAsync(s.Handle, p.Hwnd, p.X, p.Y, Json.Int(a, "dx", 0), Json.Int(a, "dy", 0), c))));
        t.Add(new("type_text", "Type text into the focused control of the target window (WM_CHAR per UTF-16 unit)." + Returns,
            Object([.. Common, Str("text", "Text to type.")], "sessionId", "hwnd", "text"),
            (ctx, a, ct) => TypeText(b, run, ctx, a, ct)));
        t.Add(new("key", "Press a key with optional modifiers (ctrl, shift, alt, win) in the target window." + Returns,
            Object([.. Common, Str("key", "Key name: a-z, 0-9, enter, tab, escape, backspace, delete, up, down, left, right, home, end, pageup, pagedown, space, f1-f12."),
                Arr("modifiers", "Modifier names.", "string")], "sessionId", "hwnd", "key"),
            (ctx, a, ct) => run.RunAsync(ctx, a, "key", s => Window(run, s, a, ct),
                (s, h, c) => input.KeyAsync(s.Handle, h, Json.RequireStr(a, "key"), Json.Strings(a, "modifiers"), c), ct)));
        t.Add(new("drag", "Drag from (x1, y1) to (x2, y2) with interpolated moves; cancellable between steps; held input is released on any failure." + Returns,
            Object([.. Common, Int("x1", "Start X."), Int("y1", "Start Y."), Int("x2", "End X."), Int("y2", "End Y."),
                Int("steps", "Number of moves (default 10)."), Int("stepDelayMs", "Delay between moves (default 10)."), Button()],
                "sessionId", "x1", "y1", "x2", "y2"),
            (ctx, a, ct) => Drag(b, run, ctx, a, ct)));
        t.Add(new("invoke", "Invoke a control from the window tree (button click via the control, not coordinates)." + Returns,
            Object([.. Common, Str("nodeId", "Node id from window_list with tree=true.")], "sessionId", "hwnd", "nodeId"),
            (ctx, a, ct) => run.RunAsync(ctx, a, "invoke", s => Window(run, s, a, ct),
                (s, h, c) => b.Backend.Accessibility.InvokeAsync(s.Handle, h, Json.RequireStr(a, "nodeId"), c), ct)));
        t.Add(new("set_text", "Replace the text of an edit control from the window tree." + Returns,
            Object([.. Common, Str("nodeId", "Node id from window_list with tree=true."), Str("text", "New text.")], "sessionId", "hwnd", "nodeId", "text"),
            (ctx, a, ct) => run.RunAsync(ctx, a, "set_text", s => Window(run, s, a, ct),
                (s, h, c) => b.Backend.Accessibility.SetTextAsync(s.Handle, h, Json.RequireStr(a, "nodeId"), Json.RequireStr(a, "text"), c), ct)));
    }

    private static (string, JsonObject) Button() => Schema.Enum("button", "Mouse button (default left).", "left", "right", "middle");

    private static MouseButton ParseButton(JsonObject a) => Json.Str(a, "button") switch
    {
        "right" => MouseButton.Right,
        "middle" => MouseButton.Middle,
        _ => MouseButton.Left,
    };

    private static async Task<long> Window(ActionRunner run, SessionRecord s, JsonObject a, CancellationToken ct) =>
        (await run.RequireWindowAsync(s, Json.RequireLong(a, "hwnd"), ct)).Hwnd;

    private static Task<JsonNode> Point(ActionRunner run, OpContext ctx, JsonObject a, string op, CancellationToken ct,
        Func<SessionRecord, (long Hwnd, int X, int Y), CancellationToken, Task<InputResult>> act)
    {
        (long Hwnd, int X, int Y) p = default;
        return run.RunAsync(ctx, a, op, async s =>
        {
            p = await run.ResolvePointAsync(s, a, "x", "y", ct);
            return p.Hwnd;
        }, (s, _, c) => act(s, p, c), ct);
    }

    private static Task<JsonNode> TypeText(Broker b, ActionRunner run, OpContext ctx, JsonObject a, CancellationToken ct)
    {
        var text = Json.RequireStr(a, "text");
        return run.RunAsync(ctx, a, "type_text", s => Window(run, s, a, ct), async (s, h, c) =>
        {
            var r = await b.Backend.Input.TypeTextAsync(s.Handle, h, text, c);
            return s.Spec.LogText ? r with { Dispatched = [.. r.Dispatched, "text: " + text] } : r;
        }, ct);
    }

    private static Task<JsonNode> Drag(Broker b, ActionRunner run, OpContext ctx, JsonObject a, CancellationToken ct)
    {
        (long Hwnd, int X, int Y) from = default, to = default;
        var steps = Math.Clamp(Json.Int(a, "steps", 10), 1, 1000);
        var delay = Math.Clamp(Json.Int(a, "stepDelayMs", 10), 0, 5000);
        var input = b.Backend.Input;
        return run.RunAsync(ctx, a, "drag", async s =>
        {
            from = await run.ResolvePointAsync(s, a, "x1", "y1", ct);
            to = await run.ResolvePointAsync(s, a, "x2", "y2", ct);
            if (from.Hwnd != to.Hwnd)
            {
                throw new BackdeskException(ErrorCodes.AmbiguousTarget, "Drag start and end are in different windows.");
            }

            return from.Hwnd;
        }, async (s, h, c) =>
        {
            var dispatched = new List<string>();
            var (x, y) = (from.X, from.Y);
            var ended = false;
            try
            {
                // a cancelled begin may still run on the backend after we stop waiting: the finally covers it too
                dispatched.AddRange((await input.DragBeginAsync(s.Handle, h, from.X, from.Y, ParseButton(a), c)).Dispatched);
                for (var i = 1; i <= steps; i++)
                {
                    await Task.Delay(delay, c);
                    (x, y) = (from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps);
                    dispatched.AddRange((await input.DragMoveAsync(s.Handle, h, x, y, c)).Dispatched);
                }

                var end = await input.DragEndAsync(s.Handle, h, to.X, to.Y, false, c);
                ended = true;
                return end with { Dispatched = [.. dispatched, .. end.Dispatched] };
            }
            finally
            {
                if (!ended)
                {
                    await ReleaseDragAsync(input, s, h, x, y);
                }
            }
        }, ct);
    }

    /// <summary>Cancels the drag (button up, WM_CANCELMODE) and then ReleaseAll; throws only when held input could not be released.</summary>
    private static async Task ReleaseDragAsync(IInput input, SessionRecord s, long hwnd, int x, int y)
    {
        try
        {
            await input.DragEndAsync(s.Handle, hwnd, x, y, true, CancellationToken.None);
        }
        catch (BackdeskException)
        {
            // no drag in progress (already released) or the window is gone; ReleaseAll still clears the held state
        }

        try
        {
            await input.ReleaseAllAsync(s.Handle);
        }
        catch (BackdeskException e)
        {
            throw new BackdeskException(ErrorCodes.InternalError, "The drag failed and its held input could not be released: " + e.Message);
        }
    }
}
