using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>Activation and focus on the session desktop (never the host's).</summary>
internal static class Activation
{
    /// <summary>
    /// Makes the target top-level window active on its own desktop; false when it could not. With raise (mouse input) it is
    /// also put on top of the session desktop's z-order first, as a real click would: apps such as WinForms buttons check
    /// WindowFromPoint and ignore a click on a covered control.
    /// </summary>
    public static bool TryActivate(WinSession s, IntPtr top, bool raise = false)
    {
        if (!Native.IsWindowEnabled(top) || Native.ClassName(top) == "#32768")
        {
            return false; // disabled by a modal dialog (target the dialog), or a popup menu (activation would close it)
        }

        // SetActiveWindow and SetWindowPos send to the target thread; never block the session thread on a hung app
        if (Native.IsHungAppWindow(top) || Native.SendMessageTimeoutW(top, 0, 0, 0, Native.SmtoAbortIfHung, 1000, out _) == IntPtr.Zero)
        {
            return false;
        }

        if (raise)
        {
            Raise(s, top);
        }

        var tid = Native.GetWindowThreadProcessId(top, out _);
        if (Gui(tid).HwndActive == top)
        {
            return true;
        }

        var self = Native.GetCurrentThreadId();
        var alreadyAttached = s.Held.SavedKeyState is not null && s.Held.AttachedThread == tid;
        if (!alreadyAttached && !Native.AttachThreadInput(self, tid, true))
        {
            return false;
        }

        try
        {
            Native.SetActiveWindow(top);
        }
        finally
        {
            if (!alreadyAttached)
            {
                Native.AttachThreadInput(self, tid, false);
            }
        }

        return Gui(tid).HwndActive == top;
    }

    /// <summary>
    /// Puts the target on top of the session desktop's z-order. HWND_TOP alone is ignored for a background process while
    /// another session window is active, so session windows that cover the target are sent to the bottom instead.
    /// Only windows of the session's own job are moved; nothing on the host desktop is touched.
    /// </summary>
    private static void Raise(WinSession s, IntPtr top)
    {
        const uint flags = Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate;
        Native.SetWindowPos(top, IntPtr.Zero, 0, 0, 0, 0, flags);
        var windows = Windowing.List(s);
        var target = windows.FirstOrDefault(w => w.Hwnd == top.ToInt64());
        if (target is null)
        {
            return;
        }

        foreach (var w in windows.TakeWhile(w => w.Hwnd != target.Hwnd))
        {
            var related = w.OwnerHwnd == target.Hwnd || target.OwnerHwnd == w.Hwnd || w.Class == "#32768";
            if (!related && Intersects(w.Bounds, target.Bounds))
            {
                Native.SetWindowPos((IntPtr)w.Hwnd, (IntPtr)1, 0, 0, 0, 0, flags); // HWND_BOTTOM
            }
        }
    }

    private static bool Intersects(PixelRect a, PixelRect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    /// <summary>The focused window of the target's GUI thread, else its active window, else the target.</summary>
    public static IntPtr Focus(IntPtr top)
    {
        var g = Gui(Native.GetWindowThreadProcessId(top, out _));
        return g.HwndFocus != IntPtr.Zero ? g.HwndFocus : g.HwndActive != IntPtr.Zero ? g.HwndActive : top;
    }

    public static Native.GuiThreadInfo Gui(uint tid)
    {
        var g = new Native.GuiThreadInfo { CbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.GuiThreadInfo>() };
        Native.GetGUIThreadInfo(tid, ref g);
        return g;
    }
}

/// <summary>Shares key state with the target thread (AttachThreadInput) so GetKeyState there sees pressed modifiers/buttons.</summary>
internal sealed class KeyState : IDisposable
{
    private readonly uint _self;
    private readonly bool _attached;
    private readonly byte[] _saved = new byte[256];
    private bool _handedOver;

    private KeyState(uint self, uint target, bool attached)
    {
        _self = self;
        TargetThread = target;
        _attached = attached;
        Native.GetKeyboardState(_saved);
    }

    public uint TargetThread { get; }

    public static KeyState Attach(WinSession s, IntPtr top)
    {
        Restore(s);
        var self = Native.GetCurrentThreadId();
        var tid = Native.GetWindowThreadProcessId(top, out _);
        var attached = tid != self && Native.AttachThreadInput(self, tid, true);
        return new KeyState(self, tid, attached);
    }

    public void Press(int[] vks)
    {
        if (!_attached && vks.Length > 0)
        {
            throw new BackdeskException(ErrorCodes.BackgroundInputUnavailable, "Could not share key state with the target thread; nothing was sent.");
        }

        var state = (byte[])_saved.Clone();
        foreach (var vk in vks)
        {
            state[vk] |= 0x80;
        }

        Native.SetKeyboardState(state);
    }

    /// <summary>Keeps the attachment and pressed state (for a drag); the session's HeldInput now owns restoring it.</summary>
    public byte[] Detach()
    {
        _handedOver = true;
        return _saved;
    }

    public void Dispose()
    {
        if (_handedOver)
        {
            return;
        }

        Native.SetKeyboardState(_saved);
        if (_attached)
        {
            Native.AttachThreadInput(_self, TargetThread, false);
        }
    }

    /// <summary>Restores key state held by a drag and detaches.</summary>
    public static void Restore(WinSession s)
    {
        var h = s.Held;
        if (h.SavedKeyState is null)
        {
            return;
        }

        Native.SetKeyboardState(h.SavedKeyState);
        Native.AttachThreadInput(Native.GetCurrentThreadId(), h.AttachedThread, false);
        h.SavedKeyState = null;
        h.AttachedThread = 0;
    }
}

internal static class Keys
{
    public const int Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Win = 0x5B;

    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["escape"] = 0x1B, ["esc"] = 0x1B, ["backspace"] = 0x08,
        ["delete"] = 0x2E, ["insert"] = 0x2D, ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22, ["space"] = 0x20,
    };

    private static readonly HashSet<int> Extended = [0x2E, 0x2D, 0x26, 0x28, 0x25, 0x27, 0x24, 0x23, 0x21, 0x22, 0x5B];

    public static int Parse(string key)
    {
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            return char.ToUpperInvariant(key[0]);
        }

        if (Named.TryGetValue(key, out var vk))
        {
            return vk;
        }

        if (key.Length is 2 or 3 && (key[0] is 'f' or 'F') && int.TryParse(key.AsSpan(1), out var f) && f is >= 1 and <= 24)
        {
            return 0x70 + f - 1;
        }

        throw new BackdeskException(ErrorCodes.InvalidArgument, $"Unknown key '{key}'.");
    }

    public static int Modifier(string m) => m.ToLowerInvariant() switch
    {
        "ctrl" or "control" => Ctrl,
        "shift" => Shift,
        "alt" or "menu" => Alt,
        "win" or "meta" => Win,
        _ => throw new BackdeskException(ErrorCodes.InvalidArgument, $"Unknown modifier '{m}'."),
    };

    public static int[] WithSided(int vk) => vk switch
    {
        Ctrl => [Ctrl, 0xA2],
        Shift => [Shift, 0xA0],
        Alt => [Alt, 0xA4],
        _ => [vk],
    };

    public static IntPtr LParam(int vk, bool up, bool alt)
    {
        var scan = Native.MapVirtualKeyW((uint)vk, 0);
        var lp = 1u | (scan << 16) | (Extended.Contains(vk) ? 1u << 24 : 0) | (alt ? 1u << 29 : 0) | (up ? 3u << 30 : 0);
        return unchecked((int)lp);
    }
}
