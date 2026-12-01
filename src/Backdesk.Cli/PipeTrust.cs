using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Backdesk.Cli;

/// <summary>
/// Client-side check that the pipe server is a process of the current user (no squatter under another account).
/// Every client (CLI, MCP, viewer) runs it before it sends anything. Also linked into the desktop tests.
/// </summary>
internal static class PipeTrust
{
    private const uint ProcessQueryLimitedInformation = 0x1000, TokenQuery = 0x0008;
    private const int TokenUserClass = 1;

    /// <summary>Throws InvalidOperationException unless the server process behind <paramref name="pipe"/> runs as the current user.</summary>
    public static void VerifyServer(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid))
        {
            throw new InvalidOperationException($"Cannot identify the backdesk pipe server ({Marshal.GetLastPInvokeError()}); refusing to use it.");
        }

        Verify((int)pid, ProcessUser, WindowsIdentity.GetCurrent().User!);
    }

    /// <summary>The check itself, with the owner lookup as a seam for tests.</summary>
    public static void Verify(int serverPid, Func<int, SecurityIdentifier?> ownerOf, SecurityIdentifier currentUser)
    {
        var owner = ownerOf(serverPid);
        if (owner is null || owner != currentUser)
        {
            throw new InvalidOperationException(
                $"The backdesk pipe server (pid {serverPid}) does not run as the current user ({owner?.Value ?? "unknown owner"}); refusing to use it.");
        }
    }

    /// <summary>Token user SID of a process; null when the process cannot be opened or queried.</summary>
    public static SecurityIdentifier? ProcessUser(int pid)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token))
            {
                return null;
            }

            try
            {
                GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out var size);
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    // TOKEN_USER starts with SID_AND_ATTRIBUTES, whose first field is the PSID
                    return GetTokenInformation(token, TokenUserClass, buffer, size, out _)
                        ? new SecurityIdentifier(Marshal.ReadIntPtr(buffer))
                        : null;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
