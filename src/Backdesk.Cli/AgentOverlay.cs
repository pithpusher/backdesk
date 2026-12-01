using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Backdesk.Core;
using Backdesk.Windows;

namespace Backdesk.Cli;

/// <summary>
/// Marks visible-mode agent windows on the user's desktop: a green inner glow sits just above each window in the
/// z-order (so the user's own windows still cover it), and a green arrow shows where the agent points. Both are
/// click-through, never activate and never take input. Runs on its own UI thread inside the daemon.
/// </summary>
internal sealed class AgentOverlay : IDisposable
{
    private static readonly Color Neon = Color.FromArgb(0x68, 0xEF, 0x3F);
    private static readonly Color Forest = Color.FromArgb(0x12, 0x23, 0x14);
    private readonly HiddenDesktopBackend _backend;
    private readonly Thread _thread;
    private readonly Dictionary<long, GlowForm> _glows = [];
    private CursorForm? _cursor;
    private ApplicationContext? _context;

    public AgentOverlay(HiddenDesktopBackend backend)
    {
        _backend = backend;
        _thread = new Thread(Run) { IsBackground = true, Name = "backdesk overlay" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void Dispose()
    {
        _backend.Pointer -= OnPointer;
        if (_context is { } c && _cursor is { IsHandleCreated: true } f)
        {
            f.BeginInvoke(c.ExitThread);
        }

        _thread.Join(2000);
    }

    private void Run()
    {
        _context = new ApplicationContext();
        _cursor = new CursorForm();
        _ = _cursor.Handle; // create the handle so BeginInvoke works before the first show
        _backend.Pointer += OnPointer;
        using var timer = new System.Windows.Forms.Timer { Interval = 120 };
        timer.Tick += (_, _) => Sync();
        timer.Start();
        Application.Run(_context);
        foreach (var g in _glows.Values)
        {
            g.Dispose();
        }

        _cursor.Dispose();
    }

    private void OnPointer(string sessionId, int x, int y, bool press)
    {
        if (_cursor is { IsHandleCreated: true } c)
        {
            c.BeginInvoke(() => c.MoveTo(new Point(x, y), press));
        }
    }

    /// <summary>One glow per agent window, resized and re-stacked to sit directly above it.</summary>
    private void Sync()
    {
        IReadOnlyList<WindowRef> windows;
        try
        {
            windows = _backend.VisibleSessionWindows();
        }
#pragma warning disable CA1031 // a failed poll must never take the daemon down; the next tick retries
        catch (Exception)
#pragma warning restore CA1031
        {
            return;
        }

        var live = new HashSet<long>();
        foreach (var w in windows)
        {
            if (w.Class == "#32768" || Overlay.IsIconic((IntPtr)w.Hwnd))
            {
                continue; // menus close on any z-order change around them; minimized windows have nothing to mark
            }

            live.Add(w.Hwnd);
            if (!_glows.TryGetValue(w.Hwnd, out var g))
            {
                _glows[w.Hwnd] = g = new GlowForm();
            }

            g.Track((IntPtr)w.Hwnd);
        }

        foreach (var gone in _glows.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _glows[gone].Dispose();
            _glows.Remove(gone);
        }
    }

    /// <summary>Click-through, non-activating, per-pixel-alpha window.</summary>
    private abstract class LayeredForm : Form
    {
        protected LayeredForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Overlay.WsExLayered | Overlay.WsExTransparent | Overlay.WsExToolWindow | Overlay.WsExNoActivate;
                return cp;
            }
        }

        /// <summary>Shows a premultiplied 32bpp bitmap at the given screen rectangle.</summary>
        protected void Present(Bitmap bmp, Point at)
        {
            var screenDc = Overlay.GetDC(IntPtr.Zero);
            var memDc = Overlay.CreateCompatibleDC(screenDc);
            var hBmp = bmp.GetHbitmap(Color.FromArgb(0));
            var old = Overlay.SelectObject(memDc, hBmp);
            try
            {
                var size = new Overlay.Size { Cx = bmp.Width, Cy = bmp.Height };
                var src = new Overlay.Point();
                var dst = new Overlay.Point { X = at.X, Y = at.Y };
                var blend = new Overlay.Blend { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
                Overlay.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                Overlay.SelectObject(memDc, old);
                Overlay.DeleteObject(hBmp);
                Overlay.DeleteDC(memDc);
                Overlay.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    /// <summary>Green inner glow over one agent window.</summary>
    private sealed class GlowForm : LayeredForm
    {
        private const int Depth = 22;
        private Rectangle _drawn;

        public void Track(IntPtr target)
        {
            if (!Overlay.FrameBounds(target, out var r) || r.Width < 8 || r.Height < 8)
            {
                Hide();
                return;
            }

            if (r != _drawn)
            {
                using var bmp = Render(r.Size);
                Present(bmp, r.Location);
                _drawn = r;
            }

            if (!Visible)
            {
                Show();
            }

            // directly above the target: whatever covers the target (the user's windows) also covers the glow
            var above = Overlay.GetWindow(target, Overlay.GwHwndPrev);
            if (above != Handle)
            {
                Overlay.SetWindowPos(Handle, above == IntPtr.Zero ? IntPtr.Zero : above, 0, 0, 0, 0,
                    Overlay.SwpNoMove | Overlay.SwpNoSize | Overlay.SwpNoActivate | Overlay.SwpNoOwnerZOrder);
            }
        }

        private static Bitmap Render(Size size)
        {
            var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            for (var i = Depth; i >= 1; i--)
            {
                var t = 1f - (i - 1) / (float)Depth; // 1 at the edge, fading inward
                using var pen = new Pen(Color.FromArgb((int)(150 * t * t), Neon), 1f);
                using var path = Rounded(new RectangleF(i - 0.5f, i - 0.5f, size.Width - 2 * i + 1, size.Height - 2 * i + 1), Math.Max(2, 9 - i / 3f));
                g.DrawPath(pen, path);
            }

            using var edge = new Pen(Neon, 2f);
            using var outer = Rounded(new RectangleF(1, 1, size.Width - 2, size.Height - 2), 8);
            g.DrawPath(edge, outer);
            return bmp;
        }
    }

    /// <summary>Green arrow that glides to each agent pointer action and pulses on a press.</summary>
    private sealed class CursorForm : LayeredForm
    {
        private const int Box = 56, TipX = 14, TipY = 12;
        private readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
        private PointF _from, _to, _at;
        private int _step, _pulse;
        private DateTime _lastMove;

        public CursorForm()
        {
            TopMost = true;
            _anim.Tick += (_, _) => Tick();
        }

        public void MoveTo(Point screen, bool press)
        {
            _from = Visible ? _at : new PointF(screen.X - 40, screen.Y - 40);
            _to = screen;
            _step = 0;
            _pulse = press ? 24 : 0;
            _lastMove = DateTime.UtcNow;
            if (!Visible)
            {
                Show();
            }

            _anim.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _anim.Dispose();
            }

            base.Dispose(disposing);
        }

        private void Tick()
        {
            if (_step < 10)
            {
                var t = ++_step / 10f;
                t = 1 - (1 - t) * (1 - t) * (1 - t); // ease out
                _at = new PointF(_from.X + (_to.X - _from.X) * t, _from.Y + (_to.Y - _from.Y) * t);
            }
            else if (_pulse > 0)
            {
                _pulse--;
            }
            else if (DateTime.UtcNow - _lastMove > TimeSpan.FromSeconds(10))
            {
                _anim.Stop();
                Hide(); // the agent stopped pointing
                return;
            }

            using var bmp = Render(_step >= 10 && _pulse > 0 ? 1 - _pulse / 24f : -1);
            Present(bmp, new Point((int)_at.X - TipX, (int)_at.Y - TipY));
        }

        /// <summary>Arrow with its tip at (TipX, TipY); ring grows and fades with ring in 0..1, none when negative.</summary>
        private static Bitmap Render(float ring)
        {
            var bmp = new Bitmap(Box, Box, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            if (ring >= 0)
            {
                var r = 6 + ring * 12;
                using var pen = new Pen(Color.FromArgb((int)(220 * (1 - ring)), Neon), 3f);
                g.DrawEllipse(pen, TipX - r, TipY - r, 2 * r, 2 * r);
            }

            PointF[] arrow =
            [
                new(TipX, TipY), new(TipX, TipY + 22), new(TipX + 5.5f, TipY + 17), new(TipX + 9.5f, TipY + 26),
                new(TipX + 13, TipY + 24.5f), new(TipX + 9, TipY + 15.5f), new(TipX + 16, TipY + 15.5f),
            ];
            using var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0));
            g.FillPolygon(shadow, arrow.Select(p => new PointF(p.X + 1.5f, p.Y + 2)).ToArray());
            using var fill = new SolidBrush(Neon);
            g.FillPolygon(fill, arrow);
            using var line = new Pen(Forest, 1.6f) { LineJoin = LineJoin.Round };
            g.DrawPolygon(line, arrow);
            return bmp;
        }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Win32 calls for the overlay. None of them send input.</summary>
internal static class Overlay
{
    public const int WsExLayered = 0x80000, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x8000000;
    public const uint GwHwndPrev = 3, SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10, SwpNoOwnerZOrder = 0x200;

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Size
    {
        public int Cx, Cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Blend
    {
        public byte Op, Flags, Alpha, Format;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>The visible frame (DWM extended frame bounds, without the invisible resize border).</summary>
    public static bool FrameBounds(IntPtr hwnd, out Rectangle r)
    {
        var ok = DwmGetWindowAttribute(hwnd, 9, out var x, Marshal.SizeOf<Rect>()) == 0;
        r = ok ? Rectangle.FromLTRB(x.Left, x.Top, x.Right, x.Bottom) : default;
        return ok && IsWindowVisible(hwnd);
    }

    [DllImport("user32.dll")]
    public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref Point pos, ref Size size, IntPtr src, ref Point srcPos, int key, ref Blend blend, int flags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Rect value, int size);
}
