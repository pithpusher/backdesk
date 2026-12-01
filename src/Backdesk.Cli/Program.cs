using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Cli;

/// <summary>
/// backdesk daemon | daemon-stop | ops | doctor | list | start [--json ..] | stop &lt;sessionId&gt;
/// backdesk call &lt;op&gt; [--json '&lt;object&gt;'] [--arg key=value ...] [--hold]
/// backdesk mcp (stdio MCP server) | view [sessionId] | takeover &lt;sessionId&gt; | takeover --help (manual recovery steps)
/// guard and guard-watch (started by the daemon for a takeover)
/// Exit codes: 0 success, 2 contract error (error JSON on stdout), 1 client failure.
/// </summary>
internal static class Program
{
    private const string Usage = "usage: backdesk daemon | daemon-stop | ops | doctor | list | start | stop <sessionId> | call <op> [--json '{..}'] [--arg k=v ...] [--hold]"
        + " | mcp | view [sessionId] [--fps n] [--snapshot file.json] | takeover <sessionId> [--json '{..}'] | takeover --help"
        + " | guard --session <id> --daemon-pid <pid> --timeout <s> [--dry-run] | guard-watch --session <id> --guard-pid <pid> --daemon-pid <pid> [--dry-run]";

    private const string TakeoverHelp = """
        usage: backdesk takeover <sessionId> [--json '{"timeoutSeconds": 120}']
        Switches your screen, keyboard and mouse to the session's hidden desktop. A bar at the top shows the time left.

        To come back:
          1. Click "Return to my desktop" on the bar, or press Ctrl+Alt+Backspace. The timeout also returns you.
          2. If the bar is gone and you are still on the agent desktop: guard-watch (a separate process on your own
             desktop) switches you back when the guard exits; wait a few seconds.
          3. If you are still stuck: press Ctrl+Alt+Del and choose Cancel, or lock with Win+L and sign in again.
             Windows then shows your normal desktop.
          4. Then end the session: backdesk stop <sessionId> (or backdesk daemon-stop). Logs: %LOCALAPPDATA%\backdesk\logs\guard-*.log
        """;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        try
        {
            return args.FirstOrDefault() switch
            {
                "daemon" => await Daemon.RunAsync(),
                "mcp" => await McpCommand.RunAsync(),
                "guard" => GuardCommand.Run(args[1..]),
                "guard-watch" => GuardWatchCommand.Run(args[1..]),
                "takeover" when args.Length < 2 || args.Contains("--help") || args.Contains("-h") => Help(TakeoverHelp),
                "takeover" => await Call("takeover", Merge(ParseArgs(args[2..]), args[1]), false),
                "view" => await ViewerCommand.RunAsync(args[1..]),
                "daemon-stop" => await StopDaemon(),
                "ops" => await Call(ControlOps.Describe, [], false),
                "doctor" => await Call("doctor", ParseArgs(args[1..]), false),
                "list" => await Call("session_list", ParseArgs(args[1..]), false),
                "start" => await Call("session_start", ParseArgs(args[1..]), false),
                "stop" when args.Length >= 2 => await Call("session_stop", new JsonObject { ["sessionId"] = args[1] }, false),
                "call" => await CallCommand(args[1..]),
                _ => Fail(Usage),
            };
        }
        catch (Exception e) when (e is IOException or JsonException or ArgumentException or InvalidOperationException)
        {
            return Fail("backdesk: " + e.Message);
        }
    }

    private static async Task<int> CallCommand(string[] rest)
    {
        var hold = rest.Contains("--hold");
        var op = rest.Length > 0 && !rest[0].StartsWith("--", StringComparison.Ordinal) ? rest[0] : null;
        var args = ParseArgs(op is null ? rest : rest[1..]);
        if (op is null && !hold)
        {
            return Fail(Usage);
        }

        if (!hold)
        {
            return await Call(op!, args, false);
        }

        await using var client = await Client.ConnectAsync(autoStart: true) ?? throw new IOException("Could not reach or start the backdesk daemon.");
        var first = op is null ? null : Json.Compact(new JsonObject { ["id"] = "0", ["op"] = op, ["args"] = args });
        await client.HoldAsync(first, Console.In, Console.Out);
        return 0;
    }

    private static async Task<int> Call(string op, JsonObject args, bool quietIfDown)
    {
        await using var client = await Client.ConnectAsync(autoStart: !quietIfDown);
        if (client is null)
        {
            return quietIfDown ? 0 : Fail("backdesk: could not reach or start the daemon.");
        }

        var response = await client.CallAsync(op, args);
        var ok = (bool?)response["ok"] == true;
        var body = ok ? response["result"] : response["error"];
        Console.Out.WriteLine(body?.ToJsonString(Json.Pretty) ?? "null");
        return ok ? 0 : 2;
    }

    private static async Task<int> StopDaemon()
    {
        await using var client = await Client.ConnectAsync(autoStart: false);
        if (client is null)
        {
            Console.Out.WriteLine("{\"stopping\": false, \"running\": false}");
            return 0;
        }

        var response = await client.CallAsync(ControlOps.DaemonStop, []);
        Console.Out.WriteLine(response["result"]?.ToJsonString() ?? "{}");
        return 0;
    }

    /// <summary>--json '{...}' then --arg key=value (value parsed as JSON when it is valid JSON, else a string).</summary>
    internal static JsonObject ParseArgs(string[] rest)
    {
        var result = new JsonObject();
        for (var i = 0; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--json" when i + 1 < rest.Length:
                    var obj = JsonNode.Parse(rest[++i]) as JsonObject ?? throw new ArgumentException("--json must be a JSON object.");
                    foreach (var (k, v) in obj)
                    {
                        result[k] = v?.DeepClone();
                    }

                    break;
                case "--arg" when i + 1 < rest.Length:
                    var kv = rest[++i];
                    var eq = kv.IndexOf('=', StringComparison.Ordinal);
                    if (eq <= 0)
                    {
                        throw new ArgumentException($"--arg expects key=value, got '{kv}'.");
                    }

                    result[kv[..eq]] = ParseValue(kv[(eq + 1)..]);
                    break;
                case "--hold":
                    break;
                default:
                    throw new ArgumentException($"Unexpected argument '{rest[i]}'.");
            }
        }

        return result;
    }

    private static JsonNode? ParseValue(string raw)
    {
        try
        {
            return JsonNode.Parse(raw) ?? JsonValue.Create(raw);
        }
        catch (JsonException)
        {
            return JsonValue.Create(raw);
        }
    }

    private static JsonObject Merge(JsonObject args, string sessionId)
    {
        args["sessionId"] = sessionId;
        return args;
    }

    private static int Help(string text)
    {
        Console.Out.WriteLine(text);
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
