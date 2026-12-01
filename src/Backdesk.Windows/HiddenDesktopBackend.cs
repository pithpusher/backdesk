using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>
/// Windows backend driven by posted messages. Each session runs its apps on the user's own desktop (visible, the default)
/// or on a hidden Win32 desktop (CreateDesktop). Either way input never goes through the user's cursor or keyboard.
/// </summary>
public sealed class HiddenDesktopBackend : ISessionBackend, ICapture, IInput, IAccessibility, IHumanControl, IDisposable
{
    private readonly ConcurrentDictionary<string, WinSession> _sessions = new();
    private readonly ConcurrentDictionary<string, GuardProcess> _guards = new();

    public HiddenDesktopBackend(uint captureTimeoutMs = 3000) => CaptureTimeoutMs = captureTimeoutMs;

    public string Name => "hidden-desktop";

    /// <summary>UI Automation (FlaUI UIA3) is used for trees, set_text and windowless controls when it works; Win32 otherwise.</summary>
    public string UiaStatus => "available";

    public uint CaptureTimeoutMs { get; }

    /// <summary>The exe that runs `guard` (backdesk.exe). Without it takeover is unsupported.</summary>
    public string? GuardExe { get; init; }

    public BackendSet AsSet() => new(this, this, this, this, this);

    /// <summary>Raised before a pointer action in a visible session: session id, screen x, screen y, and whether it presses.</summary>
    public event Action<string, int, int, bool>? Pointer;

    /// <summary>Top-level windows of all visible sessions, topmost first (read-only Win32 calls; any thread on the user's desktop).</summary>
    public IReadOnlyList<WindowRef> VisibleSessionWindows() =>
        [.. _sessions.Values.Where(s => s.Visible).SelectMany(s =>
        {
            try
            {
                return Windowing.List(s);
            }
            catch (BackdeskException)
            {
                return [];
            }
        })];

    /// <summary>Makes the process per-monitor DPI aware (v2). Call once at startup.</summary>
    public static void EnableDpiAwareness() => Native.SetProcessDpiAwarenessContext(Native.DpiAwarenessPerMonitorV2);

    public Task<SessionHandle> StartAsync(string sessionId, SessionSpec spec, CancellationToken ct)
    {
        var s = WinSession.Create(sessionId, spec);
        _sessions[sessionId] = s;
        return Task.FromResult(new SessionHandle(sessionId, s.DesktopName) { Mode = s.Visible ? "visible-desktop" : null });
    }

    public async Task StopAsync(SessionHandle session)
    {
        if (_guards.TryGetValue(session.SessionId, out var guard))
        {
            guard.RequestEnd();
            if (await Task.WhenAny(guard.Ended, Task.Delay(5000)) != guard.Ended)
            {
                guard.Kill();
            }
        }

        if (_sessions.TryRemove(session.SessionId, out var s))
        {
            try
            {
                await s.Thread.RunAsync(() => PostedInput.ReleaseAll(s), CancellationToken.None, 3000);
            }
            catch (BackdeskException)
            {
            }

            s.Dispose();
        }
    }

    public Task<IsolationResult> CheckIsolationAsync(SessionHandle session, long hwnd, CancellationToken ct) =>
        On(session, s => Windowing.CheckIsolation(s, (IntPtr)hwnd), ct);

    public Task<LaunchResult> LaunchAppAsync(SessionHandle session, string path, IReadOnlyList<string> args, string? workingDir, CancellationToken ct) =>
        Task.FromResult(Get(session).Launch(path, args, workingDir));

    public Task<IReadOnlyList<WindowRef>> ListWindowsAsync(SessionHandle session, CancellationToken ct) =>
        On<IReadOnlyList<WindowRef>>(session, Windowing.List, ct);

    public Task<JsonObject> DoctorAsync(CancellationToken ct) => Task.Run(() => Doctor.Run(CaptureTimeoutMs), ct);

    public async Task<Frame> CaptureWindowAsync(SessionHandle session, long hwnd, CropRect? crop, CancellationToken ct)
    {
        var s = Get(session);
        RequireSessionWindow(s, (IntPtr)hwnd);
        return Capturer.ToFrame(await CaptureRawAsync(s, (IntPtr)hwnd, ct), crop);
    }

    public async Task<Frame> CaptureDesktopAsync(SessionHandle session, CropRect? crop, CancellationToken ct) =>
        Capturer.ToFrame(await CompositeAsync(Get(session), ct), crop);

    public Task<InputResult> ClickAsync(SessionHandle session, long hwnd, int x, int y, MouseButton button, CancellationToken ct) =>
        Pointing(session, hwnd, x, y, true, () => On(session, s => PostedInput.Click(s, (IntPtr)hwnd, x, y, button, false), ct));

    public Task<InputResult> DoubleClickAsync(SessionHandle session, long hwnd, int x, int y, MouseButton button, CancellationToken ct) =>
        Pointing(session, hwnd, x, y, true, () => On(session, s => PostedInput.Click(s, (IntPtr)hwnd, x, y, button, true), ct));

