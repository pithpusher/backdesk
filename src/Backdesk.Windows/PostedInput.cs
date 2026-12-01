using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>
/// Input by posted window messages to windows on the session desktop. Never uses SendInput or the host cursor.
/// Every method runs on the session thread.
/// </summary>
internal static class PostedInput
{
    private const uint WmMouseMove = 0x0200, WmMouseWheel = 0x020A, WmMouseHWheel = 0x020E, WmChar = 0x0102;
    private const uint WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105, WmCancelMode = 0x001F;
    private const int VkLButton = 0x01, VkRButton = 0x02, VkMButton = 0x04;

    public static InputResult Click(WinSession s, IntPtr top, int x, int y, MouseButton b, bool dbl)
    {
        if (Native.ClassName(top) == "#32768")
        {
            // measured: the menu loop closes the menu on posted clicks without choosing the item
            throw new BackdeskException(ErrorCodes.Unsupported,
                "Posted clicks do not choose items in a native menu (#32768). Use key up/down/enter (or the item's mnemonic) on the menu window.");
        }

        var activated = Activation.TryActivate(s, top, raise: true);
        var (target, cx, cy, _) = Windowing.MapPoint(top, x, y);
        var lp = Native.MakeLParam(cx, cy);
        var (down, mk) = Buttons(b);
        var sent = new List<string>();
        Post(target, WmMouseMove, 0, lp, sent, $"WM_MOUSEMOVE({cx},{cy})");
        Post(target, down, mk, lp, sent, $"{Name(down)}({cx},{cy})");
        Post(target, down + 1, 0, lp, sent, $"{Name(down + 1)}({cx},{cy})");
        if (dbl)
        {
            Post(target, down + 2, mk, lp, sent, $"{Name(down + 2)}({cx},{cy})");
            Post(target, down + 1, 0, lp, sent, $"{Name(down + 1)}({cx},{cy})");
        }

        return Finish("posted-message", target, sent, activated);
    }

    public static InputResult Scroll(WinSession s, IntPtr top, int x, int y, int dx, int dy)
    {
        var activated = Activation.TryActivate(s, top, raise: true);
        var (target, _, _, screen) = Windowing.MapPoint(top, x, y);
        var lp = Native.MakeLParam(screen.X, screen.Y); // wheel messages carry screen coordinates
        var sent = new List<string>();
        if (dy != 0)
        {
            Post(target, WmMouseWheel, (dy * 120) << 16, lp, sent, $"WM_MOUSEWHEEL({dy * 120})");
        }

        if (dx != 0)
        {
            Post(target, WmMouseHWheel, (dx * 120) << 16, lp, sent, $"WM_MOUSEHWHEEL({dx * 120})");
        }

        return Finish("posted-message", target, sent, activated);
    }

    /// <summary>WM_CHAR per UTF-16 unit (surrogate pairs as two units) to the focused control of the target thread.</summary>
    public static InputResult TypeText(WinSession s, IntPtr top, string text)
    {
        var activated = Activation.TryActivate(s, top);
        var focus = Activation.Focus(top);
        var before = Native.GetText(focus);
        foreach (var unit in text)
        {
            Native.PostMessageW(focus, WmChar, unit, 1);
        }

        var r = Finish("posted-message", focus, [$"WM_CHAR x{text.Length} (text length {text.Length})"], activated);
        return r with { TextBefore = before, TextAfter = StableText(focus) };
    }

    /// <summary>Modifiers via the attached thread's key state (GetKeyState sees them), keys via posted WM_KEYDOWN/UP.</summary>
    public static InputResult Key(WinSession s, IntPtr top, string key, IReadOnlyList<string> modifiers)
    {
        var vk = Keys.Parse(key);
        var mods = modifiers.Select(Keys.Modifier).ToList();
        var activated = Activation.TryActivate(s, top);
        var focus = Activation.Focus(top);
        var alt = mods.Contains(Keys.Alt);
        var sent = new List<string>();
        using (var state = KeyState.Attach(s, top))
        {
            state.Press([.. mods.SelectMany(Keys.WithSided)]);
            foreach (var m in mods)
            {
                Post(focus, alt ? WmSysKeyDown : WmKeyDown, m, Keys.LParam(m, false, alt), sent, $"KEYDOWN(0x{m:X2})");
            }

            Post(focus, alt ? WmSysKeyDown : WmKeyDown, vk, Keys.LParam(vk, false, alt), sent, $"KEYDOWN(0x{vk:X2})");
            Post(focus, alt ? WmSysKeyUp : WmKeyUp, vk, Keys.LParam(vk, true, alt), sent, $"KEYUP(0x{vk:X2})");
            foreach (var m in Enumerable.Reverse(mods))
            {
                Post(focus, alt ? WmSysKeyUp : WmKeyUp, m, Keys.LParam(m, true, alt), sent, $"KEYUP(0x{m:X2})");
            }

            Native.Sync(focus); // let the target read the key state before it is restored
        }

        return Finish("keystate+posted", focus, sent, activated);
    }

