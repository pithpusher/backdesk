using System.Runtime.InteropServices;

namespace Backdesk.Desktop.Tests;

/// <summary>Read-only host probes for the tests, plus SetWindowPos and PostMessage on a session desktop thread.</summary>
internal static class HostWin32
{
    private const uint SwpNoSize = 0x0001, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010, SwpNoMove = 0x0002;

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    public sealed record HostWindow(long Hwnd, string Title, bool Minimized);

    public static long Foreground() => GetForegroundWindow().ToInt64();

    /// <summary>Host cursor position, compared only (never stored or reported) to count cursor movement.</summary>
    public static (int X, int Y) Cursor() => GetCursorPos(out var p) ? (p.X, p.Y) : (int.MinValue, int.MinValue);

    /// <summary>Visible titled top-level windows of the test process's (host) desktop.</summary>
    public static List<HostWindow> VisibleWindows()
    {
        var list = new List<HostWindow>();
        EnumProc cb = (h, _) =>
        {
            if (IsWindowVisible(h))
            {
                var buf = new char[512];
                var n = GetWindowTextW(h, buf, buf.Length);
                if (n > 0)
                {
                    list.Add(new HostWindow(h.ToInt64(), new string(buf, 0, n), IsIconic(h)));
                }
            }

            return true;
        };
        EnumWindows(cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return list;
    }

    /// <summary>Moves or resizes a window from a thread attached to the session desktop (no activation).</summary>
    public static void MoveOnDesktop(string desktopName, long hwnd, int dx, int dy, int dw, int dh) => OnDesktop(desktopName, () =>
    {
        GetWindowRect((IntPtr)hwnd, out var r);
        var flags = SwpNoZOrder | SwpNoActivate | (dx == 0 && dy == 0 ? SwpNoMove : 0) | (dw == 0 && dh == 0 ? SwpNoSize : 0);
        if (!SetWindowPos((IntPtr)hwnd, IntPtr.Zero, r.Left + dx, r.Top + dy, r.Right - r.Left + dw, r.Bottom - r.Top + dh, flags))
        {
            throw new InvalidOperationException("SetWindowPos failed: " + Marshal.GetLastPInvokeError());
        }
    });

    /// <summary>Moves a window on the session desktop to (x, y), optionally on top of the z-order (no activation).</summary>
    public static void PlaceOnDesktop(string desktopName, long hwnd, int x, int y, bool top = false) => OnDesktop(desktopName, () =>
    {
        if (!SetWindowPos((IntPtr)hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoActivate | (top ? 0 : SwpNoZOrder)))
        {
            throw new InvalidOperationException("SetWindowPos failed: " + Marshal.GetLastPInvokeError());
        }
    });

    public static (int Left, int Top, int Right, int Bottom) WindowRect(long hwnd)
    {
        GetWindowRect((IntPtr)hwnd, out var r);
        return (r.Left, r.Top, r.Right, r.Bottom);
    }

    /// <summary>Finds a top-level window by exact title on a desktop (e.g. the takeover guard bar).</summary>
    public static long FindOnDesktop(string desktopName, string title)
    {
        long found = 0;
        OnDesktop(desktopName, () =>
        {
            var desk = GetThreadDesktop(GetCurrentThreadId());
            EnumProc cb = (h, _) =>
            {
                var buf = new char[512];
                var n = GetWindowTextW(h, buf, buf.Length);
                if (new string(buf, 0, Math.Max(0, n)) == title)
                {
                    found = h.ToInt64();
                }

                return true;
            };
            EnumDesktopWindows(desk, cb, IntPtr.Zero);
            GC.KeepAlive(cb);
        });
        return found;
    }

    /// <summary>Posts a message from a thread joined to the desktop (simulates WM_HOTKEY or BM_CLICK on the guard).</summary>
    public static void PostOnDesktop(string desktopName, long hwnd, uint msg, nint wParam, nint lParam) =>
        OnDesktop(desktopName, () => PostMessageW((IntPtr)hwnd, msg, wParam, lParam));

    public static int SystemDpi() => (int)GetDpiForSystem();

    private static void OnDesktop(string desktopName, Action work)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            var desk = OpenDesktopW(desktopName, 0, false, 0x10000000);
            try
            {
                if (desk == IntPtr.Zero || !SetThreadDesktop(desk))
                {
                    throw new InvalidOperationException("Cannot join session desktop: " + Marshal.GetLastPInvokeError());
                }

                work();
            }
            catch (InvalidOperationException e)
            {
                error = e;
            }
            finally
            {
                if (desk != IntPtr.Zero)
                {
                    CloseDesktop(desk);
                }
            }
        });
        t.Start();
        t.Join();
        if (error is not null)
        {
            throw error;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point p);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, [Out] char[] text, int max);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenDesktopW(string name, uint flags, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool EnumDesktopWindows(IntPtr desktop, EnumProc proc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