    public Task<InputResult> TypeTextAsync(SessionHandle session, long hwnd, string text, CancellationToken ct) =>
        On(session, s => PostedInput.TypeText(s, (IntPtr)hwnd, text), ct);

    public Task<InputResult> KeyAsync(SessionHandle session, long hwnd, string key, IReadOnlyList<string> modifiers, CancellationToken ct) =>
        On(session, s => PostedInput.Key(s, (IntPtr)hwnd, key, modifiers), ct);

    public Task<InputResult> ScrollAsync(SessionHandle session, long hwnd, int x, int y, int deltaX, int deltaY, CancellationToken ct) =>
        Pointing(session, hwnd, x, y, false, () => On(session, s => PostedInput.Scroll(s, (IntPtr)hwnd, x, y, deltaX, deltaY), ct));

    public Task<InputResult> DragBeginAsync(SessionHandle session, long hwnd, int x, int y, MouseButton button, CancellationToken ct) =>
        Pointing(session, hwnd, x, y, true, () => On(session, s => PostedInput.DragBegin(s, (IntPtr)hwnd, x, y, button), ct));

    public Task<InputResult> DragMoveAsync(SessionHandle session, long hwnd, int x, int y, CancellationToken ct) =>
        Pointing(session, hwnd, x, y, true, () => On(session, s => PostedInput.DragMove(s, (IntPtr)hwnd, x, y), ct));

    public Task<InputResult> DragEndAsync(SessionHandle session, long hwnd, int x, int y, bool cancel, CancellationToken ct) =>
        Pointing(session, hwnd, x, y, false, () => On(session, s => PostedInput.DragEnd(s, (IntPtr)hwnd, x, y, cancel), ct));

    public Task ReleaseAllAsync(SessionHandle session) =>
        _sessions.TryGetValue(session.SessionId, out var s)
            ? s.Thread.RunAsync(() => PostedInput.ReleaseAll(s), CancellationToken.None, 5000)
            : Task.CompletedTask;

    public async Task<AccessTree> GetTreeAsync(SessionHandle session, long hwnd, CancellationToken ct)
    {
        var s = Get(session);
        RequireSessionWindow(s, (IntPtr)hwnd);
        if (UseUia(s))
        {
            try
            {
                return await s.Helpers.RunAsync("uia tree " + hwnd, () => UiaTree.Get((IntPtr)hwnd), 8000, ErrorCodes.CaptureTimeout, ct, joinDesktop: false);
            }
            catch (Exception e) when (e is BackdeskException or COMException or TimeoutException)
            {
                // fall back to the Win32 control tree
            }
        }

        return await On(session, _ => new AccessTree("win32", Win32Tree.Get((IntPtr)hwnd)), ct);
    }

    /// <summary>Button-class controls with a window: posted BM_CLICK (never blocks on a modal). Others: UIA Invoke/Toggle/Select.</summary>
    public async Task<InputResult> InvokeAsync(SessionHandle session, long hwnd, string nodeId, CancellationToken ct)
    {
        var s = Get(session);
        var win32Button = await On(session, _ => Win32Tree.IsButton(nodeId), ct);
        if (win32Button || !UseUia(s))
        {
            return await On(session, x => Win32Tree.Invoke(x, (IntPtr)hwnd, nodeId), ct);
        }

        // joined to the session desktop for the same reason as set_text below: any input a UIA client synthesizes then fails instead of reaching the host
        return await s.Sandboxed.RunAsync("uia invoke " + nodeId, () => UiaTree.Invoke((IntPtr)hwnd, nodeId), 8000, ErrorCodes.CaptureTimeout, ct, joinDesktop: true);
    }

    /// <summary>
    /// Edit-class windows: WM_SETTEXT (measured: UIA SetValue on a WinForms TextBox takes about 2 s on a hidden desktop).
    /// Other controls: UIA ValuePattern when usable; else WM_SETTEXT.
    /// </summary>
    public async Task<InputResult> SetTextAsync(SessionHandle session, long hwnd, string nodeId, string text, CancellationToken ct)
    {
        var s = Get(session);
        if (UseUia(s) && !await On(session, _ => Win32Tree.IsEdit(nodeId), ct))
        {
            try
            {
                // joined to the session desktop: measured, SetValue from a thread on the human's desktop injected 2 keyboard events
                // into the host input stream per call (UIA client code); off the input desktop such injection fails instead
                if (await s.Sandboxed.RunAsync("uia set " + nodeId, () => UiaTree.SetText((IntPtr)hwnd, nodeId, text), 8000, ErrorCodes.CaptureTimeout, ct, joinDesktop: true) is { } r)
                {
                    return r;
                }
            }
            catch (Exception e) when (e is COMException or TimeoutException)
            {
                // fall back to WM_SETTEXT
            }
        }

        return await On(session, x => Win32Tree.SetText(x, (IntPtr)hwnd, nodeId, text), ct);
    }

