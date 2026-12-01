using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Core.Tests;

/// <summary>In-memory backend: records every call, never touches the OS.</summary>
internal sealed class FakeBackend : ISessionBackend, ICapture, IInput, IAccessibility, IHumanControl
{
    private int _hashCounter;

    public List<string> Calls { get; } = [];

    public Dictionary<string, List<WindowRef>> Windows { get; } = [];

    public bool IsolationOk { get; set; } = true;

    public bool ChangeFrameOnInput { get; set; } = true;

    public string Name => "fake";

    public string UiaStatus => "not_implemented";

    public TaskCompletionSource<string>? TakeoverEnded { get; private set; }

    /// <summary>When set, a click is recorded and then waits for this (or its cancellation): a long-running action.</summary>
    public TaskCompletionSource? BlockClick { get; set; }

    /// <summary>When set, drag begin runs as background work that waits for this, like a queued session-thread call.</summary>
    public TaskCompletionSource? BlockDragBegin { get; set; }

    /// <summary>The drag target window is gone: drag move and end fail the way PostMessage does.</summary>
    public bool DragWindowDestroyed { get; set; }

    /// <summary>A button is held down (drag begun and not ended or released).</summary>
    public bool ButtonHeld { get; private set; }

    /// <summary>Key state is attached to the target thread (as during a drag).</summary>
    public bool KeyStateAttached { get; private set; }

    /// <summary>Runs after a launch (e.g. a launcher process opening a window from another process).</summary>
    public Action<SessionHandle>? OnLaunch { get; set; }

    private Task _pendingBegin = Task.CompletedTask;

    public BackendSet AsSet() => new(this, this, this, this, this);

    public WindowRef AddWindow(string sessionId, long hwnd, string title, PixelRect? bounds = null, int pid = 100)
    {
        var w = new WindowRef(sessionId, hwnd, pid, title, "FakeClass", bounds ?? new PixelRect(0, 0, 200, 100), 96, null, false);
        Windows[sessionId].Add(w);
        return w;
    }

    public Task<SessionHandle> StartAsync(string sessionId, SessionSpec spec, CancellationToken ct)
    {
        Windows[sessionId] = [];
        return Task.FromResult(new SessionHandle(sessionId, "fake_" + sessionId));
    }

    public Task StopAsync(SessionHandle session)
    {
        Calls.Add("stop:" + session.SessionId);
        return Task.CompletedTask;
    }

    public Task<IsolationResult> CheckIsolationAsync(SessionHandle session, long hwnd, CancellationToken ct) =>
        Task.FromResult(IsolationOk ? new IsolationResult(true, ["fake"], []) : new IsolationResult(false, [], ["fake_failed"]));

    public Task<LaunchResult> LaunchAppAsync(SessionHandle session, string path, IReadOnlyList<string> args, string? workingDir, CancellationToken ct)
    {
        Calls.Add("launch:" + path);
        OnLaunch?.Invoke(session);
        return Task.FromResult(new LaunchResult(100, path));
    }

