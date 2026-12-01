using System.Diagnostics;
using System.Globalization;
using Backdesk.Windows;

namespace Backdesk.Cli;

/// <summary>
/// `backdesk guard-watch --session &lt;id&gt; --guard-pid &lt;pid&gt; --daemon-pid &lt;pid&gt; [--dry-run]`: the independent restorer.
/// Started by the daemon on the human's (original) desktop, outside the session job, before the guard may switch. Waits for
/// the guard and the daemon; when the guard exits for any reason while takeover-&lt;session&gt;.json still records an active
/// switch, it switches back to the saved desktop. --dry-run logs what it would do instead.
/// </summary>
internal static class GuardWatchCommand
{
    public static int Run(string[] args)
    {
        var session = Arg(args, "--session") ?? throw new ArgumentException("guard-watch needs --session.");
        var guardPid = int.Parse(Arg(args, "--guard-pid") ?? throw new ArgumentException("guard-watch needs --guard-pid."), CultureInfo.InvariantCulture);
        var daemonPid = int.Parse(Arg(args, "--daemon-pid") ?? "0", CultureInfo.InvariantCulture);
        var dryRun = args.Contains("--dry-run");
        var logFile = GuardExit.WatchLogFile(session);
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        void Log(string m) => File.AppendAllText(logFile, $"{DateTimeOffset.UtcNow:O} {m}\n");

        Log($"guard-watch start session={session} guardPid={guardPid} daemonPid={daemonPid} dryRun={dryRun}");
        using var guard = Open(guardPid);
        using var daemon = Open(daemonPid);
        SignalReady(session);
        if (guard is not null)
        {
            var guardExit = guard.WaitForExitAsync();
            if (daemon is not null && Task.WaitAny(guardExit, daemon.WaitForExitAsync()) == 1)
            {
                Log("daemon exited; waiting for the guard to switch back");
            }

            guardExit.Wait();
        }

        Log("guard exited");
        if (TakeoverState.Read(session) is not { } active)
        {
            Log("no active switch recorded; nothing to restore");
            return 0;
        }

        Log($"guard exited while a switch to {active.Agent} was recorded as active");
        if (dryRun || active.DryRun)
        {
            Log($"dry-run: would restore input desktop {active.Return}");
        }
        else if (!DesktopSwitch.RestoreIfStuck(active.Agent, active.Return, false, Log))
        {
            Log("input desktop is not the agent desktop; nothing to switch");
        }

        TakeoverState.Clear(session);
        return 0;
    }

    private static Process? Open(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        try
        {
            var p = Process.GetProcessById(pid);
            _ = p.SafeHandle; // hold the handle now, so a reused pid can never stand in for it later
            return p;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null; // already gone
        }
    }

    private static void SignalReady(string session)
    {
        try
        {
            using var ready = EventWaitHandle.OpenExisting(GuardExit.WatchReadyEventName(session));
            ready.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // started by hand: nobody waits
        }
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
