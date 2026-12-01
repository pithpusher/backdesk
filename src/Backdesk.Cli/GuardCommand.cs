using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Backdesk.Windows;

namespace Backdesk.Cli;

/// <summary>
/// `backdesk guard --session &lt;id&gt; --daemon-pid &lt;pid&gt; --timeout &lt;s&gt; [--dry-run]`, started by the daemon on the agent
/// desktop. Switches the input desktop to the agent desktop and always switches back: button, Ctrl+Alt+Backspace,
/// timeout, daemon exit, session end (named event), or any unhandled exception. --dry-run logs the two switches instead.
/// </summary>
internal static class GuardCommand
{
    public static int Run(string[] args)
    {
        var session = Arg(args, "--session") ?? throw new ArgumentException("guard needs --session.");
        var daemonPid = int.Parse(Arg(args, "--daemon-pid") ?? "0", CultureInfo.InvariantCulture);
        var timeout = int.Parse(Arg(args, "--timeout") ?? "120", CultureInfo.InvariantCulture);
        var dryRun = args.Contains("--dry-run");
        var logFile = GuardExit.LogFile(session);
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        var gate = new Lock();
        void Log(string m)
        {
            lock (gate)
            {
                File.AppendAllText(logFile, $"{DateTimeOffset.UtcNow:O} {m}\n");
            }
        }

        DesktopSwitch? sw = null;
        var reason = "guard_error";
        void Return(string why)
        {
            if (sw?.Return(why) == true)
            {
                TakeoverState.Clear(session); // back on the human's desktop: guard-watch has nothing to restore
            }
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log("unhandled exception: " + e.ExceptionObject);
            Return("unhandled_exception");
        };
        var exit = GuardExit.Error;
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Log($"guard start session={session} daemonPid={daemonPid} timeout={timeout}s dryRun={dryRun}");
            using var bar = new GuardBar(timeout);
            var agentDesktop = "backdesk_" + session;
            sw = DesktopSwitch.Enter(agentDesktop, dryRun, Log, ret => TakeoverState.Write(session, agentDesktop, ret, dryRun));
            Watch(bar, () => EventWaitHandle.OpenExisting(GuardExit.EventName(session)).WaitOne(), GuardExit.SessionEnd);
            Watch(bar, () => WaitForDaemon(daemonPid), GuardExit.DaemonExit);
            Application.Run(bar);
            exit = bar.ExitCode;
            reason = GuardExit.Reason((uint)exit);
        }
        catch (Exception e)
        {
            Log("guard failed: " + e.Message);
            exit = GuardExit.Error;
        }
        finally
        {
            Return(reason);
            Log($"guard exit {exit} ({reason})");
        }

        return exit;
    }

    private static void Watch(GuardBar bar, Action wait, int code)
    {
        var t = new Thread(() =>
        {
            try
            {
                wait();
            }
            catch (Exception e) when (e is WaitHandleCannotBeOpenedException or ArgumentException or InvalidOperationException)
            {
                // the event or the daemon is already gone: end now
            }

            bar.Ready.Wait();
            bar.End(code);
        })
        { IsBackground = true };
        t.Start();
    }

    private static void WaitForDaemon(int pid)
    {
        using var p = Process.GetProcessById(pid);
        p.WaitForExit();
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>Topmost bar on the agent desktop: message, countdown, Return and Extend buttons, Ctrl+Alt+Backspace hotkey.</summary>
internal sealed class GuardBar : Form
{
    private const int WmHotkey = 0x0312, HotkeyId = 1, ModAlt = 0x1, ModControl = 0x2, VkBack = 0x08;
    private readonly Label _countdown = new() { AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI", 11f), Margin = new Padding(12, 10, 12, 0) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private int _remaining;

    public GuardBar(int timeoutSeconds)
    {
        _remaining = timeoutSeconds;
        Text = "Backdesk Takeover Guard";
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(150, 60, 0);
        StartPosition = FormStartPosition.Manual;
        var screen = Screen.PrimaryScreen!.Bounds;
        Bounds = new Rectangle(screen.Left, screen.Top, screen.Width, 48);
        var back = new Button { Name = "returnButton", Text = "Return to my desktop", AutoSize = true, BackColor = Color.White, Margin = new Padding(12, 8, 4, 0) };
        var extend = new Button { Name = "extendButton", Text = "Extend 60 s", AutoSize = true, BackColor = Color.White, Margin = new Padding(4, 8, 4, 0) };
        back.Click += (_, _) => End(GuardExit.Button);
        extend.Click += (_, _) =>
        {
            _remaining += 60;
            UpdateText();
        };
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        row.Controls.AddRange([
            new Label { Text = "You are controlling the agent desktop", AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Margin = new Padding(12, 10, 0, 0) },
            _countdown, back, extend,
            new Label { Text = "Ctrl+Alt+Backspace returns", AutoSize = true, ForeColor = Color.White, Margin = new Padding(12, 14, 0, 0) },
        ]);
        Controls.Add(row);
        _timer.Tick += (_, _) =>
        {
            if (--_remaining <= 0)
            {
                End(GuardExit.Timeout);
            }

            UpdateText();
        };
        UpdateText();
        _timer.Start();
    }

    public int ExitCode { get; private set; } = GuardExit.Error;

    /// <summary>Set once the bar is shown, so End can marshal to its thread.</summary>
    public ManualResetEventSlim Ready { get; } = new();

    /// <summary>Thread-safe: records the first reason and closes the bar.</summary>
    public void End(int code)
    {
        if (IsHandleCreated && InvokeRequired)
        {
            try
            {
                BeginInvoke(() => End(code));
            }
            catch (InvalidOperationException)
            {
                // closing already
            }

            return;
        }

        if (ExitCode != GuardExit.Error)
        {
            return;
        }

        ExitCode = code;
        _timer.Stop();
        Close();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Ready.Set();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterHotKey(Handle, HotkeyId, ModControl | ModAlt, VkBack); // best effort; the button and timeout still work
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == HotkeyId)
        {
            End(GuardExit.Hotkey);
            return;
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose(); // Ready is not disposed: watcher threads may still wait on it
        }

        base.Dispose(disposing);
    }

    private void UpdateText() => _countdown.Text = $"{Math.Max(0, _remaining)} s left";

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, int modifiers, int vk);
}
