using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>A hidden Win32 desktop, the job object holding its processes, and its worker thread.</summary>
internal sealed class WinSession : IDisposable
{
    private readonly List<IntPtr> _processes = [];

    private WinSession(string id, SessionSpec spec, string desktopName, IntPtr desktop, IntPtr job)
    {
        Id = id;
        Spec = spec;
        Helpers = new HelperThreads(desktop);
        DesktopName = desktopName;
        Desktop = desktop;
        Job = job;
        Thread = new SessionThread(desktop, desktopName);
    }

    public string Id { get; }

    public SessionSpec Spec { get; }

    /// <summary>Disposable threads for calls that can hang in the target (capture, UI Automation).</summary>
    public HelperThreads Helpers { get; }

    public string DesktopName { get; }

    public IntPtr Desktop { get; }

    public IntPtr Job { get; }

    public SessionThread Thread { get; }

    /// <summary>Held buttons and key state, for ReleaseAll. Only touched on the session thread.</summary>
    public HeldInput Held { get; } = new();

    public static WinSession Create(string sessionId, SessionSpec spec)
    {
        var name = "backdesk_" + sessionId;
        var desktop = Native.CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, Native.GenericAll, IntPtr.Zero);
        if (desktop == IntPtr.Zero)
        {
            throw new BackdeskException(ErrorCodes.InternalError, $"CreateDesktop failed ({Marshal.GetLastPInvokeError()}).");
        }

        var job = CreateKillOnCloseJob();
        try
        {
            return new WinSession(sessionId, spec, name, desktop, job);
        }
        catch
        {
            Native.CloseHandle(job);
            Native.CloseDesktop(desktop);
            throw;
        }
    }

    public static IntPtr CreateKillOnCloseJob()
    {
        var job = Native.CreateJobObjectW(IntPtr.Zero, null);
        var limits = new Native.JobExtendedLimits { LimitFlags = Native.JobObjectLimitKillOnJobClose };
        if (job == IntPtr.Zero || !Native.SetInformationJobObject(job, Native.JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<Native.JobExtendedLimits>()))
        {
            throw new BackdeskException(ErrorCodes.InternalError, $"Job object setup failed ({Marshal.GetLastPInvokeError()}).");
        }

        return job;
    }

    /// <summary>
    /// Starts a process on this desktop, suspended, assigns it to the job, then resumes it. <paramref name="path"/> must be the
    /// canonical full path: it is passed as lpApplicationName, so CreateProcess never searches the exe dir, cwd or PATH.
    /// </summary>
    public LaunchResult Launch(string path, IReadOnlyList<string> args, string? cwd)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, "The executable path must be fully qualified.");
        }

        var cmd = new StringBuilder(Quote(path));
        foreach (var a in args)
        {
            cmd.Append(' ').Append(Quote(a));
        }

        var si = new Native.StartupInfo { Cb = Marshal.SizeOf<Native.StartupInfo>(), Desktop = @"WinSta0\" + DesktopName };
        var chars = (cmd + "\0").ToCharArray();
        if (!Native.CreateProcessW(path, chars, IntPtr.Zero, IntPtr.Zero, false, Native.CreateSuspended | Native.CreateUnicodeEnvironment,
            IntPtr.Zero, cwd, ref si, out var pi))
        {
            throw new BackdeskException(ErrorCodes.PermissionDenied, $"CreateProcess failed ({Marshal.GetLastPInvokeError()}).", new JsonObject { ["path"] = path });
        }

        if (!Native.AssignProcessToJobObject(Job, pi.Process))
        {
            var err = Marshal.GetLastPInvokeError();
            Native.CloseHandle(pi.Thread);
            Kill(pi.Process);
            throw new BackdeskException(ErrorCodes.InternalError, $"AssignProcessToJobObject failed ({err}); the process was killed.");
        }

        Native.ResumeThread(pi.Thread);
        Native.CloseHandle(pi.Thread);
        lock (_processes)
        {
            _processes.Add(pi.Process);
        }

        return new LaunchResult(pi.ProcessId, path);
    }

    public bool InJob(uint pid)
    {
        var h = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return Native.IsProcessInJob(h, Job, out var r) && r;
        }
        finally
        {
            Native.CloseHandle(h);
        }
    }

    public void Dispose()
    {
        Native.TerminateJobObject(Job, 1);
        lock (_processes)
        {
            foreach (var p in _processes)
            {
                Native.WaitForSingleObject(p, 3000);
                Native.CloseHandle(p);
            }

            _processes.Clear();
        }

        Thread.Dispose();
        Native.CloseHandle(Job);
        Native.CloseDesktop(Desktop);
    }

    private static void Kill(IntPtr process)
    {
        Native.TerminateProcess(process, 1);
        Native.CloseHandle(process);
    }

    /// <summary>CommandLineToArgvW-compatible quoting.</summary>
    internal static string Quote(string s)
    {
        if (s.Length > 0 && s.IndexOfAny([' ', '\t', '"']) < 0)
        {
            return s;
        }

        var sb = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in s)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }

            sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }

        return sb.Append('\\', slashes * 2).Append('"').ToString();
    }
}

/// <summary>Input this backend is holding down on a session's apps.</summary>
internal sealed class HeldInput
{
    public IntPtr DragTarget { get; set; }

    public uint DragMessageUp { get; set; }

    public IntPtr DragLParam { get; set; }

    public uint AttachedThread { get; set; }

    public byte[]? SavedKeyState { get; set; }
}
