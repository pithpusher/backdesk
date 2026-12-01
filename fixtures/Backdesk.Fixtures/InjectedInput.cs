using System.Runtime.InteropServices;

namespace Backdesk.Fixtures;

/// <summary>
/// Low-level keyboard and mouse hooks for the sentinel. They count ONLY injected events (SendInput, mouse_event, keybd_event
/// and the like) on the whole host desktop, with the time of the last one. Nothing about the human's real input is kept:
/// no key codes, text or coordinates, and real events are not counted. The callback is a flag test and an increment, and
/// always calls CallNextHookEx. Also linked into the desktop tests, which check the flag filter on synthetic structs.
/// </summary>
internal static class InjectedInput
{
    public const int WhKeyboardLl = 13, WhMouseLl = 14;
    public const uint LlkhfInjected = 0x10, LlmhfInjected = 0x01;

    // KBDLLHOOKSTRUCT { vkCode, scanCode, flags, time, dwExtraInfo }: flags at offset 8
    private const int KeyboardFlagsOffset = 8;

    // MSLLHOOKSTRUCT { POINT pt, mouseData, flags, time, dwExtraInfo }: flags at offset 12
    private const int MouseFlagsOffset = 12;

    private static HookProc? _keyboardProc;
    private static HookProc? _mouseProc;
    private static int _keyboard;
    private static int _mouse;
    private static long _lastTicks;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    public static int Keyboard => Volatile.Read(ref _keyboard);

    public static int Mouse => Volatile.Read(ref _mouse);

    /// <summary>Environment.TickCount64 of the last injected event (0 = none).</summary>
    public static long LastInjectedTicks => Interlocked.Read(ref _lastTicks);

    /// <summary>True when a KBDLLHOOKSTRUCT at <paramref name="lParam"/> carries LLKHF_INJECTED.</summary>
    public static bool IsInjectedKeyboard(IntPtr lParam) => ((uint)Marshal.ReadInt32(lParam, KeyboardFlagsOffset) & LlkhfInjected) != 0;

    /// <summary>True when an MSLLHOOKSTRUCT at <paramref name="lParam"/> carries LLMHF_INJECTED.</summary>
    public static bool IsInjectedMouse(IntPtr lParam) => ((uint)Marshal.ReadInt32(lParam, MouseFlagsOffset) & LlmhfInjected) != 0;

    /// <summary>Installs both hooks on the calling thread, which must pump messages. False when either fails.</summary>
    public static bool Install()
    {
        _keyboardProc = (code, wp, lp) =>
        {
            if (code >= 0 && IsInjectedKeyboard(lp))
            {
                Count(ref _keyboard);
            }

            return CallNextHookEx(IntPtr.Zero, code, wp, lp);
        };
        _mouseProc = (code, wp, lp) =>
        {
            if (code >= 0 && IsInjectedMouse(lp))
            {
                Count(ref _mouse);
            }

            return CallNextHookEx(IntPtr.Zero, code, wp, lp);
        };
        var module = GetModuleHandleW(null);
        return SetWindowsHookExW(WhKeyboardLl, _keyboardProc, module, 0) != IntPtr.Zero
            & SetWindowsHookExW(WhMouseLl, _mouseProc, module, 0) != IntPtr.Zero;
    }

    private static void Count(ref int counter)
    {
        Interlocked.Increment(ref counter);
        Interlocked.Exchange(ref _lastTicks, Environment.TickCount64);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);
}
