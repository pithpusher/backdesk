using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backdesk.Core;

public sealed record BrokerOptions(string DataDir, string MachineId);

internal sealed class SessionRecord(SessionHandle handle, SessionSpec spec, DateTimeOffset createdAt)
{
    public SessionHandle Handle { get; } = handle;

    public string Id => Handle.SessionId;

    public SessionSpec Spec { get; } = spec;

    public IPermissionPolicy Policy { get; } = new SpecPermissionPolicy(spec);

    public DateTimeOffset CreatedAt { get; } = createdAt;

    public string State { get; set; } = SessionStates.Running;

    /// <summary>Why the agent asked for a human (set while awaiting_human).</summary>
    public string? Reason { get; set; }

    public JsonObject? LastReceipt { get; set; }

    /// <summary>Set between workflow_record_start and workflow_record_stop.</summary>
    public WorkflowRecording? Recording { get; set; }

    /// <summary>The session's last actions (in memory only), when the spec keeps history.</summary>
    public WorkflowRecording? History { get; } =
        spec.History ? new WorkflowRecording("history", null, createdAt, SessionSpec.HistorySteps) : null;

    /// <summary>The last <see cref="RecentMax"/> receipt summaries, oldest first (in memory only; for the viewer).</summary>
    public List<JsonObject> Recent { get; } = [];

    public const int RecentMax = 30;

    public TakeoverRun? Takeover { get; set; }

    /// <summary>Completes after a takeover ended and the state was restored.</summary>
    public Task? TakeoverWatch { get; set; }

    public string? LastTakeoverEnd { get; set; }

    /// <summary>Answer to the pending handoff_request: handed_back, declined or session_stopped.</summary>
    public TaskCompletionSource<string>? HandoffAnswer { get; set; }

    /// <summary>Actions on one session run one at a time.</summary>
    public SemaphoreSlim ActionGate { get; } = new(1, 1);

    /// <summary>Cancelled when pause, handoff or takeover interrupts the action in progress.</summary>
    public CancellationToken InterruptToken => Volatile.Read(ref _interrupt).Token;

    private CancellationTokenSource _interrupt = new();

    public void Interrupt() => Interlocked.Exchange(ref _interrupt, new CancellationTokenSource()).Cancel();
}

/// <summary>
/// Workflow core: owns sessions, leases, observations and the journal, and dispatches the operation table.
/// Never references OS types; everything OS-specific goes through <see cref="BackendSet"/>.
/// </summary>
public sealed class Broker : IAsyncDisposable
{
    public Broker(BackendSet backend, BrokerOptions options, IClock clock)
    {
        Backend = backend;
        Options = options;
        Clock = clock;
        Leases = new LeaseManager(clock, ReleaseAllAsync);
        // a lease that ends (release, idle, ttl, connection drop) stops its holder's action in progress; queued ones fail the lease recheck
        Leases.LeaseEnded += (lease, _) =>
        {
            if (Sessions.TryGetValue(lease.SessionId, out var s))
            {
                s.Interrupt();
            }
        };
        Observations = new ObservationStore(clock);
        Journal = ActionJournal.Open(DataPaths.Journal(options.DataDir), clock);
        Operations = OperationCatalog.Build(this);
    }

    public OperationTable Operations { get; }

    public LeaseManager Leases { get; }

    internal BackendSet Backend { get; }

    internal BrokerOptions Options { get; }

    internal IClock Clock { get; }

    internal ObservationStore Observations { get; }

    internal ActionJournal Journal { get; }

    internal ConcurrentDictionary<string, SessionRecord> Sessions { get; } = new();

    /// <summary>Runs one request and returns {ok, result} or {ok:false, error}.</summary>
    public async Task<JsonObject> HandleAsync(string connectionId, string op, JsonObject? args, CancellationToken ct)
    {
        try
        {
            var normalized = args is null ? [] : (JsonObject)JsonNode.Parse(args.ToJsonString())!;
            if (Json.Str(normalized, "machineId") is { } m && m != Options.MachineId)
            {
                throw new BackdeskException(ErrorCodes.WrongMachine, $"This daemon runs on machine {Options.MachineId}, not {m}.",
                    new JsonObject { ["machineId"] = Options.MachineId });
            }

            var ctx = new OpContext(connectionId);
            var (targets, step) = await DescribeForRecordingAsync(op, normalized, ct);
            var result = await RunOpAsync(ctx, op, normalized, ct);
            foreach (var rec in step is null ? [] : targets)
            {
                Workflows.Commit(rec, op, normalized, step!.DeepClone().AsObject());
            }

            return new JsonObject { ["ok"] = true, ["result"] = result };
        }
        catch (BackdeskException e)
        {
            return Failure(e.Error);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failure(BackdeskError.Of(ErrorCodes.Cancelled, "The request was cancelled."));
        }
        catch (JsonException e)
        {
            return Failure(BackdeskError.Of(ErrorCodes.InvalidArgument, e.Message));
        }
#pragma warning disable CA1031 // the contract maps every unexpected failure to internal_error
        catch (Exception e)
#pragma warning restore CA1031
        {
            return Failure(BackdeskError.Of(ErrorCodes.InternalError, e.Message, new JsonObject { ["type"] = e.GetType().Name }));
        }
    }