    /// <summary>Sent messages overtake posted ones, so read until the text stops changing (at most about 1 s).</summary>
    private static string? StableText(IntPtr hwnd)
    {
        var last = Native.GetText(hwnd);
        for (var i = 0; i < 25; i++)
        {
            Thread.Sleep(40);
            var now = Native.GetText(hwnd);
            if (now == last)
            {
                return now;
            }

            last = now;
        }

        return last;
    }

    public static InputResult DragBegin(WinSession s, IntPtr top, int x, int y, MouseButton b)
    {
        ReleaseAll(s);
        var activated = Activation.TryActivate(s, top, raise: true);
        var (target, cx, cy, _) = Windowing.MapPoint(top, x, y);
        var (down, mk) = Buttons(b);
        var held = s.Held;
        var state = KeyState.Attach(s, top);
        state.Press([b switch { MouseButton.Right => VkRButton, MouseButton.Middle => VkMButton, _ => VkLButton }]);
        held.SavedKeyState = state.Detach();
        held.AttachedThread = state.TargetThread;
        held.DragTarget = target;
        held.DragMessageUp = down + 1;
        held.DragLParam = mk;
        var lp = Native.MakeLParam(cx, cy);
        var sent = new List<string>();
        Post(target, WmMouseMove, 0, lp, sent, $"WM_MOUSEMOVE({cx},{cy})");
        Post(target, down, mk, lp, sent, $"{Name(down)}({cx},{cy})");
        return Finish("keystate+posted", target, sent, activated);
    }

    public static InputResult DragMove(WinSession s, IntPtr top, int x, int y)
    {
        var target = RequireDrag(s);
        var (cx, cy) = ClientOf(top, target, x, y);
        var sent = new List<string>();
        Post(target, WmMouseMove, s.Held.DragLParam, Native.MakeLParam(cx, cy), sent, $"WM_MOUSEMOVE({cx},{cy})");
        return Finish("keystate+posted", target, sent, null);
    }

    public static InputResult DragEnd(WinSession s, IntPtr top, int x, int y, bool cancel)
    {
        var target = RequireDrag(s);
        var (cx, cy) = ClientOf(top, target, x, y);
        var sent = new List<string>();
        Post(target, s.Held.DragMessageUp, 0, Native.MakeLParam(cx, cy), sent, $"{Name(s.Held.DragMessageUp)}({cx},{cy})");
        if (cancel)
        {
            Post(target, WmCancelMode, 0, 0, sent, "WM_CANCELMODE");
        }

        Native.Sync(target);
        s.Held.DragTarget = IntPtr.Zero;
        KeyState.Restore(s);
        return Finish("keystate+posted", target, sent, null);
    }

    /// <summary>Posts the up for a held button, cancels mode, restores key state and detaches.</summary>
    public static void ReleaseAll(WinSession s)
    {
        var h = s.Held;
        if (h.DragTarget != IntPtr.Zero && Native.IsWindow(h.DragTarget))
        {
            Native.PostMessageW(h.DragTarget, h.DragMessageUp, 0, 0);
            Native.PostMessageW(h.DragTarget, WmCancelMode, 0, 0);
            Native.Sync(h.DragTarget, 500);
        }

        h.DragTarget = IntPtr.Zero;
        KeyState.Restore(s);
    }

    private static IntPtr RequireDrag(WinSession s) => s.Held.DragTarget != IntPtr.Zero
        ? s.Held.DragTarget
        : throw new BackdeskException(ErrorCodes.InvalidArgument, "No drag in progress.");

    private static (int X, int Y) ClientOf(IntPtr top, IntPtr target, int x, int y)
    {
        Native.GetWindowRect(top, out var r);
        var p = Windowing.ToClient(target, new Native.Point { X = r.Left + x, Y = r.Top + y });
        return (p.X, p.Y);
    }

    private static (uint Down, IntPtr Mk) Buttons(MouseButton b) => b switch
    {
        MouseButton.Right => (0x0204u, 0x0002),
        MouseButton.Middle => (0x0207u, 0x0010),
        _ => (0x0201u, 0x0001),
    };

    private static string Name(uint msg) => msg switch
    {
        0x0201 => "WM_LBUTTONDOWN",
        0x0202 => "WM_LBUTTONUP",
        0x0203 => "WM_LBUTTONDBLCLK",
        0x0204 => "WM_RBUTTONDOWN",
        0x0205 => "WM_RBUTTONUP",
        0x0206 => "WM_RBUTTONDBLCLK",
        0x0207 => "WM_MBUTTONDOWN",
        0x0208 => "WM_MBUTTONUP",
        0x0209 => "WM_MBUTTONDBLCLK",
        _ => $"0x{msg:X4}",
    };

    private static void Post(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp, List<string> sent, string what)
    {
        if (!Native.PostMessageW(hwnd, msg, wp, lp))
        {
            throw new BackdeskException(ErrorCodes.WindowGone, $"PostMessage to {hwnd} failed; the window may be gone.");
        }

        sent.Add(what);
    }

    private static InputResult Finish(string route, IntPtr target, List<string> sent, bool? activated)
    {
        var processed = Native.Sync(target);
        return new InputResult(route, Windowing.Target(target), sent, activated)
        {
            Unverified = processed ? [] : ["processed: the target did not finish processing within 2 s"],
        };
    }
}
