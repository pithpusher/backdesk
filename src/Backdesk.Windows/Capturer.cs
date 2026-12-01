using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>
/// Window capture on the calling thread's desktop. Routes in order: PrintWindow(PW_RENDERFULLCONTENT),
/// PrintWindow(0), BitBlt from the window DC. A black result moves to the next route; all black is capture_black.
/// </summary>
internal static class Capturer
{
    private const uint SrcCopy = 0x00CC0020;
    private static readonly (string Route, Func<IntPtr, IntPtr, int, int, bool> Render)[] Routes =
    [
        ("printwindow-full", (hwnd, dc, _, _) => Native.PrintWindow(hwnd, dc, 2)),
        ("printwindow", (hwnd, dc, _, _) => Native.PrintWindow(hwnd, dc, 0)),
        ("bitblt", BitBltWindow),
    ];

    public sealed record Pixels(byte[] Bgra, int Width, int Height, string Route, JsonObject Diagnostics);

    /// <summary>Raw pixels of the whole window, first non-black route. Throws window_gone, window_minimized, capture_timeout, capture_black.</summary>
    public static Pixels CaptureRaw(IntPtr hwnd, uint timeoutMs)
    {
        Guard(hwnd, timeoutMs);
        Native.GetWindowRect(hwnd, out var r);
        var attempts = new JsonArray();
        var diag = new JsonObject { ["hwnd"] = hwnd.ToInt64(), ["width"] = r.Width, ["height"] = r.Height, ["attempts"] = attempts };
        if (r.Width <= 0 || r.Height <= 0)
        {
            throw new BackdeskException(ErrorCodes.CaptureBlack, "Window has an empty rectangle.", diag);
        }

        foreach (var (route, render) in Routes)
        {
            var px = Render(hwnd, r.Width, r.Height, render, out var ok);
            var stats = FrameAnalysis.Analyze(px, r.Width, r.Height);
            attempts.Add(new JsonObject
            {
                ["route"] = route, ["apiOk"] = ok, ["nonBlackFraction"] = stats.NonBlackFraction,
                ["distinctColors"] = stats.DistinctColors, ["black"] = stats.IsBlack,
            });
            if (ok && !stats.IsBlack)
            {
                return new Pixels(px, r.Width, r.Height, route, diag);
            }
        }

        diag["thresholds"] = new JsonObject { ["minNonBlackFraction"] = FrameAnalysis.MinNonBlack, ["minDistinctColors"] = FrameAnalysis.MinDistinctColors };
        diag["diagnosis"] = "Every capture route returned a black or failed frame. The window may paint with GPU surfaces that do not render off-screen, or it really is black.";
        throw new BackdeskException(ErrorCodes.CaptureBlack, "All capture routes returned black frames.", diag);
    }

    /// <summary>Throws window_gone, window_minimized or capture_timeout before any WM_PRINT is sent.</summary>
    private static void Guard(IntPtr hwnd, uint timeoutMs)
    {
        if (!Native.IsWindow(hwnd))
        {
            throw new BackdeskException(ErrorCodes.WindowGone, $"Window {hwnd} no longer exists.", new JsonObject { ["hwnd"] = hwnd.ToInt64() });
        }

        if (Native.IsIconic(hwnd))
        {
            throw new BackdeskException(ErrorCodes.WindowMinimized, $"Window {hwnd} is minimized and cannot be captured.");
        }

        // Guard: PrintWindow sends WM_PRINT synchronously. Refuse to call it into a hung app.
        if (Native.IsHungAppWindow(hwnd) ||
            Native.SendMessageTimeoutW(hwnd, 0, 0, 0, Native.SmtoAbortIfHung | Native.SmtoBlock, timeoutMs, out _) == IntPtr.Zero)
        {
            if (IsGone(hwnd))
            {
                throw new BackdeskException(ErrorCodes.WindowGone, $"Window {hwnd} belongs to a process that has exited.", new JsonObject { ["hwnd"] = hwnd.ToInt64() });
            }

            throw new BackdeskException(ErrorCodes.CaptureTimeout, $"Window {hwnd} did not respond within {timeoutMs} ms.");
        }
    }

