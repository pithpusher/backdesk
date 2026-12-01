using System.Globalization;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Cli;

/// <summary>
/// `backdesk view [sessionId] [--fps n] [--snapshot &lt;file.json&gt;]`: a normal window on the host desktop that shows a session
/// and its composite frame. Without a sessionId it follows the newest session and picks up the next one when it ends.
/// Frames are fetched only while the viewer is open (default 2/s, 0 = manual refresh); the daemon captures nothing on its own.
/// --snapshot fetches once, writes the summary JSON and the frame PNG beside it, and exits.
/// </summary>
internal static class ViewerCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var fps = double.Parse(Arg(args, "--fps") ?? "2", CultureInfo.InvariantCulture);
        var snapshot = Arg(args, "--snapshot");
        await using var daemon = await DaemonConnection.OpenAsync();
        var sessionId = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && Array.IndexOf(args, a) is var i
            && (i == 0 || !args[i - 1].StartsWith("--", StringComparison.Ordinal)));
        if (snapshot is not null)
        {
            sessionId ??= await NewestSessionAsync(daemon) ?? throw new ArgumentException("No session to view. Start one, or pass a sessionId.");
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

    /// <summary>The most recently created session that is not stopped, or null.</summary>
    internal static async Task<string?> NewestSessionAsync(DaemonConnection daemon)
    {
        var sessions = (await Ok(daemon, "session_list", []))["sessions"]?.AsArray() ?? [];
        return sessions.OfType<JsonObject>()
            .Where(s => (string?)s["state"] != SessionStates.Stopped)
            .OrderByDescending(s => (string?)s["createdAt"], StringComparer.Ordinal)
            .Select(s => (string?)s["sessionId"])
            .FirstOrDefault();
    }

    /// <summary>Session windows with their desktop bounds; empty when the call fails.</summary>
    internal static async Task<JsonArray> WindowsAsync(DaemonConnection daemon, string sessionId)
    {
        var r = await daemon.RequestAsync("window_list", new JsonObject { ["sessionId"] = sessionId });
        return r["result"]?["windows"]?.DeepClone().AsArray() ?? [];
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
