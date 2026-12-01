using System.Globalization;
using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>Control tree from Win32 child windows (fallback when UI Automation fails). Session thread only.</summary>
internal static class Win32Tree
{
    private const uint BmClick = 0x00F5, WmSetText = 0x000C;

    public static List<AccessNode> Get(IntPtr top)
    {
        if (!Native.IsWindow(top))
        {
            throw new BackdeskException(ErrorCodes.WindowGone, $"Window {top} no longer exists.");
        }

        Native.GetWindowRect(top, out var tr);
        var children = new List<IntPtr>();
        Native.EnumWindowsProc cb = (h, _) =>
        {
            children.Add(h);
            return true;
        };
        Native.EnumChildWindows(top, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return [.. children.Select(h =>
        {
            Native.GetWindowRect(h, out var r);
            var parent = Native.GetAncestor(h, Native.GaParent);
            return new AccessNode(Id(h), parent == top || parent == IntPtr.Zero ? null : Id(parent), Native.ClassName(h),
                Native.GetText(h, 500) ?? Native.Title(h), new PixelRect(r.Left - tr.Left, r.Top - tr.Top, r.Width, r.Height),
                Native.IsWindowEnabled(h), Native.IsWindowVisible(h), Native.GetDlgCtrlID(h), h.ToInt64());
        })];
    }

    /// <summary>Clicks a button-class control through the control (BM_CLICK, posted so a modal handler cannot block us).</summary>
    public static InputResult Invoke(WinSession s, IntPtr top, string nodeId)
    {
        var h = Resolve(top, nodeId);
        var cls = Native.ClassName(h);
        if (!cls.Contains("BUTTON", StringComparison.OrdinalIgnoreCase))
        {
            throw new BackdeskException(ErrorCodes.Unsupported, $"Win32 invoke supports button controls only (got {cls}); UI Automation is off or failed for this control.");
        }

        var activated = Activation.TryActivate(s, top);
        Native.PostMessageW(h, BmClick, 0, 0);
        var processed = Native.Sync(h);
        return new InputResult("win32-control", Windowing.Target(h), ["BM_CLICK"], activated)
        {
            Unverified = processed ? [] : ["processed: the control did not finish processing within 2 s"],
            Accessibility = "win32",
        };
    }

    /// <summary>Replaces a control's text with WM_SETTEXT and reads it back.</summary>
    public static InputResult SetText(WinSession s, IntPtr top, string nodeId, string text)
    {
        var h = Resolve(top, nodeId);
        var before = Native.GetText(h);
        if (Native.SendMessageTimeoutString(h, WmSetText, 0, text, Native.SmtoAbortIfHung, 2000, out _) == IntPtr.Zero)
        {
            throw new BackdeskException(ErrorCodes.CaptureTimeout, "The control did not accept WM_SETTEXT within 2 s.");
        }

        var readBack = Native.GetText(h);
        return new InputResult("win32-control", Windowing.Target(h), [$"WM_SETTEXT (text length {text.Length})"], null)
        {
            Unverified = readBack == text ? [] : ["text_readback: WM_GETTEXT did not return the text that was set"],
            Accessibility = "win32",
            TextBefore = before,
            TextAfter = readBack,
        };
    }

    /// <summary>True when nodeId names a live button-class window (invoke then uses posted BM_CLICK).</summary>
    public static bool IsButton(string nodeId) => ClassContains(nodeId, "BUTTON");

    /// <summary>True when nodeId names a live edit-class window (set_text then uses WM_SETTEXT).</summary>
    public static bool IsEdit(string nodeId) => ClassContains(nodeId, "EDIT");

    private static bool ClassContains(string nodeId, string part) =>
        nodeId.StartsWith('h') && long.TryParse(nodeId.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var v)
        && Native.IsWindow((IntPtr)v) && Native.ClassName((IntPtr)v).Contains(part, StringComparison.OrdinalIgnoreCase);

    private static string Id(IntPtr h) => "h" + h.ToInt64().ToString(CultureInfo.InvariantCulture);

    private static IntPtr Resolve(IntPtr top, string nodeId)
    {
        if (!nodeId.StartsWith('h') || !long.TryParse(nodeId.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var v))
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, $"Bad nodeId '{nodeId}'.");
        }

        var h = (IntPtr)v;
        if (!Native.IsWindow(h))
        {
            throw new BackdeskException(ErrorCodes.WindowGone, $"Control {nodeId} no longer exists.");
        }

        if (Native.GetAncestor(h, Native.GaRoot) != top)
        {
            throw new BackdeskException(ErrorCodes.TargetNotInSession, $"Control {nodeId} is not inside window {top}.");
        }

        return h;
    }
}
