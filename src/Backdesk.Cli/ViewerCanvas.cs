using System.Drawing.Drawing2D;
using System.Text.Json.Nodes;

namespace Backdesk.Cli;

/// <summary>
/// Paints the agent desktop frame, zoomed to the agent's windows ("fit to apps") or the whole desktop, and marks where the
/// last action pointed. The frame's pixel (0,0) is the desktop origin, so window bounds and desktop-px points map directly.
/// </summary>
internal sealed class ViewerCanvas : Control
{
    private static readonly TimeSpan MarkerLife = TimeSpan.FromSeconds(3);
    private Bitmap? _frame;
    private RectangleF _view;
    private (PointF A, PointF? B, DateTimeOffset At)? _marker;

    public ViewerCanvas()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = ViewerTheme.Back;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FitToApps { get; set; } = true;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyTitle { get; set; } = "Waiting for a Session";

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyHint { get; set; } = "Start a task in Codex or Claude that uses backdesk.";

    /// <summary>New frame plus the session windows (for the zoom box and to map window-px points) and the receipt history.</summary>
    public void Show(Bitmap? frame, JsonArray windows, JsonArray? recent)
    {
        var old = _frame;
        _frame = frame;
        old?.Dispose();
        _view = frame is null ? RectangleF.Empty : ViewBox(frame, windows);
        var receipt = recent?.OfType<JsonObject>().LastOrDefault(r => r["x"] is not null || r["x1"] is not null);
        if (receipt is not null && ViewerTheme.At(receipt) is { } at && (string?)receipt["at"] != _markerKey)
        {
            _markerKey = (string?)receipt["at"];
            _marker = Point(receipt, windows) is { } m ? (m.A, m.B, at) : null;
        }

        Invalidate();
    }

    private string? _markerKey;

    public void Clear()
    {
        Show(null, [], null);
        _marker = null;
    }

    /// <summary>Keeps the marker fading out between frames.</summary>
    public void Tick()
    {
        if (_marker is { } m && DateTimeOffset.UtcNow - m.At < MarkerLife + TimeSpan.FromSeconds(1))
        {
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        if (_frame is null)
        {
            PaintEmpty(g);
            return;
        }

        var dest = Fit(_view.Size, ClientRectangle, 24);
        using (var shadow = ViewerTheme.Rounded(RectangleF.Inflate(dest, 6, 6), 12))
        using (var b = new SolidBrush(ViewerTheme.Panel))
        {
            g.FillPath(b, shadow);
        }

        using (var clip = ViewerTheme.Rounded(dest, 8))
        {
            g.SetClip(clip);
            g.DrawImage(_frame, dest, _view, GraphicsUnit.Pixel);
            g.ResetClip();
            using var border = new Pen(ViewerTheme.Line, 1);
            g.DrawPath(border, clip);
        }

        PaintMarker(g, dest);
    }

    private void PaintEmpty(Graphics g)
    {
        var mid = new PointF(ClientSize.Width / 2f, ClientSize.Height / 2f);
        using var title = ViewerTheme.Ui(16f, FontStyle.Bold);
        using var hint = ViewerTheme.Ui(10.5f);
        using var t = new SolidBrush(ViewerTheme.Text);
        using var m = new SolidBrush(ViewerTheme.Muted);
        var center = new StringFormat { Alignment = StringAlignment.Center };
        g.DrawString(EmptyTitle, title, t, mid.X, mid.Y - 24, center);
        g.DrawString(EmptyHint, hint, m, mid.X, mid.Y + 12, center);
    }

    private void PaintMarker(Graphics g, RectangleF dest)
    {
        if (_marker is not { } m)
        {
            return;
        }

        var age = DateTimeOffset.UtcNow - m.At;
        if (age > MarkerLife)
        {
            return;
        }

        var t = (float)(age / MarkerLife);
        var alpha = (int)(255 * (1 - t));
        PointF Map(PointF p) => new(dest.X + (p.X - _view.X) * dest.Width / _view.Width, dest.Y + (p.Y - _view.Y) * dest.Height / _view.Height);
        var a = Map(m.A);
        if (m.B is { } b0)
        {
            using var path = new Pen(Color.FromArgb(alpha, ViewerTheme.Accent), 3) { DashStyle = DashStyle.Dash, EndCap = LineCap.ArrowAnchor };
            g.DrawLine(path, a, Map(b0));
        }

        var r = 10 + 22 * t;
        using var ring = new Pen(Color.FromArgb(alpha, ViewerTheme.Accent), 3);
        g.DrawEllipse(ring, a.X - r, a.Y - r, 2 * r, 2 * r);
        using var dot = new SolidBrush(Color.FromArgb(alpha, ViewerTheme.Accent));
        g.FillEllipse(dot, a.X - 5, a.Y - 5, 10, 10);
    }

    /// <summary>The union of the agent's windows plus a margin, or the whole frame.</summary>
    private RectangleF ViewBox(Bitmap frame, JsonArray windows)
    {
        var full = new RectangleF(0, 0, frame.Width, frame.Height);
        if (!FitToApps || windows.Count == 0)
        {
            return full;
        }

        var box = RectangleF.Empty;
        foreach (var w in windows.OfType<JsonObject>())
        {
            var r = WinRect(w);
            box = box.IsEmpty ? r : RectangleF.Union(box, r);
        }

        box.Inflate(32, 32);
        box.Intersect(full);
        return box.Width < 64 || box.Height < 64 ? full : box;
    }

    /// <summary>Where a receipt pointed, in desktop pixels: window-px coordinates are offset by that window's bounds.</summary>
    private static (PointF A, PointF? B)? Point(JsonNode r, JsonArray windows)
    {
        var x = (int?)r["x"] ?? (int?)r["x1"];
        var y = (int?)r["y"] ?? (int?)r["y1"];
        var hwnd = (long?)r["hwnd"] ?? (long?)r["target"]?["hwnd"];
        var win = windows.OfType<JsonObject>().FirstOrDefault(w => (long?)w["hwnd"] == hwnd);
        if (win is null)
        {
            return null;
        }

        var o = WinRect(win).Location;
        if (x is null || y is null)
        {
            return null;
        }

        PointF? end = (int?)r["x2"] is { } x2 && (int?)r["y2"] is { } y2 ? new PointF(o.X + x2, o.Y + y2) : null;
        return (new PointF(o.X + x.Value, o.Y + y.Value), end);
    }

    private static RectangleF WinRect(JsonObject w) => w["bounds"] is JsonObject b
        ? new RectangleF((int?)b["x"] ?? 0, (int?)b["y"] ?? 0, (int?)b["width"] ?? 0, (int?)b["height"] ?? 0)
        : RectangleF.Empty;

    private static RectangleF Fit(SizeF src, Rectangle area, int pad)
    {
        var room = RectangleF.Inflate(area, -pad, -pad);
        if (src.Width <= 0 || src.Height <= 0 || room.Width <= 0 || room.Height <= 0)
        {
            return room;
        }

        var k = Math.Min(room.Width / src.Width, room.Height / src.Height);
        var size = new SizeF(src.Width * k, src.Height * k);
        return new RectangleF(room.X + (room.Width - size.Width) / 2, room.Y + (room.Height - size.Height) / 2, size.Width, size.Height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _frame?.Dispose();
        }

        base.Dispose(disposing);
    }
}
