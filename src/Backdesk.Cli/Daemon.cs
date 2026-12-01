using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backdesk.Core;
using Backdesk.Windows;

namespace Backdesk.Cli;

/// <summary>Per-user broker: a named pipe restricted to the current user, newline-delimited JSON, one Broker.</summary>
internal sealed class Daemon
{
    /// <summary>Longest accepted request line. Responses (observe images) are not capped.</summary>
    public const int MaxRequestBytes = 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, Task> _connections = new();
    private readonly JsonlLog _log;
    private readonly Broker _broker;
    private int _connectionCounter;

    private Daemon(Broker broker, JsonlLog log)
    {
        _broker = broker;
        _log = log;
    }

    public static async Task<int> RunAsync()
    {
        using var mutex = new Mutex(true, Endpoint.MutexName, out var first);
        if (!first)
        {
            await Console.Error.WriteLineAsync("backdesk daemon is already running.");
            return 0;
        }

        NamedPipeServerStream firstPipe;
        try
        {
            firstPipe = CreatePipe(firstInstance: true);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // another process already listens on our pipe name: never share it (clients could reach a squatter)
            await Console.Error.WriteLineAsync($"backdesk daemon: the pipe {Endpoint.PipeName} already exists and belongs to another process ({e.Message}). Not starting.");
            return 3;
        }

        HiddenDesktopBackend.EnableDpiAwareness();
        var dataDir = DataPaths.Root;
        Directory.CreateDirectory(dataDir);
        var log = new JsonlLog(DataPaths.Logs(dataDir));
        var pruned = log.Prune(TimeSpan.FromDays(7));
        using var backend = new HiddenDesktopBackend { GuardExe = Environment.ProcessPath };
        using var overlay = new AgentOverlay(backend);
        await File.WriteAllTextAsync(Path.Combine(dataDir, "daemon.json"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["startedAt"] = DateTimeOffset.UtcNow }.ToJsonString());
        await using var broker = new Broker(backend.AsSet(), new BrokerOptions(dataDir, MachineIdentity.LoadOrCreate(dataDir)), SystemClock.Instance);
        var daemon = new Daemon(broker, log);
        log.Write("daemon_start", new JsonObject { ["pid"] = Environment.ProcessId, ["prunedLogs"] = pruned });
        await daemon.ServeAsync(firstPipe);
        await broker.DisposeAsync();
        log.Write("daemon_stop");
        return 0;
    }

    private async Task ServeAsync(NamedPipeServerStream firstPipe)
    {
        var sweeper = SweepLoop();
        var next = firstPipe;
        while (!_stop.IsCancellationRequested)
        {
            var pipe = next ?? CreatePipe(firstInstance: false);
            next = null;
            try
            {
                await pipe.WaitForConnectionAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                break;
            }

            var id = "conn" + Interlocked.Increment(ref _connectionCounter);
            _connections[id] = Task.Run(() => ServeConnectionAsync(id, pipe));
        }

        await Task.WhenAll(_connections.Values.Append(sweeper));
    }

    /// <summary>
    /// Current user only, and remote clients rejected (deny ACE for NETWORK, the ACL form of PIPE_REJECT_REMOTE_CLIENTS).
    /// The first instance uses FILE_FLAG_FIRST_PIPE_INSTANCE: it fails when someone else created the name first.
    /// </summary>
    internal static NamedPipeServerStream CreatePipe(bool firstInstance)
    {
        var user = WindowsIdentity.GetCurrent().User!;
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        var options = PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(Endpoint.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, options, 0, 0, security);
    }

