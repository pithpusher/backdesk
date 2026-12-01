using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backdesk.Core;
using Backdesk.Windows;

namespace Backdesk.Cli;

/// <summary>Pipe client. Auto-starts the daemon (detached, no inherited handles) when it is not running.</summary>
internal sealed class Client : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    private Client(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, Utf8, false, 4096, leaveOpen: true);
        _writer = new StreamWriter(pipe, Utf8, 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
    }

    public static async Task<Client?> ConnectAsync(bool autoStart)
    {
        if (await TryConnect(300) is { } c)
        {
            return c;
        }

        if (!autoStart)
        {
            return null;
        }

        HostProcess.StartDetached(Environment.ProcessPath!, ["daemon"]);
        var until = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < until)
        {
            if (await TryConnect(500) is { } started)
            {
                return started;
            }
        }

        return null;
    }

    private static async Task<Client?> TryConnect(int timeoutMs)
    {
        var pipe = new NamedPipeClientStream(".", Endpoint.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(timeoutMs);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            await pipe.DisposeAsync();
            await Task.Delay(100);
            return null;
        }

        try
        {
            PipeTrust.VerifyServer(pipe); // before anything is sent
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }

        return new Client(pipe);
    }

    public Task SendLineAsync(string line) => _writer.WriteLineAsync(line);

    public Task<string?> ReadLineAsync() => _reader.ReadLineAsync();

    /// <summary>One request, one response envelope.</summary>
    public async Task<JsonObject> CallAsync(string op, JsonObject args)
    {
        await SendLineAsync(Json.Compact(new JsonObject { ["id"] = "1", ["op"] = op, ["args"] = args }));
        var line = await ReadLineAsync() ?? throw new IOException("The daemon closed the connection.");
        return JsonNode.Parse(line) as JsonObject ?? throw new JsonException("Bad response.");
    }

    /// <summary>--hold: forwards stdin lines as requests and prints every response line until stdin closes and replies are in.</summary>
    public async Task HoldAsync(string? firstLine, TextReader stdin, TextWriter stdout)
    {
        var pending = 0;
        var stdinDone = false;
        var allDone = new TaskCompletionSource();
        var reading = Task.Run(async () =>
        {
            while (await ReadLineAsync() is { } line)
            {
                await stdout.WriteLineAsync(line);
                await stdout.FlushAsync();
                if (Interlocked.Decrement(ref pending) <= 0 && Volatile.Read(ref stdinDone))
                {
                    break;
                }
            }

            allDone.TrySetResult();
        });
        var counter = 0;
        var first = firstLine;
        while ((first ?? await stdin.ReadLineAsync()) is { } line)
        {
            first = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var msg = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("Each stdin line must be a JSON object.");
            if (Json.Str(msg, "type") != ControlOps.Cancel)
            {
                msg["id"] ??= "h" + Interlocked.Increment(ref counter);
                Interlocked.Increment(ref pending);
            }

            await SendLineAsync(Json.Compact(msg));
        }

        Volatile.Write(ref stdinDone, true);
        if (Volatile.Read(ref pending) > 0)
        {
            await Task.WhenAny(allDone.Task, reading);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _reader.Dispose();
        await _writer.DisposeAsync();
        await _pipe.DisposeAsync();
    }
}