    public Task<TakeoverRun> BeginTakeoverAsync(SessionHandle session, int timeoutSeconds, bool dryRun, CancellationToken ct)
    {
        var exe = GuardExe ?? throw new BackdeskException(ErrorCodes.Unsupported, "Takeover needs the backdesk executable (guard).");
        var s = Get(session);
        if (s.Visible)
        {
            throw new BackdeskException(ErrorCodes.Unsupported, "This session's windows are already on your desktop: click one to use it. Agent input to a window you are in is refused until you switch away.");
        }

        if (_guards.ContainsKey(s.Id))
        {
            throw new BackdeskException(ErrorCodes.HumanInControl, $"A takeover of session {s.Id} is already running.");
        }

        var guard = GuardProcess.Start(exe, s, timeoutSeconds, dryRun);
        _guards[s.Id] = guard;
        _ = guard.Ended.ContinueWith(_ => _guards.TryRemove(new KeyValuePair<string, GuardProcess>(s.Id, guard)), TaskScheduler.Default);
        return Task.FromResult(new TakeoverRun(guard.Pid, dryRun, guard.Ended));
    }

    public Task EndTakeoverAsync(SessionHandle session)
    {
        if (_guards.TryGetValue(session.SessionId, out var guard))
        {
            guard.RequestEnd();
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        foreach (var id in _sessions.Keys.ToList())
        {
            if (_sessions.TryRemove(id, out var s))
            {
                s.Dispose();
            }
        }
    }

    private Task<InputResult> Pointing(SessionHandle h, long hwnd, int x, int y, bool press, Func<Task<InputResult>> act)
    {
        if (Pointer is { } handler && Get(h).Visible && Native.GetWindowRect((IntPtr)hwnd, out var r))
        {
            handler(h.SessionId, r.Left + x, r.Top + y, press);
        }

        return act();
    }

    private WinSession Get(SessionHandle h) =>
        _sessions.TryGetValue(h.SessionId, out var s) ? s : throw new BackdeskException(ErrorCodes.SessionNotFound, $"No backend session {h.SessionId}.");

    private Task<T> On<T>(SessionHandle h, Func<WinSession, T> work, CancellationToken ct, int timeoutMs = 15000, string timeoutCode = ErrorCodes.InternalError)
    {
        var s = Get(h);
        return s.Thread.RunAsync(() => work(s), ct, timeoutMs, timeoutCode);
    }

    private static bool UseUia(WinSession s) => !string.Equals(s.Spec.Accessibility, "win32", StringComparison.OrdinalIgnoreCase);

    /// <summary>Capture on a disposable helper thread: a hang inside PrintWindow costs the caller the timeout, nothing more.</summary>
    private Task<Capturer.Pixels> CaptureRawAsync(WinSession s, IntPtr hwnd, CancellationToken ct) =>
        s.Helpers.RunAsync("capture " + hwnd.ToInt64(), () => Capturer.CaptureRaw(hwnd, CaptureTimeoutMs), (int)CaptureTimeoutMs + 2000, ErrorCodes.CaptureTimeout, ct);

    private static void RequireSessionWindow(WinSession s, IntPtr hwnd)
    {
        if (!Native.IsWindow(hwnd))
        {
            throw new BackdeskException(ErrorCodes.WindowGone, $"Window {hwnd} no longer exists.", new JsonObject { ["hwnd"] = hwnd.ToInt64() });
        }

        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (!s.InJob(pid))
        {
            // A window can outlive its killed process for a moment; that is "gone", not "someone else's".
            if (Capturer.IsGone(hwnd))
            {
                throw new BackdeskException(ErrorCodes.WindowGone, $"Window {hwnd} belongs to a process that has exited.", new JsonObject { ["hwnd"] = hwnd.ToInt64() });
            }

            throw new BackdeskException(ErrorCodes.TargetNotInSession, $"Window {hwnd} does not belong to session {s.Id}.");
        }
    }

    /// <summary>Visible session windows painted bottom-up onto a canvas the size of the primary monitor.</summary>
    private async Task<Capturer.Pixels> CompositeAsync(WinSession s, CancellationToken ct)
    {
        var windows = await s.Thread.RunAsync(() => Windowing.List(s), ct);
        int w = Native.GetSystemMetrics(0), h = Native.GetSystemMetrics(1);
        var canvas = new byte[w * h * 4];
        for (var i = 0; i < canvas.Length; i += 4)
        {
            canvas[i] = canvas[i + 1] = canvas[i + 2] = 0x30; // neutral backdrop, so an empty desktop is not "black"
        }

        var painted = new JsonArray();
        foreach (var win in Enumerable.Reverse(windows))
        {
            try
            {
                var px = await CaptureRawAsync(s, (IntPtr)win.Hwnd, ct);
                Capturer.Blit(canvas, w, h, px.Bgra, px.Width, px.Height, win.Bounds.X, win.Bounds.Y);
                painted.Add(new JsonObject { ["hwnd"] = win.Hwnd, ["route"] = px.Route });
            }
            catch (BackdeskException e)
            {
                painted.Add(new JsonObject { ["hwnd"] = win.Hwnd, ["error"] = e.Code });
            }
        }

        var diag = new JsonObject { ["windows"] = painted, ["dpi"] = (int)Native.GetDpiForSystem() };
        return new Capturer.Pixels(canvas, w, h, "composite", diag);
    }
}
