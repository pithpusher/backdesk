using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Cli;

/// <summary>
/// One long-lived daemon connection with concurrent requests (MCP server, viewer). Cancelling a request's token sends the
/// daemon a cancel for it; the daemon still answers, so held input is released before the call returns.
/// </summary>
internal sealed class DaemonConnection : IAsyncDisposable
{
    private readonly Client _client;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _waiting = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly Task _pump;
    private int _counter;

    private DaemonConnection(Client client)
    {
        _client = client;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Completes when the daemon closes the connection.</summary>
    public Task Closed => _pump;

    public static async Task<DaemonConnection> OpenAsync() =>
        new(await Client.ConnectAsync(autoStart: true) ?? throw new IOException("Could not reach or start the backdesk daemon."));

    /// <summary>Response envelope {ok, result|error}. Throws IOException when the daemon is gone.</summary>
    public async Task<JsonObject> RequestAsync(string op, JsonObject args, CancellationToken ct = default)
    {
        var id = "m" + Interlocked.Increment(ref _counter);
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = tcs;
        if (_pump.IsCompleted)
        {
            _waiting.TryRemove(id, out _);
            throw new IOException("The daemon connection is closed.");
        }

        await SendAsync(new JsonObject { ["id"] = id, ["op"] = op, ["args"] = args });
        await using (ct.Register(() => _ = SendAsync(new JsonObject { ["type"] = ControlOps.Cancel, ["id"] = id })))
        {
            return await tcs.Task;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _pump;
    }

    private async Task SendAsync(JsonObject msg)
    {
        await _write.WaitAsync();
        try
        {
            await _client.SendLineAsync(Json.Compact(msg));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // the pump notices the closed pipe and fails every waiting request
        }
        finally
        {
            _write.Release();
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _client.ReadLineAsync() is { } line)
            {
                if (JsonNode.Parse(line) is JsonObject o && Json.Str(o, "id") is { } id && _waiting.TryRemove(id, out var tcs))
                {
                    tcs.TrySetResult(o);
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or JsonException)
        {
            // connection lost
        }

        foreach (var (id, tcs) in _waiting)
        {
            _waiting.TryRemove(id, out _);
            tcs.TrySetException(new IOException("The daemon connection closed."));
        }
    }
}