    /// <summary>True when the window is destroyed or its process has exited (windows of a killed process linger briefly).</summary>
    public static bool IsGone(IntPtr hwnd)
    {
        Thread.Sleep(100);
        if (!Native.IsWindow(hwnd) || Native.GetWindowThreadProcessId(hwnd, out var pid) == 0)
        {
            return true;
        }

        var h = Native.OpenProcess(0x00100000 | Native.ProcessQueryLimitedInformation, false, pid); // SYNCHRONIZE
        if (h == IntPtr.Zero)
        {
            return true;
        }

        try
        {
            return Native.WaitForSingleObject(h, 0) == 0;
        }
        finally
        {
            Native.CloseHandle(h);
        }
    }

    public static Frame ToFrame(Pixels p, CropRect? crop)
    {
        var (bgra, w, h) = (p.Bgra, p.Width, p.Height);
        if (crop is not null)
        {
            if (crop.Width <= 0 || crop.Height <= 0 || crop.X < 0 || crop.Y < 0 || crop.X + crop.Width > w || crop.Y + crop.Height > h)
            {
                throw new BackdeskException(ErrorCodes.OutsideAuthorizedSurface, $"Crop {crop} is outside the {w}x{h} frame.");
            }

            bgra = Crop(bgra, w, crop);
            (w, h) = (crop.Width, crop.Height);
        }

        p.Diagnostics["route"] = p.Route;
        return new Frame(w, h, p.Route, FrameAnalysis.Hash(bgra), p.Diagnostics) { Png = Png.Encode(bgra, w, h) };
    }

    public static byte[] Crop(byte[] src, int srcWidth, CropRect c)
    {
        var dst = new byte[c.Width * c.Height * 4];
        for (var y = 0; y < c.Height; y++)
        {
            Buffer.BlockCopy(src, ((c.Y + y) * srcWidth + c.X) * 4, dst, y * c.Width * 4, c.Width * 4);
        }

        return dst;
    }

    /// <summary>Copies a window image into a canvas at (x, y), clipped.</summary>
    public static void Blit(byte[] canvas, int cw, int ch, byte[] src, int sw, int sh, int x, int y)
    {
        for (var row = 0; row < sh; row++)
        {
            var ty = y + row;
            if (ty < 0 || ty >= ch)
            {
                continue;
            }

            var x0 = Math.Max(0, x);
            var x1 = Math.Min(cw, x + sw);
            if (x1 > x0)
            {
                Buffer.BlockCopy(src, (row * sw + (x0 - x)) * 4, canvas, (ty * cw + x0) * 4, (x1 - x0) * 4);
            }
        }
    }

    private static byte[] Render(IntPtr hwnd, int w, int h, Func<IntPtr, IntPtr, int, int, bool> render, out bool ok)
    {
        var bmi = new Native.BitmapInfoHeader { Size = Marshal.SizeOf<Native.BitmapInfoHeader>(), Width = w, Height = -h, Planes = 1, BitCount = 32 };
        var dc = Native.CreateCompatibleDC(IntPtr.Zero);
        var bmp = Native.CreateDIBSection(dc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        try
        {
            if (bmp == IntPtr.Zero)
            {
                ok = false;
                return new byte[w * h * 4];
            }

            var old = Native.SelectObject(dc, bmp);
            ok = render(hwnd, dc, w, h);
            Native.GdiFlush();
            var px = new byte[w * h * 4];
            Marshal.Copy(bits, px, 0, px.Length);
            Native.SelectObject(dc, old);
            return px;
        }
        finally
        {
            if (bmp != IntPtr.Zero)
            {
                Native.DeleteObject(bmp);
            }

            Native.DeleteDC(dc);
        }
    }

    private static bool BitBltWindow(IntPtr hwnd, IntPtr dst, int w, int h)
    {
        var src = Native.GetWindowDC(hwnd);
        if (src == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return Native.BitBlt(dst, 0, 0, w, h, src, 0, 0, SrcCopy);
        }
        finally
        {
            Native.ReleaseDC(hwnd, src);
        }
    }
}
