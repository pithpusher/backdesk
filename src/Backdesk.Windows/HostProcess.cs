using System.Runtime.InteropServices;
using System.Text;

namespace Backdesk.Windows;

/// <summary>Starts a background process with no console and no inherited handles (used to auto-start the daemon).</summary>
public static class HostProcess
{
    public static int StartDetached(string exe, IEnumerable<string> args)
    {
        var cmd = new StringBuilder(WinSession.Quote(exe));
        foreach (var a in args)
        {
            cmd.Append(' ').Append(WinSession.Quote(a));
        }

        var si = new Native.StartupInfo { Cb = Marshal.SizeOf<Native.StartupInfo>() };
        if (!Native.CreateProcessW(null, (cmd + "\0").ToCharArray(), IntPtr.Zero, IntPtr.Zero, false,
            Native.DetachedProcess | Native.CreateNewProcessGroup | Native.CreateUnicodeEnvironment, IntPtr.Zero, null, ref si, out var pi))
        {
            throw new InvalidOperationException($"CreateProcess failed ({Marshal.GetLastPInvokeError()}).");
        }

        Native.CloseHandle(pi.Thread);
        Native.CloseHandle(pi.Process);
        return pi.ProcessId;
    }
}
