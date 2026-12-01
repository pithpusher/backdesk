using System.Security.Principal;

namespace Backdesk.Cli;

/// <summary>Pipe and mutex names. BACKDESK_INSTANCE (tests) adds a suffix so a test daemon never meets the user's daemon.</summary>
internal static class Endpoint
{
    public static string UserSid => WindowsIdentity.GetCurrent().User!.Value;

    private static string Suffix => Environment.GetEnvironmentVariable("BACKDESK_INSTANCE") is { Length: > 0 } i ? "-" + i : "";

    public static string PipeName => "backdesk-" + UserSid + Suffix;

    public static string MutexName => @"Local\backdesk-daemon-" + UserSid + Suffix;
}

/// <summary>Internal control messages understood by the daemon (not operations).</summary>
internal static class ControlOps
{
    public const string Describe = "__describe";
    public const string DaemonStop = "__daemon_stop";
    public const string Cancel = "cancel";
}
