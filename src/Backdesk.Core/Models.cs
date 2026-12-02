using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Backdesk.Core;

public static class SessionStates
{
    public const string Running = "running";
    public const string Paused = "paused";
    public const string HumanControl = "human_control";
    public const string AwaitingHuman = "awaiting_human";
    public const string Stopped = "stopped";
}

public static class CoordinateSpaces
{
    public const string WindowPx = "window-px";
    public const string DesktopPx = "desktop-px";
}

/// <summary>What a session may do. Anything not listed is denied.</summary>
public sealed record SessionSpec
{
    public IReadOnlyList<string> AllowedApps { get; init; } = [];
    public IReadOnlyList<string> ReadableFolders { get; init; } = [];
    public IReadOnlyList<string> WritableFolders { get; init; } = [];
    public bool SaveCaptures { get; init; }
    public bool LogText { get; init; }

    /// <summary>Keep the last <see cref="HistorySteps"/> actions in memory so workflow_save can save some of them as a workflow.</summary>
    public bool History { get; init; } = true;

    public const int HistorySteps = 200;
    public int IdleSeconds { get; init; } = 15;
    public int TtlSeconds { get; init; } = 300;
    public int ObservationTtlSeconds { get; init; } = 30;
    public int SettleMs { get; init; } = 150;

    /// <summary>"auto" (UI Automation when it works, else the Win32 control tree) or "win32".</summary>
    public string Accessibility { get; init; } = "auto";

    public const string VisibleDesktop = "visible", HiddenDesktop = "hidden";

    /// <summary>"visible" (apps on the user's desktop, input posted without the user's cursor or keyboard) or "hidden".</summary>
    public string Desktop { get; init; } = VisibleDesktop;

    public bool Visible => string.Equals(Desktop, VisibleDesktop, StringComparison.OrdinalIgnoreCase);
}

public sealed record PixelRect(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

public sealed record SessionInfo(
    string MachineId, string SessionId, string Backend, string DesktopName, string State,
    string? LeaseHolder, int Windows, DateTimeOffset CreatedAt)
{
    /// <summary>Why the agent asked for a human (awaiting_human).</summary>
    public string? Reason { get; init; }

    /// <summary>Topmost session window (the hidden desktop has no foreground window of its own).</summary>
    public WindowRef? ActiveWindow { get; init; }

    public JsonObject? LastReceipt { get; init; }

    /// <summary>Recent receipt summaries, oldest first: operation, route, at, target, frameChanged, and x/y when given.</summary>
    public JsonArray? Recent { get; init; }

    public JsonObject? Takeover { get; init; }

    public string? LastTakeoverEnd { get; init; }
}

public sealed record Lease(
    string LeaseId, string AgentId, string SessionId, DateTimeOffset AcquiredAt,
    DateTimeOffset LastInputAt, DateTimeOffset ExpiresAt)
{
    [JsonIgnore]
    public string ConnectionId { get; init; } = "";
}

/// <summary>A top-level window (including owned dialogs and menus) of a session process.</summary>
public sealed record WindowRef(
    string SessionId, long Hwnd, int Pid, string Title, string Class, PixelRect Bounds, int Dpi,
    long? OwnerHwnd, bool IsDialog);

/// <summary>A capture the agent may act on. Frame is the authorized surface in window-px (or desktop-px).</summary>
public sealed record Observation(
    string ObservationId, string SessionId, WindowRef? Window, DateTimeOffset CapturedAt, PixelRect Bounds,
    int Dpi, string CoordinateSpace, string FrameHash, PixelRect Frame)
{
    /// <summary>desktop-px only: the visible session windows, topmost first, when the desktop was observed.</summary>
    public IReadOnlyList<WindowRef>? DesktopWindows { get; init; }
}

public sealed record CropRect(int X, int Y, int Width, int Height);

/// <summary>A captured image. Png is not serialized into results directly.</summary>
public sealed record Frame(int Width, int Height, string Route, string Hash, JsonObject Diagnostics)
{
    [JsonIgnore]
    public byte[] Png { get; init; } = [];
}

public sealed record TargetInfo(long Hwnd, string Class, string Title, string? Control);

public sealed record ObservedChanges(
    bool? FrameChanged, string? TextDiff, IReadOnlyList<WindowRef> WindowsOpened, IReadOnlyList<WindowRef> WindowsClosed);

/// <summary>What an action did, what changed, and what nobody checked.</summary>
public sealed record Receipt(
    string Operation, string Route, TargetInfo Target, IReadOnlyList<string> Dispatched, bool? Activated,
    ObservedChanges Observed, IReadOnlyList<string> Unverified, long DurationMs)
{
    /// <summary>"uia" or "win32" for invoke/set_text; null for posted input.</summary>
    public string? Accessibility { get; init; }
}

/// <summary>Backend answer for one input call, before the workflow adds observed changes.</summary>
public sealed record InputResult(string Route, TargetInfo Target, IReadOnlyList<string> Dispatched, bool? Activated)
{
    public IReadOnlyList<string> Unverified { get; init; } = [];

    public string? Accessibility { get; init; }

    /// <summary>Target control text before and after (receipt textDiff; never logged unless logText).</summary>
    public string? TextBefore { get; init; }

    public string? TextAfter { get; init; }
}

public sealed record IsolationResult(bool Ok, IReadOnlyList<string> Passed, IReadOnlyList<string> Failed);

public sealed record AccessNode(
    string Id, string? ParentId, string Role, string Name, PixelRect Bounds, bool Enabled, bool Visible,
    int ControlId, long Hwnd)
{
    /// <summary>Control value (UIA ValuePattern) when the provider exposes one.</summary>
    public string? Value { get; init; }
}

/// <summary>A control tree and the provider that produced it ("uia" or "win32").</summary>
public sealed record AccessTree(string Accessibility, IReadOnlyList<AccessNode> Nodes);

public sealed record LaunchResult(int Pid, string Path);

public enum MouseButton
{
    Left,
    Right,
    Middle,
}
