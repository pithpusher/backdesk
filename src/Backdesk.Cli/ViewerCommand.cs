using System.Globalization;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Cli;

/// <summary>
/// `backdesk view [sessionId] [--fps n] [--snapshot &lt;file.json&gt;]`: a normal window on the host desktop that shows a session
/// and its composite frame. Frames are fetched only while the viewer is open (default 1/s, 0 = manual refresh); the daemon
/// captures nothing on its own. --snapshot fetches once, writes the summary JSON and the frame PNG beside it, and exits.
/// </summary>
internal static class ViewerCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var fps = double.Parse(Arg(args, "--fps") ?? "1", CultureInfo.InvariantCulture);
        var snapshot = Arg(args, "--snapshot");
        await using var daemon = await DaemonConnection.OpenAsync();
        var sessionId = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && Array.IndexOf(args, a) is var i
            && (i == 0 || !args[i - 1].StartsWith("--", StringComparison.Ordinal)));
        sessionId ??= (string?)(await Ok(daemon, "session_list", []))["sessions"]?.AsArray().FirstOrDefault()?["sessionId"]
            ?? throw new ArgumentException("No session to view. Start one, or pass a sessionId.");
        if (snapshot is not null)
        {
            var (info, png) = await FetchAsync(daemon, sessionId, true);
            if (png is not null)
            {
                await File.WriteAllBytesAsync(Path.ChangeExtension(snapshot, ".png"), png);
            }

            info["framePng"] = png is null ? null : Path.ChangeExtension(snapshot, ".png");
            await File.WriteAllTextAsync(snapshot, info.ToJsonString(Json.Pretty));
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var form = new ViewerForm(daemon, sessionId, fps);
        Application.Run(form);
        return 0;
    }

    /// <summary>session_inspect plus (optionally) a composite frame of the session desktop.</summary>
    internal static async Task<(JsonObject Info, byte[]? Png)> FetchAsync(DaemonConnection daemon, string sessionId, bool frame)
    {
        var info = (await Ok(daemon, "session_inspect", new JsonObject { ["sessionId"] = sessionId })).AsObject();
        if (!frame)
        {
            return (info, null);
        }

        var obs = await daemon.RequestAsync("observe", new JsonObject { ["sessionId"] = sessionId });
        var b64 = (string?)obs["result"]?["image"]?["pngBase64"];
        return (info, b64 is null ? null : Convert.FromBase64String(b64));
    }

    internal static async Task<JsonNode> Ok(DaemonConnection daemon, string op, JsonObject args)
    {
        var r = await daemon.RequestAsync(op, args);
        return (bool?)r["ok"] == true ? r["result"]! : throw new BackdeskException(BackdeskError.FromJson(r["error"]!.AsObject()));
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

internal sealed class ViewerForm : Form
{
    private readonly DaemonConnection _daemon;
    private readonly string _sessionId;
    private readonly Label _summary = new() { Dock = DockStyle.Top, Height = 110, Font = new Font("Consolas", 9.5f), Padding = new Padding(6) };
    private readonly PictureBox _frame = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(48, 48, 48) };
    private readonly Button _pause = new() { Text = "Pause", AutoSize = true };
    private readonly System.Windows.Forms.Timer _timer = new();
    private bool _busy;
    private string _state = "";

    public ViewerForm(DaemonConnection daemon, string sessionId, double fps)
    {
        _daemon = daemon;
        _sessionId = sessionId;
        Text = "backdesk viewer - " + sessionId;
        Size = new Size(1100, 800);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(4) };
        bar.Controls.AddRange([
            Button("Stop session", () => Act("session_stop")),
            _pause,
            Button("Take over", () => Act("takeover")),
            Button("Hand back", () => Act("handback")),
            Button("Refresh", () => Task.CompletedTask),
        ]);
        _pause.Click += async (_, _) => await Act(_state == SessionStates.Paused ? "session_resume" : "session_pause");
        Controls.Add(_frame);
        Controls.Add(_summary);
        Controls.Add(bar);
        if (fps > 0)
        {
            _timer.Interval = (int)Math.Max(100, 1000 / fps);
            _timer.Tick += async (_, _) => await RefreshAsync();
            _timer.Start();
        }

        Shown += async (_, _) => await RefreshAsync();
        FormClosed += (_, _) => _timer.Stop();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _frame.Image?.Dispose();
        }

        base.Dispose(disposing);
    }

    private Button Button(string text, Func<Task> action)
    {
        var b = new Button { Text = text, AutoSize = true };
        b.Click += async (_, _) =>
        {
            await action();
            await RefreshAsync();
        };
        return b;
    }

    private async Task Act(string op)
    {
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

    private async Task RefreshAsync()
    {
        if (_busy || IsDisposed)
        {
            return;
        }

        _busy = true;
        try
        {
            var (info, png) = await ViewerCommand.FetchAsync(_daemon, _sessionId, true);
            _state = (string?)info["state"] ?? "";
            _pause.Text = _state == SessionStates.Paused ? "Resume" : "Pause";
            var receipt = info["lastReceipt"];
            _summary.Text = string.Join(Environment.NewLine,
                $"machine {info["machineId"]}   session {info["sessionId"]}   state {_state}",
                $"lease holder: {info["leaseHolder"]?.ToString() ?? "(none)"}   reason: {info["reason"]?.ToString() ?? "-"}",
                $"active window: {info["activeWindow"]?["title"]?.ToString() ?? "(none)"}",
                $"last receipt: {(receipt is null ? "-" : $"{receipt["operation"]} via {receipt["route"]} at {receipt["at"]}, frame changed {receipt["frameChanged"]}")}",
                $"takeover: {info["takeover"]?.ToJsonString() ?? "-"}   last takeover end: {info["lastTakeoverEnd"]?.ToString() ?? "-"}");
            if (png is not null)
            {
                var old = _frame.Image;
                using var ms = new MemoryStream(png);
                using var img = Image.FromStream(ms);
                _frame.Image = new Bitmap(img);
                old?.Dispose();
            }
        }
        catch (Exception e) when (e is BackdeskException or IOException)
        {
            _summary.Text = "error: " + e.Message;
            if (e is IOException)
            {
                _timer.Stop();
            }
        }
        finally
        {
            _busy = false;
        }
    }
}
