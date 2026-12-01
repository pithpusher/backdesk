using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>
/// The only code in backdesk that calls SwitchDesktop. Used by the takeover guard (and the daemon's fallback when the
/// guard dies while switched). The doctor verifies that no other type imports SwitchDesktop.
/// </summary>
public sealed class DesktopSwitch
{
    private const uint DesktopSwitchAccess = 0x0100; // DESKTOP_SWITCHDESKTOP
    private readonly IntPtr _returnTo;
    private readonly bool _dryRun;
    private readonly Action<string> _log;
    private bool _returned;

    private DesktopSwitch(string returnName, IntPtr returnTo, bool dryRun, Action<string> log)
    {
        ReturnName = returnName;
        _returnTo = returnTo;
        _dryRun = dryRun;
        _log = log;
    }

    /// <summary>Name of the desktop that was the input desktop before the switch.</summary>
    public string ReturnName { get; }

    /// <summary>
    /// Opens the current input desktop by name (the way back), then makes the calling thread's desktop the input desktop.
    /// Refuses when the input desktop cannot be read or the thread is not on <paramref name="agentDesktop"/>.
    /// </summary>
    public static DesktopSwitch Enter(string agentDesktop, bool dryRun, Action<string> log, Action<string>? beforeSwitch = null)
    {
        var returnName = Windowing.InputDesktopName()
            ?? throw new BackdeskException(ErrorCodes.IsolationCheckFailed, "The input desktop cannot be read (locked or secure desktop); not switching.");
        var own = Native.GetThreadDesktop(Native.GetCurrentThreadId());
        var ownName = Native.ObjectName(own);
        if (!string.Equals(ownName, agentDesktop, StringComparison.OrdinalIgnoreCase) || string.Equals(returnName, agentDesktop, StringComparison.OrdinalIgnoreCase))
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, $"Guard runs on '{ownName}', input desktop is '{returnName}'; expected to switch to '{agentDesktop}'.");
        }

        var returnTo = OpenDesktopW(returnName, 0, false, DesktopSwitchAccess);
        if (returnTo == IntPtr.Zero)
        {
            throw new BackdeskException(ErrorCodes.InternalError, $"Cannot open '{returnName}' to switch back ({Marshal.GetLastPInvokeError()}); not switching.");
        }

        var sw = new DesktopSwitch(returnName, returnTo, dryRun, log);
        try
        {
            beforeSwitch?.Invoke(returnName); // e.g. record the switch for guard-watch before it happens
        }
        catch
        {
            Native.CloseDesktop(returnTo);
            throw;
        }

        if (dryRun)
        {
            log($"dry-run: would SwitchDesktop to {agentDesktop} (return desktop {returnName})");
        }
        else if (!SwitchDesktop(own))
        {
            var err = Marshal.GetLastPInvokeError();
            Native.CloseDesktop(returnTo);
            throw new BackdeskException(ErrorCodes.InternalError, $"SwitchDesktop to {agentDesktop} failed ({err}).");
        }
        else
        {
            log($"switched to {agentDesktop} (return desktop {returnName})");
        }

        return sw;
    }

    /// <summary>Switches back to the desktop that was the input desktop before. Idempotent; false when the switch back failed.</summary>
    public bool Return(string reason)
    {
        if (_returned)
        {
            return true;
        }

        _returned = true;
        var ok = true;
        if (_dryRun)
        {
            _log($"dry-run: would SwitchDesktop back to {ReturnName} (reason {reason})");
        }
        else
        {
            ok = SwitchDesktop(_returnTo);
            _log($"switched back to {ReturnName}: {(ok ? "ok" : "failed " + Marshal.GetLastPInvokeError())} (reason {reason})");
        }

        Native.CloseDesktop(_returnTo);
        return ok;
    }

    /// <summary>Daemon fallback: if the agent desktop is still the input desktop, switch to <paramref name="returnName"/>.</summary>
    public static bool RestoreIfStuck(string agentDesktop, string returnName, bool dryRun, Action<string> log)
    {
        if (!string.Equals(Windowing.InputDesktopName(), agentDesktop, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (dryRun)
        {
            log($"dry-run: would restore input desktop {returnName}");
            return true;
        }

        var h = OpenDesktopW(returnName, 0, false, DesktopSwitchAccess);
        var ok = h != IntPtr.Zero && SwitchDesktop(h);
        log($"fallback switch back to {returnName}: {(ok ? "ok" : "failed " + Marshal.GetLastPInvokeError())}");
        if (h != IntPtr.Zero)
        {
            Native.CloseDesktop(h);
        }

        return ok;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SwitchDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenDesktopW(string name, uint flags, bool inherit, uint access);
}

/// <summary>Exit codes of `backdesk guard`, mapped to takeover end reasons.</summary>
public static class GuardExit
{
    public const int Button = 10, Hotkey = 11, Timeout = 12, DaemonExit = 13, SessionEnd = 14, Error = 20;

    public static string Reason(uint code) => code switch
    {
        Button => "button",
        Hotkey => "hotkey",
        Timeout => "timeout",
        DaemonExit => "daemon_exit",
        SessionEnd => "session_end",
        Error => "guard_error",
        _ => "guard_died",
    };

    /// <summary>Named event the daemon sets to end a takeover (session stop, takeover_end, handback).</summary>
    public static string EventName(string sessionId) => @"Local\backdesk-guard-" + sessionId;

    /// <summary>Named event guard-watch sets once it holds the guard process, so the daemon can let the guard run.</summary>
    public static string WatchReadyEventName(string sessionId) => @"Local\backdesk-guard-watch-" + sessionId;

    public static string LogFile(string sessionId) => Path.Combine(DataPaths.Logs(DataPaths.Root), "guard-" + sessionId + ".log");

    public static string WatchLogFile(string sessionId) => Path.Combine(DataPaths.Logs(DataPaths.Root), "guard-watch-" + sessionId + ".log");
}

/// <summary>
/// takeover-&lt;session&gt;.json: written by the guard before it switches, deleted after it switched back. While it exists the
/// human may be on the agent desktop, so guard-watch restores the saved desktop if the guard exits.
/// </summary>
public static class TakeoverState
{
    public static string PathFor(string sessionId) => Path.Combine(DataPaths.Root, "takeover-" + sessionId + ".json");

    public static void Write(string sessionId, string agentDesktop, string returnDesktop, bool dryRun)
    {
        Directory.CreateDirectory(DataPaths.Root);
        File.WriteAllText(PathFor(sessionId), new System.Text.Json.Nodes.JsonObject
        {
            ["active"] = true, ["agentDesktop"] = agentDesktop, ["returnDesktop"] = returnDesktop, ["dryRun"] = dryRun,
        }.ToJsonString());
    }

    /// <summary>(agent desktop, return desktop, dry run) of an active switch, else null.</summary>
    public static (string Agent, string Return, bool DryRun)? Read(string sessionId)
    {
        try
        {
            var o = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(PathFor(sessionId)))!.AsObject();
            return (bool?)o["active"] == true && (string?)o["agentDesktop"] is { } agent && (string?)o["returnDesktop"] is { } ret
                ? (agent, ret, (bool?)o["dryRun"] == true)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public static void Clear(string sessionId)
    {
        try
        {
            File.Delete(PathFor(sessionId));
        }
        catch (IOException)
        {
            // guard-watch then finds the switch already returned (RestoreIfStuck checks the input desktop)
        }
    }
}

/// <summary>A `backdesk guard` process on the agent desktop. Not in the session job: it must outlive a crash to switch back.</summary>
internal sealed class GuardProcess
{
    private readonly EventWaitHandle _end;
    private readonly IntPtr _process;

    private GuardProcess(int pid, IntPtr process, EventWaitHandle end, Task<string> ended)
    {
        Pid = pid;
        _process = process;
        _end = end;
        Ended = ended;
    }

    public int Pid { get; }

    public Task<string> Ended { get; }

    public static GuardProcess Start(string exe, WinSession s, int timeoutSeconds, bool dryRun)
    {
        var returnName = Windowing.InputDesktopName()
            ?? throw new BackdeskException(ErrorCodes.IsolationCheckFailed, "The input desktop cannot be read (locked or secure desktop); takeover refused.");
        var end = new EventWaitHandle(false, EventResetMode.ManualReset, GuardExit.EventName(s.Id));
        var daemonPid = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string[] dry = dryRun ? ["--dry-run"] : [];

        // suspended until guard-watch holds it: the guard cannot switch before its independent restorer exists
        if (!TryCreate(exe, ["guard", "--session", s.Id, "--daemon-pid", daemonPid, "--timeout", timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), .. dry],
            s.DesktopName, Native.CreateSuspended, out var pi))
        {
            end.Dispose();
            throw new BackdeskException(ErrorCodes.InternalError, $"Could not start the takeover guard ({Marshal.GetLastPInvokeError()}).");
        }

        // guard-watch runs on the human's desktop, outside the session job, and restores that desktop if the guard dies while switched
        using (var watchReady = new EventWaitHandle(false, EventResetMode.ManualReset, GuardExit.WatchReadyEventName(s.Id)))
        {
            var guardPid = pi.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!TryCreate(exe, ["guard-watch", "--session", s.Id, "--guard-pid", guardPid, "--daemon-pid", daemonPid, .. dry], returnName, 0, out var wi)
                || !WaitReady(watchReady, wi.Process))
            {
                var err = Marshal.GetLastPInvokeError();
                Native.CloseHandle(wi.Thread);
                Native.CloseHandle(wi.Process);
                Native.TerminateProcess(pi.Process, 1);
                Native.CloseHandle(pi.Thread);
                Native.CloseHandle(pi.Process);
                end.Dispose();
                throw new BackdeskException(ErrorCodes.InternalError, $"Could not start guard-watch ({err}); takeover refused.");
            }

            Native.CloseHandle(wi.Thread);
            Native.CloseHandle(wi.Process);
        }

        Native.ResumeThread(pi.Thread);
        Native.CloseHandle(pi.Thread);
        var desktop = s.DesktopName;
        var ended = Task.Factory.StartNew(() =>
        {
            Native.WaitForSingleObject(pi.Process, uint.MaxValue);
            Native.GetExitCodeProcess(pi.Process, out var code);
            Native.CloseHandle(pi.Process);
            end.Dispose();
            var reason = GuardExit.Reason(code);
            // The guard switches back itself; if it died while switched, the daemon does it.
            DesktopSwitch.RestoreIfStuck(desktop, returnName, dryRun, m => Trace.WriteLine(m));
            return reason;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return new GuardProcess(pi.ProcessId, pi.Process, end, ended);
    }

    /// <summary>Starts `exe args` on WinSta0\desktop (not in any session job); lpApplicationName is the exe itself.</summary>
    private static bool TryCreate(string exe, string[] args, string desktop, uint extraFlags, out Native.ProcessInformation pi)
    {
        var cmd = new StringBuilder(WinSession.Quote(exe));
        foreach (var a in args)
        {
            cmd.Append(' ').Append(WinSession.Quote(a));
        }

        var si = new Native.StartupInfo { Cb = Marshal.SizeOf<Native.StartupInfo>(), Desktop = @"WinSta0\" + desktop };
        return Native.CreateProcessW(exe, (cmd + "\0").ToCharArray(), IntPtr.Zero, IntPtr.Zero, false,
            Native.CreateUnicodeEnvironment | Native.CreateNoWindow | extraFlags, IntPtr.Zero, null, ref si, out pi);
    }

    /// <summary>Waits (bounded) until guard-watch reports that it holds the guard; false if it exited or never did.</summary>
    private static bool WaitReady(EventWaitHandle ready, IntPtr watchProcess)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until)
        {
            if (ready.WaitOne(100))
            {
                return true;
            }

            if (Native.WaitForSingleObject(watchProcess, 0) == 0)
            {
                return false; // guard-watch exited
            }
        }

        Native.TerminateProcess(watchProcess, 1);
        return false;
    }

    public void RequestEnd()
    {
        try
        {
            _end.Set();
        }
        catch (ObjectDisposedException)
        {
            // already ended
        }
    }

    public void Kill() => Native.TerminateProcess(_process, 1);
}
