using System.Text.Json.Nodes;

namespace Backdesk.Fixtures;

/// <summary>"canvas" mode: custom-painted surface that records every down/move/up and paints strokes.</summary>
internal sealed class CanvasForm : Form
{
    public CanvasForm(StateWriter state)
    {
        Text = "Backdesk Fixture Canvas";
        Name = "canvasForm";
        StartPosition = FormStartPosition.Manual;
        Location = new(80, 80);
        ClientSize = new(400, 300);
        Controls.Add(new Canvas(state) { Name = "canvas", Dock = DockStyle.Fill });
    }

    private sealed class Canvas : Control
    {
        private readonly StateWriter _state;
        private readonly List<List<Point>> _strokes = [];
        private List<Point>? _current;

        public Canvas(StateWriter state)
        {
            _state = state;
            BackColor = Color.White;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            _current = [e.Location];
            _strokes.Add(_current);
            Publish();
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_current is not null)
            {
                _current.Add(e.Location);
                Publish();
                Invalidate();
            }

            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_current is not null)
            {
                _current.Add(e.Location);
                _current = null;
                Publish();
                Invalidate();
            }

            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var pen = new Pen(Color.Black, 3);
            foreach (var s in _strokes.Where(s => s.Count > 1))
            {
                e.Graphics.DrawLines(pen, s.ToArray());
            }

            base.OnPaint(e);
        }

        private void Publish()
        {
            var arr = new JsonArray();
            foreach (var s in _strokes)
            {
                arr.Add(new JsonObject
                {
                    ["open"] = ReferenceEquals(s, _current),
                    ["points"] = new JsonArray([.. s.Select(p => (JsonNode)new JsonArray(p.X, p.Y))]),
                });
            }

            _state.Set("strokes", arr);
            _state.Set("canvasHwnd", Handle.ToInt64());
        }
    }
}

/// <summary>"hang" mode: blocks its UI thread right after it is ready, until the process is killed.</summary>
internal sealed class HangForm : Form
{
    public HangForm(StateWriter state)
    {
        Text = "Backdesk Fixture Hang";
        Name = "hangForm";
        StartPosition = FormStartPosition.Manual;
        Location = new(120, 120);
        ClientSize = new(300, 160);
        Controls.Add(new Label { Text = "I will hang", Location = new(20, 20), AutoSize = true });
        Shown += (_, _) => BeginInvoke(() =>
        {
            Thread.Sleep(300);
            state.Set("hung", true);
            Thread.Sleep(Timeout.Infinite);
        });
    }
}

/// <summary>"black" mode: borderless window painted pure black, for black-frame diagnosis.</summary>
internal sealed class BlackForm : Form
{
    public BlackForm(StateWriter state)
    {
        Text = "Backdesk Fixture Black";
        Name = "blackForm";
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.Black;
        StartPosition = FormStartPosition.Manual;
        Location = new(100, 100);
        ClientSize = new(300, 200);
        Shown += (_, _) => state.Set("hwnd", Handle.ToInt64());
    }
}

/// <summary>
/// "sentinel" mode: the only fixture window on the host desktop. Never activates; sits in the primary
/// monitor's bottom-right corner; counts every key, mouse, focus and activation message it receives (names and times only),
/// and through low-level hooks counts injected keyboard and mouse events on the whole host desktop (see <see cref="InjectedInput"/>).
/// </summary>
internal sealed class SentinelForm : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private readonly StateWriter _state;
    private readonly System.Windows.Forms.Timer _publish = new() { Interval = 200 };
    private int _count;
    private (int Keyboard, int Mouse) _published = (-1, -1);

    public SentinelForm(StateWriter state)
    {
        _state = state;
        Text = "Backdesk Sentinel";
        Name = "sentinelForm";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        BackColor = Color.DarkOrange;
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Size = new(48, 32);
        Location = new(area.Right - Width, area.Bottom - Height);
        Shown += (_, _) =>
        {
            _state.Set("hwnd", Handle.ToInt64());
            _state.Set("hooksInstalled", InjectedInput.Install());
            Publish();
            _publish.Tick += (_, _) => Publish();
            _publish.Start();
            _state.Set("inputEvents", 0);
        };
    }

    /// <summary>Copies the hook counters to the state file when they change (never from inside the hook).</summary>
    private void Publish()
    {
        var now = (InjectedInput.Keyboard, InjectedInput.Mouse);
        if (now == _published)
        {
            return;
        }

        _published = now;
        _state.Set("injectedKeyboard", now.Keyboard);
        _state.Set("injectedMouse", now.Mouse);
        _state.Set("lastInjectedTicks", InjectedInput.LastInjectedTicks);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _publish.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExNoActivate | WsExToolWindow;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (MessageNames.Any(m.Msg) is { } name)
        {
            _count++;
            _state.Event(name, m.HWnd); // message name and time only: the human's pointer may cross this window
            _state.Set("inputEvents", _count);
        }

        base.WndProc(ref m);
    }
}
