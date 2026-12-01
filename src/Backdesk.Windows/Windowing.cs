using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>Window enumeration, isolation checks and point mapping. Call on the session thread.</summary>
internal static class Windowing
{
    /// <summary>Visible top-level windows (incl. owned windows, #32770 dialogs, #32768 menus) of job processes, topmost first.</summary>
    public static List<WindowRef> List(WinSession s)
    {
        var found = new List<IntPtr>();
        Native.EnumWindowsProc cb = (h, _) =>
        {
            found.Add(h);
            return true;
        };
        Native.EnumDesktopWindows(s.Desktop, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        var inJob = new Dictionary<uint, bool>();
        var result = new List<WindowRef>();
        foreach (var h in found)
        {
            if (!Native.IsWindowVisible(h))
            {
                continue;
            }

            Native.GetWindowThreadProcessId(h, out var pid);
            if (!inJob.TryGetValue(pid, out var ok))
            {
                ok = inJob[pid] = s.InJob(pid);
            }

            if (ok && Describe(s.Id, h) is { } w && w.Bounds.Width > 0 && w.Bounds.Height > 0)
            {
                result.Add(w);
            }
        }

        return result;
    }

    public static WindowRef? Describe(string sessionId, IntPtr h)
    {
        if (!Native.IsWindow(h) || !Native.GetWindowRect(h, out var r))
        {
            return null;
        }

        Native.GetWindowThreadProcessId(h, out var pid);
        var owner = Native.GetWindow(h, Native.GwOwner);
        var cls = Native.ClassName(h);
        return new WindowRef(sessionId, h.ToInt64(), (int)pid, Native.Title(h), cls, new PixelRect(r.Left, r.Top, r.Width, r.Height),
            (int)Native.GetDpiForWindow(h), owner == IntPtr.Zero ? null : owner.ToInt64(), cls == "#32770");
    }

    /// <summary>Fail-closed isolation check; sends nothing.</summary>
    public static IsolationResult CheckIsolation(WinSession s, IntPtr hwnd)
    {
        var passed = new List<string>();
        var failed = new List<string>();
        void Check(bool ok, string pass, string fail) => (ok ? passed : failed).Add(ok ? pass : fail);

        var input = InputDesktopName();
        if (s.Visible)
        {
            Check(input is not null, $"input_desktop_readable ({input})", "input_desktop_unreadable (workstation locked or secure desktop active)");
            Check(!UserIsIn(hwnd), "user_not_in_target_window",
                "user_in_target_window (the window, or one it owns, is your foreground window; switch away and the agent continues)");
        }
        else
        {
            Check(input is not null && !string.Equals(input, s.DesktopName, StringComparison.OrdinalIgnoreCase),
                $"input_desktop_is_not_session ({input})",
                input is null ? "input_desktop_unreadable (workstation locked or secure desktop active)" : "session_desktop_is_input_desktop");
        }

        var valid = Native.IsWindow(hwnd);
        var pid = 0u;
        var tid = valid ? Native.GetWindowThreadProcessId(hwnd, out pid) : 0u;
        var threadDesk = tid == 0 ? null : Native.ObjectName(Native.GetThreadDesktop(tid));
        Check(string.Equals(threadDesk, s.DesktopName, StringComparison.OrdinalIgnoreCase),
            "target_thread_on_session_desktop", $"target_thread_desktop_is_{threadDesk ?? "unknown"}");
        Check(valid && s.InJob(pid), "target_valid_and_in_session_job", valid ? "target_process_not_in_session_job" : "target_window_invalid");
        return new IsolationResult(failed.Count == 0, passed, failed);
    }

    /// <summary>
    /// Visible mode's per-window lock: true when the foreground window shares the target's root owner. Posted input and
    /// shared key state would mix with the user's own typing there.
    /// </summary>
    public static bool UserIsIn(IntPtr hwnd)
    {
        var fg = Native.GetForegroundWindow();
        return fg != IntPtr.Zero && Native.GetAncestor(fg, Native.GaRootOwner) == Native.GetAncestor(hwnd, Native.GaRootOwner);
    }

    public static string? InputDesktopName()
    {
        var h = Native.OpenInputDesktop(0, false, Native.DesktopReadObjects);
        if (h == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Native.ObjectName(h);
        }
        finally
        {
            Native.CloseDesktop(h);
        }
    }

    /// <summary>Maps window-px of a top-level window to the deepest child at that point and its client coordinates.</summary>
    public static (IntPtr Target, int X, int Y, Native.Point Screen) MapPoint(IntPtr top, int wx, int wy)
    {
        if (!Native.GetWindowRect(top, out var r))
        {
            throw new BackdeskException(ErrorCodes.WindowGone, $"Window {top} no longer exists.");
        }

        var screen = new Native.Point { X = r.Left + wx, Y = r.Top + wy };
        var target = top;
        for (var depth = 0; depth < 32; depth++)
        {
            var client = ToClient(target, screen);
            var child = Native.RealChildWindowFromPoint(target, client);
            if (child == IntPtr.Zero || child == target)
            {
                child = Native.ChildWindowFromPointEx(target, client, Native.CwpSkipInvisible | Native.CwpSkipTransparent);
            }

            if (child == IntPtr.Zero || child == target)
            {
                break;
            }

            target = child;
        }

        var c = ToClient(target, screen);
        return (target, c.X, c.Y, screen);
    }

    public static Native.Point ToClient(IntPtr hwnd, Native.Point screen)
    {
        var p = screen;
        Native.ScreenToClient(hwnd, ref p);
        return p;
    }

    public static TargetInfo Target(IntPtr hwnd) =>
        new(hwnd.ToInt64(), Native.ClassName(hwnd), Native.Title(hwnd), Native.GetDlgCtrlID(hwnd) is var id and not 0 ? "id:" + id : null);
}
