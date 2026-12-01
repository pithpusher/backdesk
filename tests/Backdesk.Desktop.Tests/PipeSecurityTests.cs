using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using Backdesk.Cli;

namespace Backdesk.Desktop.Tests;

/// <summary>Pipe squatting, server identity check and the request line cap.</summary>
[Collection(DesktopCollection.Name)]
[Trait("Category", "Desktop")]
public sealed class PipeSecurityTests(DaemonFixture f)
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;

    private string PipeName(string instance) => "backdesk-" + Me.Value + "-" + instance;

    private async Task EnsureDaemon()
    {
        await using var c = await f.Connect();
        await c.Ok("session_list");
    }

    [Fact]
    public async Task Second_listener_on_the_daemon_pipe_fails()
    {
        await EnsureDaemon();
        var e = Record.Exception(() =>
        {
            using var squat = new NamedPipeServerStream(PipeName(f.Instance), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.FirstPipeInstance);
        });
        Assert.True(e is UnauthorizedAccessException or IOException, $"expected the first-instance pipe to be refused, got {e?.GetType().Name ?? "success"}");
    }

    [Fact]
    public async Task Daemon_refuses_to_start_when_its_pipe_is_squatted()
    {
        var instance = "squat-" + Guid.NewGuid().ToString("N")[..8];
        using var squat = new NamedPipeServerStream(PipeName(instance), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var psi = f.Cli("daemon");
        psi.Environment["BACKDESK_INSTANCE"] = instance;
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var stderr = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(3, p.ExitCode);
        Assert.Contains("already exists", stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// No second Windows account is available here, so the refusal path is tested through the owner-lookup seam, plus the
    /// real lookup against a process of another account (System, pid 4) and against this process.
    /// </summary>
    [Fact]
    public void Client_refuses_a_server_it_cannot_verify()
    {
        var other = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        Assert.Throws<InvalidOperationException>(() => PipeTrust.Verify(1234, _ => other, Me));
        Assert.Throws<InvalidOperationException>(() => PipeTrust.Verify(1234, _ => null, Me));
        PipeTrust.Verify(1234, _ => Me, Me);

        Assert.Equal(Me, PipeTrust.ProcessUser(Environment.ProcessId));
        Assert.Throws<InvalidOperationException>(() => PipeTrust.Verify(4, PipeTrust.ProcessUser, Me));
    }

    [Fact]
    public async Task Client_verifies_a_real_pipe_server()
    {
        var name = "backdesk-trust-" + Guid.NewGuid().ToString("N")[..8];
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accept = server.WaitForConnectionAsync();
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        await accept;
        PipeTrust.VerifyServer(client); // this process: current user
    }

    [Fact]
    public async Task Line_reader_caps_request_lines()
    {
        var text = "first\r\nsecond\n" + new string('x', 100) + "\n" + new string('y', 101) + "\nnever";
        var reader = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes(text)), 100);
        Assert.Equal("first", await reader.ReadLineAsync(CancellationToken.None));
        Assert.Equal("second", await reader.ReadLineAsync(CancellationToken.None));
        Assert.Equal(100, (await reader.ReadLineAsync(CancellationToken.None))!.Length);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadLineAsync(CancellationToken.None));

        var tail = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes("ä\nlast")), 100);
        Assert.Equal("ä", await tail.ReadLineAsync(CancellationToken.None));
        Assert.Equal("last", await tail.ReadLineAsync(CancellationToken.None));
        Assert.Null(await tail.ReadLineAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Daemon_rejects_an_oversized_request_and_drops_the_connection()
    {
        await EnsureDaemon();
        using var pipe = new NamedPipeClientStream(".", PipeName(f.Instance), PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        var big = "{\"id\":\"big\",\"op\":\"session_list\",\"args\":{\"pad\":\"" + new string('a', 1024 * 1024) + "\"}}\n";
        using var reader = new StreamReader(pipe, new UTF8Encoding(false));
        var reading = reader.ReadLineAsync(); // read while writing: the daemon answers before it has read the whole line
        try
        {
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(big)).AsTask().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (IOException)
        {
            // the daemon closed the connection before it read everything
        }

        var line = await reading.WaitAsync(TimeSpan.FromSeconds(15));
        var r = JsonNode.Parse(line!)!.AsObject();
        Assert.False((bool?)r["ok"]);
        Assert.Equal("invalid_argument", (string?)r["error"]!["code"]);
        Assert.Null(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
    }
}
