using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Cli;

/// <summary>The viewer window: status header, the agent desktop, a live activity feed, and the human controls.</summary>
internal sealed class ViewerForm : Form
{
    private readonly DaemonConnection _daemon;
    private readonly string? _pinned;
    private readonly ViewerCanvas _canvas = new() { Dock = DockStyle.Fill };
    private readonly PaintBox _header = new() { Dock = DockStyle.Top, Height = 68, BackColor = ViewerTheme.Panel };
    private readonly PaintBox _now = new() { Dock = DockStyle.Top, Height = 118, BackColor = ViewerTheme.Panel };
    private readonly ListBox _feed = new()
    {
        Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 54, BorderStyle = BorderStyle.None,
        BackColor = ViewerTheme.Panel, ForeColor = ViewerTheme.Text, IntegralHeight = false, SelectionMode = SelectionMode.None,
    };

    private readonly Button _pause = ViewerTheme.FlatButton("Pause", ViewerTheme.Text);
    private readonly Button _takeover = ViewerTheme.PrimaryButton("Take Over");
    private readonly Button _handback = ViewerTheme.FlatButton("Hand Back", ViewerTheme.Green);
    private readonly Button _stop = ViewerTheme.FlatButton("Stop Session", ViewerTheme.Red);
    private readonly Button _fit = ViewerTheme.FlatButton("Fit to Apps", ViewerTheme.Text);

    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 40 };
    private string? _sessionId;
    private JsonObject? _info;
    private bool _busy;
    private bool _lost;
    private JsonArray _windows = [];
    private int _ticks;

    public ViewerForm(DaemonConnection daemon, string? sessionId, double fps)
    {
        _daemon = daemon;
        _pinned = sessionId;
        _sessionId = sessionId;
        Text = "backdesk viewer";
        BackColor = ViewerTheme.Back;
        ForeColor = ViewerTheme.Text;
        Font = ViewerTheme.Ui(9.5f);
        Size = new Size(1320, 840);
        MinimumSize = new Size(900, 560);
        StartPosition = FormStartPosition.CenterScreen;

        _header.Paint += (_, e) => PaintHeader(e.Graphics);
        _now.Paint += (_, e) => PaintNow(e.Graphics);
        _feed.DrawItem += DrawFeedItem;
        var side = new Panel { Dock = DockStyle.Right, Width = 360, BackColor = ViewerTheme.Panel, Padding = new Padding(16, 8, 12, 12) };
        side.Controls.Add(_feed);
        side.Controls.Add(SectionLabel("Activity"));
        side.Controls.Add(_now);
        side.Controls.Add(SectionLabel("Right Now"));
        var divider = new Panel { Dock = DockStyle.Right, Width = 1, BackColor = ViewerTheme.Line };

        Controls.Add(_canvas);
        Controls.Add(divider);
        Controls.Add(side);
        Controls.Add(_header);
        Controls.Add(Bar());

        _fit.Click += (_, _) =>
        {
            _canvas.FitToApps = !_canvas.FitToApps;
            _fit.Text = _canvas.FitToApps ? "Fit to Apps" : "Full Desktop";
            _ = RefreshAsync();
        };
        _pause.Click += async (_, _) => await Act((string?)_info?["state"] == SessionStates.Paused ? "session_resume" : "session_pause");
        _handback.Click += async (_, _) => await Act((string?)_info?["state"] == SessionStates.HumanControl ? "takeover_end" : "handback");
        _takeover.Click += async (_, _) =>
        {
            if (Confirm("Take Over the Agent Desktop", "Your screen switches to the agent desktop so you can use it yourself.\n\n"
                + "To come back, use the bar at the top, press Ctrl+Alt+Backspace, or wait 2 minutes.\n\nContinue?"))
            {
                await Act("takeover");
            }
        };
        _stop.Click += async (_, _) =>
        {
            if (Confirm("Stop Session", "This ends the agent's session and closes every app it opened. Unsaved work in those apps is lost.\n\nStop it?"))
            {
                await Act("session_stop");
            }
        };

        _timer.Interval = fps > 0 ? (int)Math.Max(150, 1000 / fps) : 1000;
        _timer.Tick += async (_, _) => await RefreshAsync(frame: fps > 0);
        _anim.Tick += (_, _) =>
        {
            _canvas.Tick();
            if (++_ticks % 5 == 0)
            {
                _header.Invalidate(); // status dot pulse
                _now.Invalidate(); // "2 s ago"
            }
        };
        Shown += async (_, _) =>
        {
            ViewerTheme.DarkTitleBar(Handle);
            ViewerTheme.DarkScrollbars(_feed.Handle);
            await RefreshAsync();
            _timer.Start();
            _anim.Start();
        };
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _anim.Stop();
        };
    }

    private Control Bar()
    {
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 60, BackColor = ViewerTheme.Panel, Padding = new Padding(16, 12, 16, 12) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, WrapContents = false, BackColor = ViewerTheme.Panel };
        left.Controls.AddRange([_pause, _takeover, _handback]);
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = ViewerTheme.Panel };
        right.Controls.AddRange([_fit, _stop]);
        bar.Controls.Add(left);
        bar.Controls.Add(right);
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(ViewerTheme.Line);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };
        return bar;
    }

    private static Label SectionLabel(string text) => new()
    {
        Text = text.ToUpperInvariant(), Dock = DockStyle.Top, Height = 34, ForeColor = ViewerTheme.Muted,
        Font = ViewerTheme.Ui(8.5f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(0, 0, 0, 6),
    };

    private bool Confirm(string title, string text) =>
        MessageBox.Show(this, text, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;

    private async Task Act(string op)
    {
        if (_sessionId is null)
        {
            return;
        }

        try
        {
            await ViewerCommand.Ok(_daemon, op, new JsonObject { ["sessionId"] = _sessionId });
        }
        catch (Exception e) when (e is BackdeskException or IOException)
        {
            MessageBox.Show(this, e.Message, "backdesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        await RefreshAsync();
    }

    private async Task RefreshAsync(bool frame = true)
    {
        if (_busy || IsDisposed || _lost)
        {
            return;
        }

        _busy = true;
        try
        {
            await PickSessionAsync();
            if (_sessionId is null)
            {
                Apply(null, null, []);
                return;
            }

            JsonObject info;
            byte[]? png;
            try
            {
                (info, png) = await ViewerCommand.FetchAsync(_daemon, _sessionId, frame);
            }
            catch (BackdeskException e) when (e.Code == ErrorCodes.SessionNotFound)
            {
                info = new JsonObject { ["sessionId"] = _sessionId, ["state"] = SessionStates.Stopped, ["recent"] = _info?["recent"]?.DeepClone() };
                png = null;
            }

            var windows = (string?)info["state"] == SessionStates.Stopped ? [] : await ViewerCommand.WindowsAsync(_daemon, _sessionId);
            Apply(info, png, windows, frame);
        }
        catch (IOException e)
        {
            _lost = true;
            _canvas.EmptyTitle = "Lost Connection to backdesk";
            _canvas.EmptyHint = e.Message;
            Apply(null, null, []);
        }
        catch (BackdeskException e)
        {
            _canvas.EmptyHint = e.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Follow mode (no sessionId given): stay on a live session, else move to the newest one.</summary>
    private async Task PickSessionAsync()
    {
        if (_pinned is not null || ((string?)_info?["state"] is { } s && s != SessionStates.Stopped && _sessionId is not null))
        {
            return;
        }

        var next = await ViewerCommand.NewestSessionAsync(_daemon);
        if (next is not null && next != _sessionId)
        {
            _sessionId = next;
            _info = null;
            _feed.Items.Clear();
        }
    }

    private void Apply(JsonObject? info, byte[]? png, JsonArray windows, bool frame = true)
    {
        _info = info;
        _windows = windows;
        var state = (string?)info?["state"];
        var live = info is not null && state != SessionStates.Stopped;
        _pause.Enabled = _takeover.Enabled = _stop.Enabled = live;
        _pause.Text = state == SessionStates.Paused ? "Resume" : "Pause";
        _handback.Visible = state is SessionStates.AwaitingHuman or SessionStates.HumanControl;
        _takeover.Visible = state != SessionStates.HumanControl && (string?)info?["backend"] != "visible-desktop"; // visible sessions are already on your screen
        Text = info is null ? "backdesk viewer" : $"backdesk viewer: {ViewerTheme.Status(info).Label}";

        if (png is not null)
        {
            using var ms = new MemoryStream(png);
            using var img = Image.FromStream(ms);
            _canvas.Show(new Bitmap(img), windows, info?["recent"]?.AsArray());
        }
        else if (!live)
        {
            _canvas.EmptyTitle = info is null ? (_lost ? _canvas.EmptyTitle : "Waiting for a Session") : "Session Ended";
            _canvas.EmptyHint = info is null ? _canvas.EmptyHint : _pinned is null ? "The viewer will pick up the next session." : "Close this window, or start a new session.";
            _canvas.Clear();
        }
        else if (frame)
        {
            _canvas.Show(null, windows, null);
        }

        SyncFeed(info?["recent"]?.AsArray());
        _header.Invalidate();
        _now.Invalidate();
    }

    /// <summary>Newest first; rebuilt only when the history changed, so the list does not flicker.</summary>
    private void SyncFeed(JsonArray? recent)
    {
        var items = recent?.OfType<JsonObject>().Reverse().ToList() ?? [];
        var same = items.Count == _feed.Items.Count && (items.Count == 0 || (string?)items[0]["at"] == (string?)((JsonObject)_feed.Items[0])["at"]);
        if (same)
        {
            _feed.Invalidate();
            return;
        }

        _feed.BeginUpdate();
        _feed.Items.Clear();
        foreach (var r in items)
        {
            _feed.Items.Add(r);
        }

        _feed.EndUpdate();
    }

    private void PaintHeader(Graphics g)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var brand = ViewerTheme.Display(17f);
        using var small = ViewerTheme.Ui(9f);
        using var text = new SolidBrush(ViewerTheme.Text);
        using var muted = new SolidBrush(ViewerTheme.Muted);
        using (var mark = new SolidBrush(ViewerTheme.Accent))
        using (var box = ViewerTheme.Rounded(new RectangleF(18, 18, 30, 30), 15))
        {
            g.FillPath(mark, box);
        }

        using (var inner = new SolidBrush(ViewerTheme.Panel))
        {
            g.FillRectangle(inner, 25, 25, 16, 11);
        }

        g.DrawString("BACKDESK", brand, text, 58, 11);
        var sub = _sessionId is null ? "No session" : $"Session {_sessionId}   {(_pinned is null ? "Following new sessions" : "Pinned")}";
        g.DrawString(sub, small, muted, 60, 40);

        var (label, color) = ViewerTheme.Status(_info);
        using var pillFont = ViewerTheme.Ui(10f, FontStyle.Bold);
        var size = g.MeasureString(label, pillFont);
        var pill = new RectangleF(_header.Width - size.Width - 64, 18, size.Width + 46, 32);
        using (var path = ViewerTheme.Rounded(pill, 16))
        using (var fill = new SolidBrush(Color.FromArgb(40, color)))
        using (var edge = new Pen(Color.FromArgb(120, color)))
        {
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }

        var pulse = label == "Agent Working" ? (float)(0.5 + 0.5 * Math.Sin(Environment.TickCount64 / 250.0)) : 1f;
        using (var dot = new SolidBrush(Color.FromArgb((int)(120 + 135 * pulse), color)))
        {
            g.FillEllipse(dot, pill.X + 14, pill.Y + 11, 10, 10);
        }

        using var pillText = new SolidBrush(color);
        g.DrawString(label, pillFont, pillText, pill.X + 30, pill.Y + 6);
        if ((string?)_info?["leaseHolder"] is { } agent)
        {
            var w = g.MeasureString(agent, small).Width;
            g.DrawString(agent, small, muted, pill.X - w - 12, 26);
        }
    }

    private void PaintNow(Graphics g)
    {
        g.Clear(ViewerTheme.Panel);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var card = new RectangleF(0, 0, _now.Width - 1, _now.Height - 10);
        using (var path = ViewerTheme.Rounded(card, 10))
        using (var fill = new SolidBrush(ViewerTheme.Raised))
        {
            g.FillPath(fill, path);
        }

        using var big = ViewerTheme.Ui(12.5f, FontStyle.Bold);
        using var body = ViewerTheme.Ui(9.5f);
        using var text = new SolidBrush(ViewerTheme.Text);
        using var muted = new SolidBrush(ViewerTheme.Muted);
        var state = (string?)_info?["state"];
        var receipt = _info?["lastReceipt"];
        var (headline, detail) = state switch
        {
            null => ("Nothing to Show Yet", "When an agent starts a backdesk session it appears here."),
            SessionStates.Stopped => ("Session Ended", "Its apps were closed."),
            SessionStates.AwaitingHuman => ("The Agent Needs You", (string?)_info?["reason"] ?? "It asked for a human. Hand back when done."),
            SessionStates.HumanControl => ("You Have Control", "The agent cannot send input until you return."),
            SessionStates.Paused => ("Paused", "Agent input is blocked until you resume."),
            _ when receipt is not null => (ViewerTheme.OpLabel((string?)receipt["operation"]), ViewerTheme.Target(receipt["target"], WindowTitle(receipt))),
            _ => ("Ready", "The agent has not acted yet."),
        };
        var area = RectangleF.Inflate(card, -16, -14);
        g.DrawString(headline, big, text, area.X, area.Y);
        g.DrawString(detail, body, muted, new RectangleF(area.X, area.Y + 28, area.Width, 40));
        if (ViewerTheme.At(receipt) is { } at && state is SessionStates.Running)
        {
            var agent = (string?)receipt?["agentId"];
            g.DrawString($"{ViewerTheme.Ago(at)}   via {receipt?["route"]}{(agent is null ? "" : $"   by {agent}")}", body, muted,
                new RectangleF(area.X, area.Bottom - 18, area.Width, 18), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        }
    }

    /// <summary>Title of the top-level window an action went to, from the latest window list.</summary>
    private string? WindowTitle(JsonNode? receipt) =>
        (string?)_windows.OfType<JsonObject>().FirstOrDefault(w => (long?)w["hwnd"] == (long?)receipt?["hwnd"])?["title"];

    private void DrawFeedItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _feed.Items[e.Index] is not JsonObject r)
        {
            return;
        }

        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var back = new SolidBrush(ViewerTheme.Panel))
        {
            g.FillRectangle(back, e.Bounds);
        }

        var b = e.Bounds;
        var op = (string?)r["operation"];
        var fresh = e.Index == 0 && ViewerTheme.At(r) is { } t0 && DateTimeOffset.UtcNow - t0 < TimeSpan.FromSeconds(4);
        using (var circle = new SolidBrush(fresh ? Color.FromArgb(60, ViewerTheme.Accent) : ViewerTheme.Raised))
        {
            g.FillEllipse(circle, b.X + 2, b.Y + 9, 34, 34);
        }

        using (var glyph = new Font("Segoe MDL2 Assets", 11f))
        using (var gb = new SolidBrush(fresh ? ViewerTheme.Accent : ViewerTheme.Muted))
        {
            g.DrawString(ViewerTheme.OpGlyph(op), glyph, gb, b.X + 10, b.Y + 17);
        }

        using var title = ViewerTheme.Ui(9.5f, FontStyle.Bold);
        using var small = ViewerTheme.Ui(8.5f);
        using var text = new SolidBrush(ViewerTheme.Text);
        using var muted = new SolidBrush(ViewerTheme.Muted);
        var when = ViewerTheme.At(r) is { } at ? ViewerTheme.Ago(at) : "";
        var whenWidth = g.MeasureString(when, small).Width;
        g.DrawString(ViewerTheme.OpLabel(op), title, text, b.X + 46, b.Y + 9);
        g.DrawString(when, small, muted, b.Right - whenWidth - 4, b.Y + 11);
        var sub = new RectangleF(b.X + 46, b.Y + 29, b.Width - 50, 18);
        g.DrawString(ViewerTheme.Target(r["target"], WindowTitle(r)), small, muted, sub, new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        if ((bool?)r["frameChanged"] == false)
        {
            using var warn = new SolidBrush(ViewerTheme.Amber);
            g.FillEllipse(warn, b.Right - 10, b.Y + 33, 6, 6);
        }
    }

    /// <summary>A double-buffered surface for owner-drawn parts, so frequent repaints do not flicker.</summary>
    private sealed class PaintBox : Control
    {
        public PaintBox() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _anim.Dispose();
        }

        base.Dispose(disposing);
    }
}
