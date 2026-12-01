using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Backdesk.Core;

/// <summary>The one path every input action takes: lease, state, target, isolation, journal, dispatch, receipt.</summary>
internal sealed class ActionRunner(Broker broker)
{
    public delegate Task<InputResult> Act(SessionRecord session, long hwnd, CancellationToken ct);

    public async Task<JsonNode> RunAsync(OpContext ctx, JsonObject args, string op, Func<SessionRecord, Task<long>> target, Act act, CancellationToken ct)
    {
        var s = broker.GetSession(args);
        var leaseId = Json.Str(args, "leaseId");
        RequireRunning(s);
        await broker.Leases.RequireAsync(s.Id, leaseId, ctx.ConnectionId);
        await s.ActionGate.WaitAsync(ct);
        try
        {
            RequireRunning(s);
            var interrupt = s.InterruptToken; // taken before the recheck: a lease ending after it still cancels this action
            await broker.Leases.RequireAsync(s.Id, leaseId, ctx.ConnectionId); // the lease may have ended while queued
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, interrupt);
            broker.Leases.SetBusy(s.Id, leaseId!, true); // idle expiry waits while the action runs; ttl does not
            try
            {
                var hwnd = await target(s);
                var r = await DispatchAsync(s, op, hwnd, act, () => LeaseErrorAsync(s.Id, leaseId, ctx.ConnectionId), linked.Token);
                Remember(s, args);
                return r;
            }
            finally
            {
                broker.Leases.SetBusy(s.Id, leaseId!, false);
            }
        }
        finally
        {
            s.ActionGate.Release();
        }
    }

    /// <summary>Adds where the action pointed (the caller's own coordinates, never typed text) to the last receipt and the recent list.</summary>
    private void Remember(SessionRecord s, JsonObject args)
    {
        if (s.LastReceipt is not { } r)
        {
            return;
        }

        foreach (var k in (string[])["x", "y", "x1", "y1", "x2", "y2"])
        {
            if (Json.Int(args, k, int.MinValue) is var v && v != int.MinValue)
            {
                r[k] = v;
            }
        }

        r["hwnd"] = Json.Long(args, "hwnd");
        r["agentId"] = broker.Leases.Current(s.Id)?.AgentId;
        lock (s.Recent)
        {
            s.Recent.Add(r.DeepClone().AsObject());
            if (s.Recent.Count > SessionRecord.RecentMax)
            {
                s.Recent.RemoveAt(0);
            }
        }
    }

    /// <summary>The lease error for this holder, or null while its lease is valid.</summary>
    private async Task<BackdeskException?> LeaseErrorAsync(string sessionId, string? leaseId, string connectionId)
    {
        try
        {
            await broker.Leases.RequireAsync(sessionId, leaseId, connectionId);
            return null;
        }
        catch (BackdeskException e)
        {
            return e;
        }
    }

    public static void RequireRunning(SessionRecord s)
    {
        if (StateError(s) is { } e)
        {
            throw e;
        }
    }

    /// <summary>The error input gets in the session's current state; null when running.</summary>
    public static BackdeskException? StateError(SessionRecord s) => s.State switch
    {
        SessionStates.Paused => new BackdeskException(ErrorCodes.SessionPaused, $"Session {s.Id} is paused."),
        SessionStates.HumanControl => new BackdeskException(ErrorCodes.HumanInControl, $"A human has control of session {s.Id}."),
        SessionStates.AwaitingHuman => new BackdeskException(ErrorCodes.HumanInControl,
            $"Session {s.Id} is waiting for a human ({s.Reason}). Input resumes after handback."),
        SessionStates.Stopped => new BackdeskException(ErrorCodes.SessionNotFound, $"Session {s.Id} is stopped."),
        _ => null,
    };

    private async Task<JsonNode> DispatchAsync(SessionRecord s, string op, long hwnd, Act act, Func<Task<BackdeskException?>> leaseError, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var iso = await broker.Backend.Sessions.CheckIsolationAsync(s.Handle, hwnd, ct);
        if (!iso.Ok)
        {
            throw new BackdeskException(ErrorCodes.IsolationCheckFailed, "Isolation check failed; nothing was sent.",
                new JsonObject { ["failed"] = Json.ToNode(iso.Failed), ["passed"] = Json.ToNode(iso.Passed) });
        }

        var before = await SnapshotAsync(s, hwnd, ct);
        var actionId = broker.Journal.Intent(op, s.Id, new JsonObject { ["hwnd"] = hwnd });
        InputResult result;
        try
        {
            result = await act(s, hwnd, ct);
        }
        catch (BackdeskException e)
        {
            broker.Journal.Complete(actionId, false, e.Code);
            throw;
        }
        catch (OperationCanceledException)
        {
            // pause, handoff or takeover, or the end of this holder's lease, interrupted the action
            var interrupted = StateError(s) ?? await leaseError();
            broker.Journal.Complete(actionId, false, interrupted?.Code ?? ErrorCodes.Cancelled);
            throw interrupted ?? new BackdeskException(ErrorCodes.Cancelled, $"{op} was cancelled before it completed.");
        }

        broker.Leases.Touch(s.Id);
        await Task.Delay(s.Spec.SettleMs, CancellationToken.None);
        var after = await SnapshotAsync(s, hwnd, CancellationToken.None);
        broker.Journal.Complete(actionId, true, null);
        var receipt = BuildReceipt(op, result, before, after, sw.ElapsedMilliseconds, s.Spec.LogText);
        s.LastReceipt = new JsonObject
        {
            ["operation"] = op, ["route"] = receipt.Route, ["at"] = broker.Clock.UtcNow, ["target"] = Json.ToNode(receipt.Target),
            ["frameChanged"] = receipt.Observed.FrameChanged, ["unverified"] = receipt.Unverified.Count,
        };
        return new JsonObject { ["receipt"] = Json.ToNode(receipt), ["isolation"] = Json.ToNode(iso) };
    }

    /// <summary>"length 3 -> 5", or the texts themselves when the session opted into logText.</summary>
    private static string? TextDiff(InputResult r, bool logText)
    {
        if (r.TextBefore is null && r.TextAfter is null)
        {
            return null;
        }

        static string Len(string? t) => t?.Length.ToString(CultureInfo.InvariantCulture) ?? "?";
        return logText
            ? $"{JsonValue.Create(r.TextBefore)?.ToJsonString() ?? "null"} -> {JsonValue.Create(r.TextAfter)?.ToJsonString() ?? "null"}"
            : $"length {Len(r.TextBefore)} -> {Len(r.TextAfter)}";
    }

    private static Receipt BuildReceipt(string op, InputResult r, Snapshot before, Snapshot after, long ms, bool logText)
    {
        var opened = after.Windows.Where(w => before.Windows.All(b => b.Hwnd != w.Hwnd)).ToList();
        var closed = before.Windows.Where(b => after.Windows.All(w => w.Hwnd != b.Hwnd)).ToList();
        bool? changed = before.Hash is null || after.Hash is null ? null : before.Hash != after.Hash;
        var unverified = new List<string>(r.Unverified);
        if (changed is null)
        {
            unverified.Add("frame_changed: target frame could not be captured before and after");
        }

        unverified.Add("app_semantics: whether the app acted on the input beyond frame and window changes");
        return new Receipt(op, r.Route, r.Target, r.Dispatched, r.Activated, new ObservedChanges(changed, TextDiff(r, logText), opened, closed), unverified, ms)
        {
            Accessibility = r.Accessibility,
        };
    }

    private async Task<Snapshot> SnapshotAsync(SessionRecord s, long hwnd, CancellationToken ct)
    {
        var windows = await broker.Backend.Sessions.ListWindowsAsync(s.Handle, ct);
        var top = windows.FirstOrDefault(w => w.Hwnd == hwnd)?.Hwnd ?? hwnd;
        try
        {
            var frame = await broker.Backend.Capture.CaptureWindowAsync(s.Handle, top, null, ct);
            return new Snapshot(frame.Hash, windows);
        }
        catch (BackdeskException)
        {
            return new Snapshot(null, windows);
        }
    }

    /// <summary>Target window from hwnd; must be one of the session's windows.</summary>
    public async Task<WindowRef> RequireWindowAsync(SessionRecord s, long hwnd, CancellationToken ct)
    {
        var windows = await broker.Backend.Sessions.ListWindowsAsync(s.Handle, ct);
        return windows.FirstOrDefault(w => w.Hwnd == hwnd)
            ?? throw new BackdeskException(ErrorCodes.TargetNotInSession, $"Window {hwnd} is not a window of session {s.Id}.",
                new JsonObject { ["hwnd"] = hwnd });
    }

    /// <summary>Resolves (x, y) to a window and window-px, via an observation when one is given.</summary>
    public async Task<(long Hwnd, int X, int Y)> ResolvePointAsync(SessionRecord s, JsonObject args, string xName, string yName, CancellationToken ct)
    {
        var x = Json.Int(args, xName, int.MinValue);
        var y = Json.Int(args, yName, int.MinValue);
        if (Json.Str(args, "observationId") is { } obsId)
        {
            var obs = broker.Observations.Get(obsId, s.Id);
            var windows = await broker.Backend.Sessions.ListWindowsAsync(s.Handle, ct);
            var (px, py) = ObservationStore.ToWindowPoint(obs, x, y);
            if (obs.Window is not null)
            {
                ObservationStore.CheckFresh(obs, windows.FirstOrDefault(w => w.Hwnd == obs.Window.Hwnd));
                return (obs.Window.Hwnd, px, py);
            }

            ObservationStore.CheckFreshDesktop(obs, windows);
            var hit = windows.FirstOrDefault(w => w.Bounds.Contains(px, py))
                ?? throw new BackdeskException(ErrorCodes.TargetNotInSession, $"No session window at desktop point ({px},{py}).");
            return (hit.Hwnd, px - hit.Bounds.X, py - hit.Bounds.Y);
        }

        var win = await RequireWindowAsync(s, Json.RequireLong(args, "hwnd"), ct);
        if (!new PixelRect(0, 0, win.Bounds.Width, win.Bounds.Height).Contains(x, y))
        {
            throw new BackdeskException(ErrorCodes.OutsideAuthorizedSurface, $"Point ({x},{y}) is outside window {win.Hwnd} ({win.Bounds.Width}x{win.Bounds.Height}).");
        }

        return (win.Hwnd, x, y);
    }

    private sealed record Snapshot(string? Hash, IReadOnlyList<WindowRef> Windows);
}