    /// <summary>Validates and runs one operation; workflow replay calls this directly so its steps are not recorded again.</summary>
    internal async Task<JsonNode> RunOpAsync(OpContext ctx, string op, JsonObject args, CancellationToken ct)
    {
        var def = Operations.Get(op) ?? throw new BackdeskException(ErrorCodes.InvalidArgument, $"Unknown operation '{op}'.");
        SchemaValidator.Validate(def.Schema, args);
        return await def.Handler(ctx, args, ct);
    }

    /// <summary>
    /// When the session is recording or keeps history, describes the step before it runs. A step that cannot be described
    /// is kept as an "unrecorded" step, so a workflow saved across it fails there instead of silently skipping it.
    /// </summary>
    private async Task<(List<WorkflowRecording> Targets, JsonObject? Step)> DescribeForRecordingAsync(string op, JsonObject args, CancellationToken ct)
    {
        if (!Workflows.Recordable.Contains(op) || Json.Str(args, "sessionId") is not { } id || !Sessions.TryGetValue(id, out var s))
        {
            return ([], null);
        }

        List<WorkflowRecording> targets = [.. new[] { s.Recording, s.History }.OfType<WorkflowRecording>()];
        if (targets.Count == 0)
        {
            return ([], null);
        }

        try
        {
            return (targets, await Workflows.DescribeAsync(this, s, op, args, ct));
        }
#pragma warning disable CA1031 // recording must never stop the action itself
        catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
        {
            // the action itself still runs and reports its own error
            if (s.Recording is { } rec)
            {
                lock (rec.Warnings)
                {
                    rec.Warnings.Add($"{op} after step {rec.LastStep} could not be recorded: {e.Message}");
                }
            }

            return (targets, new JsonObject { ["op"] = Workflows.Unrecorded, ["original"] = op, ["reason"] = e.Message });
        }
    }

    public static JsonObject Failure(BackdeskError error) => new() { ["ok"] = false, ["error"] = error.ToJson() };

    /// <summary>A client connection dropped: release its leases (ReleaseAll first).</summary>
    public Task ConnectionClosedAsync(string connectionId) => Leases.ReleaseConnectionAsync(connectionId);

    /// <summary>Expires idle leases and old observations. The daemon calls this on a timer.</summary>
    public async Task SweepAsync()
    {
        await Leases.SweepAsync();
        Observations.Prune();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in Sessions.Keys.ToList())
        {
            await StopSessionAsync(id);
        }
    }

    internal SessionRecord GetSession(JsonObject args)
    {
        var id = Json.RequireStr(args, "sessionId");
        return Sessions.TryGetValue(id, out var s) ? s : throw new BackdeskException(ErrorCodes.SessionNotFound, $"No session {id} on this machine.");
    }

    internal async Task<SessionInfo> InfoAsync(SessionRecord s, CancellationToken ct)
    {
        var windows = s.State == SessionStates.Stopped ? [] : await Backend.Sessions.ListWindowsAsync(s.Handle, ct);
        var takeover = s.Takeover is { } t ? new JsonObject { ["guardPid"] = t.GuardPid, ["dryRun"] = t.DryRun } : null;
        return new SessionInfo(Options.MachineId, s.Id, s.Handle.Mode ?? Backend.Sessions.Name, s.Handle.DesktopName, s.State,
            Leases.Current(s.Id)?.AgentId, windows.Count, s.CreatedAt)
        {
            Reason = s.Reason,
            ActiveWindow = windows.FirstOrDefault(),
            LastReceipt = s.LastReceipt?.DeepClone().AsObject(),
            Recent = RecentCopy(s),
            Takeover = takeover,
            LastTakeoverEnd = s.LastTakeoverEnd,
        };
    }

    private static JsonArray RecentCopy(SessionRecord s)
    {
        lock (s.Recent)
        {
            return [.. s.Recent.Select(r => (JsonNode)r.DeepClone())];
        }
    }

    internal async Task StopSessionAsync(string id)
    {
        if (!Sessions.TryRemove(id, out var s))
        {
            return;
        }

        s.Interrupt();
        await EndTakeoverAsync(s);
        s.HandoffAnswer?.TrySetResult("session_stopped");
        await Leases.DropSessionAsync(id);
        s.State = SessionStates.Stopped;
        await Backend.Sessions.StopAsync(s.Handle);
    }

    /// <summary>Asks the guard to return the human and waits (bounded) until the state is restored.</summary>
    internal async Task EndTakeoverAsync(SessionRecord s)
    {
        if (s.Takeover is null || Backend.Human is null)
        {
            return;
        }

        await Backend.Human.EndTakeoverAsync(s.Handle);
        try
        {
            await (s.TakeoverWatch ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException)
        {
            throw new BackdeskException(ErrorCodes.InternalError, "The takeover guard did not end within 15 s.");
        }
    }

    private async Task ReleaseAllAsync(string sessionId)
    {
        if (Sessions.TryGetValue(sessionId, out var s))
        {
            await Backend.Input.ReleaseAllAsync(s.Handle);
        }
    }
}