    public Task<IReadOnlyList<WindowRef>> ListWindowsAsync(SessionHandle session, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<WindowRef>>([.. Windows[session.SessionId]]);

    public Task<JsonObject> DoctorAsync(CancellationToken ct) =>
        Task.FromResult(new JsonObject { ["checks"] = new JsonArray(), ["supported"] = "verified" });

    public Task<Frame> CaptureWindowAsync(SessionHandle session, long hwnd, CropRect? crop, CancellationToken ct)
    {
        if (!Windows[session.SessionId].Any(w => w.Hwnd == hwnd))
        {
            throw new BackdeskException(ErrorCodes.WindowGone, "gone");
        }

        return Task.FromResult(MakeFrame());
    }

    public Task<Frame> CaptureDesktopAsync(SessionHandle session, CropRect? crop, CancellationToken ct) => Task.FromResult(MakeFrame());

    private Frame MakeFrame() => new(200, 100, "fake", "h" + _hashCounter, new JsonObject()) { Png = [1, 2, 3] };

    private Task<InputResult> Record(string what, long hwnd)
    {
        Calls.Add(what);
        if (ChangeFrameOnInput)
        {
            _hashCounter++;
        }

        return Task.FromResult(new InputResult("fake-route", new TargetInfo(hwnd, "FakeClass", "t", null), [what], true));
    }

    public async Task<InputResult> ClickAsync(SessionHandle s, long hwnd, int x, int y, MouseButton b, CancellationToken ct)
    {
        var r = await Record($"click:{x},{y}:{b}", hwnd);
        if (BlockClick is { } block)
        {
            await block.Task.WaitAsync(ct);
        }

        return r;
    }

    public Task<InputResult> DoubleClickAsync(SessionHandle s, long hwnd, int x, int y, MouseButton b, CancellationToken ct) => Record($"dbl:{x},{y}", hwnd);

    public Task<InputResult> TypeTextAsync(SessionHandle s, long hwnd, string text, CancellationToken ct) => Record("type:" + text.Length, hwnd);

    public Task<InputResult> KeyAsync(SessionHandle s, long hwnd, string key, IReadOnlyList<string> modifiers, CancellationToken ct) =>
        Record("key:" + string.Join("+", modifiers.Append(key)), hwnd);

    public Task<InputResult> ScrollAsync(SessionHandle s, long hwnd, int x, int y, int dx, int dy, CancellationToken ct) => Record($"scroll:{dx},{dy}", hwnd);

    /// <summary>Like the session thread: the call keeps running after the caller stops waiting for it.</summary>
    public Task<InputResult> DragBeginAsync(SessionHandle s, long hwnd, int x, int y, MouseButton b, CancellationToken ct)
    {
        var gate = BlockDragBegin?.Task ?? Task.CompletedTask;
        var work = Task.Run(async () =>
        {
            await gate;
            ButtonHeld = KeyStateAttached = true;
            return await Record($"down:{x},{y}", hwnd);
        }, CancellationToken.None);
        _pendingBegin = work;
        return work.WaitAsync(ct);
    }

    public Task<InputResult> DragMoveAsync(SessionHandle s, long hwnd, int x, int y, CancellationToken ct) =>
        DragWindowDestroyed ? throw new BackdeskException(ErrorCodes.WindowGone, "PostMessage failed") : Record($"move:{x},{y}", hwnd);

    public async Task<InputResult> DragEndAsync(SessionHandle s, long hwnd, int x, int y, bool cancel, CancellationToken ct)
    {
        await _pendingBegin;
        if (!ButtonHeld)
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, "No drag in progress.");
        }

        if (DragWindowDestroyed)
        {
            throw new BackdeskException(ErrorCodes.WindowGone, "PostMessage failed");
        }

        ButtonHeld = KeyStateAttached = false;
        return await Record(cancel ? "cancel" : $"up:{x},{y}", hwnd);
    }

    public async Task ReleaseAllAsync(SessionHandle session)
    {
        await _pendingBegin;
        ButtonHeld = KeyStateAttached = false;
        Calls.Add("releaseAll:" + session.SessionId);
    }

    public Task<AccessTree> GetTreeAsync(SessionHandle s, long hwnd, CancellationToken ct) =>
        Task.FromResult(new AccessTree("fake-a11y",
        [
            new AccessNode("n1", null, "Edit", "hello world", new PixelRect(0, 0, 10, 10), true, true, 1, 1001),
            new AccessNode("n2", null, "Static", "Done", new PixelRect(0, 0, 10, 10), true, true, 2, 1002),
        ]));

    public Task<InputResult> InvokeAsync(SessionHandle s, long hwnd, string nodeId, CancellationToken ct) => Record("invoke:" + nodeId, hwnd);

    public async Task<InputResult> SetTextAsync(SessionHandle s, long hwnd, string nodeId, string text, CancellationToken ct) =>
        (await Record("settext:" + nodeId, hwnd)) with { Accessibility = "fake-a11y", TextBefore = "hello world", TextAfter = text };

    public Task<TakeoverRun> BeginTakeoverAsync(SessionHandle session, int timeoutSeconds, bool dryRun, CancellationToken ct)
    {
        Calls.Add($"takeover:{session.SessionId}:{timeoutSeconds}:{dryRun}");
        TakeoverEnded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        return Task.FromResult(new TakeoverRun(4242, dryRun, TakeoverEnded.Task));
    }

    public Task EndTakeoverAsync(SessionHandle session)
    {
        Calls.Add("takeover_end:" + session.SessionId);
        TakeoverEnded?.TrySetResult("session_end");
        return Task.CompletedTask;
    }
}
