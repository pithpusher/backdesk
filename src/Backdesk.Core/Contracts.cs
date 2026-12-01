using System.Text.Json.Nodes;

namespace Backdesk.Core;

/// <summary>Opaque backend session handle. Workflow code only reads the ids.</summary>
public sealed record SessionHandle(string SessionId, string DesktopName)
{
    /// <summary>Backend mode for this session when it differs from the backend's name (for example "visible-desktop").</summary>
    public string? Mode { get; init; }
}

/// <summary>An isolated place where apps run. One implementation per OS mechanism.</summary>
public interface ISessionBackend
{
    string Name { get; }

    Task<SessionHandle> StartAsync(string sessionId, SessionSpec spec, CancellationToken ct);

    Task StopAsync(SessionHandle session);

    /// <summary>Must pass before any input is sent. Never sends anything itself.</summary>
    Task<IsolationResult> CheckIsolationAsync(SessionHandle session, long hwnd, CancellationToken ct);

    Task<LaunchResult> LaunchAppAsync(SessionHandle session, string path, IReadOnlyList<string> args, string? workingDir, CancellationToken ct);

    /// <summary>Visible top-level, owned, dialog and menu windows of session processes, topmost first.</summary>
    Task<IReadOnlyList<WindowRef>> ListWindowsAsync(SessionHandle session, CancellationToken ct);

    /// <summary>Platform self-test. Must not send host input.</summary>
    Task<JsonObject> DoctorAsync(CancellationToken ct);
}

public interface ICapture
{
    Task<Frame> CaptureWindowAsync(SessionHandle session, long hwnd, CropRect? crop, CancellationToken ct);

    Task<Frame> CaptureDesktopAsync(SessionHandle session, CropRect? crop, CancellationToken ct);
}

/// <summary>Input in window-px (relative to the window's outer top-left).</summary>
public interface IInput
{
    Task<InputResult> ClickAsync(SessionHandle session, long hwnd, int x, int y, MouseButton button, CancellationToken ct);

    Task<InputResult> DoubleClickAsync(SessionHandle session, long hwnd, int x, int y, MouseButton button, CancellationToken ct);

    Task<InputResult> TypeTextAsync(SessionHandle session, long hwnd, string text, CancellationToken ct);

    Task<InputResult> KeyAsync(SessionHandle session, long hwnd, string key, IReadOnlyList<string> modifiers, CancellationToken ct);

    Task<InputResult> ScrollAsync(SessionHandle session, long hwnd, int x, int y, int deltaX, int deltaY, CancellationToken ct);

    Task<InputResult> DragBeginAsync(SessionHandle session, long hwnd, int x, int y, MouseButton button, CancellationToken ct);

    Task<InputResult> DragMoveAsync(SessionHandle session, long hwnd, int x, int y, CancellationToken ct);

    Task<InputResult> DragEndAsync(SessionHandle session, long hwnd, int x, int y, bool cancel, CancellationToken ct);

    /// <summary>Posts the up for every held button and key and clears key state.</summary>
    Task ReleaseAllAsync(SessionHandle session);
}

public interface IAccessibility
{
    /// <summary>"not_implemented" or "available".</summary>
    string UiaStatus { get; }

    Task<AccessTree> GetTreeAsync(SessionHandle session, long hwnd, CancellationToken ct);

    Task<InputResult> InvokeAsync(SessionHandle session, long hwnd, string nodeId, CancellationToken ct);

    Task<InputResult> SetTextAsync(SessionHandle session, long hwnd, string nodeId, string text, CancellationToken ct);
}

/// <summary>A running takeover: Ended completes with the end reason once the input desktop is back with the human.</summary>
public sealed record TakeoverRun(int GuardPid, bool DryRun, Task<string> Ended);

/// <summary>Human takeover of a session's desktop (the backend's guard owns the desktop switch).</summary>
public interface IHumanControl
{
    Task<TakeoverRun> BeginTakeoverAsync(SessionHandle session, int timeoutSeconds, bool dryRun, CancellationToken ct);

    /// <summary>Asks the guard to return the human to their desktop; Ended completes when it has.</summary>
    Task EndTakeoverAsync(SessionHandle session);
}

public interface IPermissionPolicy
{
    bool IsAppAllowed(string path);

    bool CanRead(string path);

    bool CanWrite(string path);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>Everything one OS backend provides.</summary>
public sealed record BackendSet(ISessionBackend Sessions, ICapture Capture, IInput Input, IAccessibility Accessibility, IHumanControl? Human = null);