    private async Task SweepLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, _stop.Token);
                await _broker.SweepAsync();
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ServeConnectionAsync(string connId, NamedPipeServerStream pipe)
    {
        var inflight = new ConcurrentDictionary<string, CancellationTokenSource>();
        var writeGate = new SemaphoreSlim(1, 1);
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var running = new List<Task>();
        _log.Write("connect", new JsonObject { ["conn"] = connId });
        try
        {
            var reader = new LineReader(pipe, MaxRequestBytes);
            var writer = new StreamWriter(pipe, Utf8, 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            while (await ReadLine(reader, writer, writeGate, connId, connCts.Token) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                running.RemoveAll(t => t.IsCompleted);
                running.Add(HandleLineAsync(connId, line, writer, writeGate, inflight, connCts.Token));
            }
        }
        catch (IOException)
        {
            // client went away
        }
        finally
        {
            await connCts.CancelAsync();
            foreach (var cts in inflight.Values)
            {
                await cts.CancelAsync();
            }

            await Task.WhenAll(running);
            var released = await _broker.Leases.ReleaseConnectionAsync(connId); // ReleaseAll runs first
            _log.Write("disconnect", new JsonObject { ["conn"] = connId, ["leasesReleased"] = released });
            await pipe.DisposeAsync();
            _connections.TryRemove(connId, out _);
        }
    }

    /// <summary>Next request line; null when the connection ends or must be dropped (an over-long line gets invalid_argument first).</summary>
    private async Task<string?> ReadLine(LineReader reader, StreamWriter writer, SemaphoreSlim gate, string connId, CancellationToken ct)
    {
        try
        {
            return await reader.ReadLineAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (InvalidDataException e)
        {
            _log.Write("request_too_large", new JsonObject { ["conn"] = connId });
            await Send(writer, gate, Envelope(null, Broker.Failure(BackdeskError.Of(ErrorCodes.InvalidArgument, e.Message + " The connection is closed."))));
            return null;
        }
    }

    private async Task HandleLineAsync(string connId, string line, StreamWriter writer, SemaphoreSlim gate,
        ConcurrentDictionary<string, CancellationTokenSource> inflight, CancellationToken connToken)
    {
        await Task.Yield();
        JsonObject msg;
        try
        {
            msg = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("not an object");
        }
        catch (JsonException e)
        {
            await Send(writer, gate, Envelope(null, Broker.Failure(BackdeskError.Of(ErrorCodes.InvalidArgument, "Bad request JSON: " + e.Message))));
            return;
        }

        var id = Json.Str(msg, "id") ?? Guid.NewGuid().ToString("N")[..8];
        if (Json.Str(msg, "type") == ControlOps.Cancel)
        {
            if (inflight.TryGetValue(id, out var target))
            {
                await target.CancelAsync();
            }

            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(connToken);
        inflight[id] = cts;
        var sw = Stopwatch.StartNew();
        var op = Json.Str(msg, "op") ?? "";
        var response = await Dispatch(connId, op, msg["args"] as JsonObject, cts.Token);
        inflight.TryRemove(id, out _);
        _log.Write("request", new JsonObject
        {
            ["conn"] = connId, ["id"] = id, ["op"] = op, ["ok"] = response["ok"]?.DeepClone(),
            ["code"] = response["error"]?["code"]?.DeepClone(), ["ms"] = sw.ElapsedMilliseconds,
        });
        await Send(writer, gate, Envelope(id, response));
    }

    private async Task<JsonObject> Dispatch(string connId, string op, JsonObject? args, CancellationToken ct)
    {
        switch (op)
        {
            case ControlOps.Describe:
                return new JsonObject { ["ok"] = true, ["result"] = new JsonObject { ["operations"] = _broker.Operations.Describe() } };
            case ControlOps.DaemonStop:
                _ = Task.Run(async () =>
                {
                    await Task.Delay(100);
                    await _stop.CancelAsync();
                });
                return new JsonObject { ["ok"] = true, ["result"] = new JsonObject { ["stopping"] = true } };
            default:
                return await _broker.HandleAsync(connId, op, args, ct);
        }
    }

    private static JsonObject Envelope(string? id, JsonObject response)
    {
        var env = new JsonObject { ["id"] = id };
        foreach (var (k, v) in response)
        {
            env[k] = v?.DeepClone();
        }

        return env;
    }

    private static async Task Send(StreamWriter writer, SemaphoreSlim gate, JsonObject env)
    {
        await gate.WaitAsync();
        try
        {
            await writer.WriteLineAsync(Json.Compact(env));
        }
        catch (IOException)
        {
            // client gone; its leases are released when the read loop ends
        }
        finally
        {
            gate.Release();
        }
    }
}
