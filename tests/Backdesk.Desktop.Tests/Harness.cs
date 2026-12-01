using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Backdesk.Desktop.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DesktopCollection : ICollectionFixture<DaemonFixture>
{
    public const string Name = "Desktop";
}

/// <summary>Builds paths, gives the test daemon its own data dir and pipe, and stops it (and its sessions) at the end.</summary>
public sealed class DaemonFixture : IAsyncLifetime
{
    public DaemonFixture()
    {
        var bin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        Configuration = bin.Parent!.Name;
        var dir = bin;
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Backdesk.sln")))
        {
            dir = dir.Parent;
        }

        RepoRoot = dir?.FullName ?? throw new InvalidOperationException("Backdesk.sln not found above the test binaries.");
        BackdeskExe = Path.Combine(RepoRoot, "src", "Backdesk.Cli", "bin", Configuration, "net10.0-windows", "backdesk.exe");
        FixtureExe = Path.Combine(RepoRoot, "fixtures", "Backdesk.Fixtures", "bin", Configuration, "net10.0-windows", "backdesk-fixture.exe");
        Instance = "test-" + Guid.NewGuid().ToString("N")[..8];
        Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "backdesk", "test-runs", Instance);
        Work = Path.Combine(Home, "work");
        Directory.CreateDirectory(Work);
    }

    public string Configuration { get; }

    public string RepoRoot { get; }

    public string BackdeskExe { get; }

    public string FixtureExe { get; }

    public string Instance { get; }

    public string Home { get; }

    public string Work { get; }

    public List<Process> HostProcesses { get; } = [];

    public ProcessStartInfo Cli(params string[] args)
    {
        var psi = new ProcessStartInfo(BackdeskExe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["BACKDESK_HOME"] = Home;
        psi.Environment["BACKDESK_INSTANCE"] = Instance;
        return psi;
    }

    /// <summary>One-shot CLI call: (exit code, stdout).</summary>
    public async Task<(int Exit, string Stdout)> RunCli(params string[] args)
    {
        using var p = Process.Start(Cli(args))!;
        p.StandardInput.Close();
        var stdout = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        return (p.ExitCode, stdout);
    }

    public async Task<HoldClient> Connect() => await HoldClient.StartAsync(this);

    /// <summary>Pid of this fixture's daemon (written by the daemon to its data dir).</summary>
    public int DaemonPid() => (int)JsonNode.Parse(File.ReadAllText(Path.Combine(Home, "daemon.json")))!["pid"]!;

    /// <summary>Environment that points a child process at this fixture's daemon.</summary>
    public Dictionary<string, string?> Env() => new() { ["BACKDESK_HOME"] = Home, ["BACKDESK_INSTANCE"] = Instance };

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var p in HostProcesses)
        {
            Kill(p);
        }

        await RunCli("daemon-stop");
        await Task.Delay(1500);
        foreach (var p in Process.GetProcessesByName("backdesk-fixture").Where(p => SafePath(p)?.StartsWith(RepoRoot, StringComparison.OrdinalIgnoreCase) == true))
        {
            Kill(p); // last resort; sessions should already have ended them
        }

        try
        {
            Directory.Delete(Home, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a log file may still be closing; the run folder is under %LOCALAPPDATA%\backdesk\test-runs
        }
    }

    public static void Kill(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(true);
                p.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string? SafePath(Process p)
    {
        try
        {
            return p.MainModule?.FileName;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}

/// <summary>A held connection (`backdesk call --hold`): requests in on stdin, responses out on stdout.</summary>
public sealed class HoldClient : IAsyncDisposable
{
    private readonly Process _process;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _waiting = new();
    private readonly Task _pump;
    private int _counter;

    private HoldClient(Process process)
    {
        _process = process;
        _pump = Task.Run(PumpAsync);
    }

    public static Task<HoldClient> StartAsync(DaemonFixture f) => Task.FromResult(new HoldClient(Process.Start(f.Cli("call", "--hold"))!));

    public string Start(string op, JsonObject? args, out Task<JsonObject> response)
    {
        var id = "r" + Interlocked.Increment(ref _counter);
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = tcs;
        var line = new JsonObject { ["id"] = id, ["op"] = op, ["args"] = args ?? [] }.ToJsonString();
        lock (_process)
        {
            _process.StandardInput.WriteLine(line);
            _process.StandardInput.Flush();
        }

        response = tcs.Task.WaitAsync(TimeSpan.FromSeconds(90));
        return id;
    }

    /// <summary>Kills the client process: the daemon sees the connection drop mid-request.</summary>
    public void Kill() => DaemonFixture.Kill(_process);

    public void Cancel(string id)
    {
        lock (_process)
        {
            _process.StandardInput.WriteLine(new JsonObject { ["type"] = "cancel", ["id"] = id }.ToJsonString());
            _process.StandardInput.Flush();
        }
    }

    public async Task<JsonObject> Send(string op, JsonObject? args = null)
    {
        Start(op, args, out var r);
        return await r;
    }

    public async Task<JsonNode> Ok(string op, JsonObject? args = null)
    {
        var r = await Send(op, args);
        Assert.True((bool?)r["ok"] == true, $"{op} failed: {r.ToJsonString()}");
        return r["result"]!;
    }

    public async Task<JsonObject> Err(string code, string op, JsonObject? args = null)
    {
        var r = await Send(op, args);
        Assert.True((bool?)r["ok"] == false, $"{op} should fail with {code}: {r.ToJsonString()}");
        Assert.Equal(code, (string?)r["error"]!["code"]);
        return r["error"]!.AsObject();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _process.StandardInput.Close();
        }
        catch (IOException)
        {
        }

        if (!_process.WaitForExit(15000))
        {
            DaemonFixture.Kill(_process);
        }

        await _pump.WaitAsync(TimeSpan.FromSeconds(5));
        _process.Dispose();
    }

    private async Task PumpAsync()
    {
        while (await _process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (JsonNode.Parse(line) is JsonObject o && (string?)o["id"] is { } id && _waiting.TryRemove(id, out var tcs))
            {
                tcs.TrySetResult(o);
            }
        }

        foreach (var t in _waiting.Values)
        {
            t.TrySetException(new IOException("hold client exited"));
        }
    }
}
