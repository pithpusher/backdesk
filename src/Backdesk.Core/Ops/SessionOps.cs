using System.Text.Json.Nodes;
using static Backdesk.Core.Schema;

namespace Backdesk.Core.Ops;

/// <summary>Session, lease, launch, list, doctor and recovery operations.</summary>
internal static class SessionOps
{
    private static readonly (string, JsonObject) SessionId = Str("sessionId", "Session id.");

    public static void Register(OperationTable t, Broker b, ActionRunner run)
    {
        t.Add(new("doctor", "Check whether this machine supports the backend. Sends no host input.", Object([]),
            async (_, _, ct) => await Doctor(b, ct)));
        t.Add(new("session_start", "Start an isolated session. Everything not listed in the spec is denied.", Object(
            [
                Arr("allowedApps", "Executables app_launch may start: fully qualified paths only (C:\\...\\app.exe); bare names and relative paths are rejected.", "string"),
                Arr("readableFolders", "Folders whose paths wait_for file_exists may check.", "string"),
                Arr("writableFolders", "Treated like readableFolders by wait_for file_exists, and nothing else. Not enforced: it does not restrict " +
                    "what launched apps can read or write (they run with the user's file access).", "string"),
                Bool("saveCaptures", "Persist observation PNGs under the data dir (default false)."),
                Bool("logText", "Show typed text in receipts and full app_launch paths in the journal (default false: text length and file name only)."),
                Int("idleSeconds", "Lease idle release (default 15)."),
                Int("ttlSeconds", "Lease hard ttl (default 300)."),
                Int("observationTtlSeconds", "Observation lifetime (default 30)."),
                Int("settleMs", "Delay before the after-frame of a receipt (default 150)."),
                Schema.Enum("accessibility", "Control tree provider: auto (UI Automation when it works, else Win32) or win32.", "auto", "win32"),
                Schema.Enum("desktop", "Where apps run: visible (default: on your desktop, outlined in green, driven without your mouse or keyboard) " +
                    "or hidden (a separate desktop you never see).", "visible", "hidden"),
                Bool("history", "Keep the last 200 actions in memory for workflow_history and workflow_save (default true). " +
                    "Each action then reads the window's control tree first."),
            ]),
            async (_, a, ct) => Json.ToNode(await Start(b, a, ct))!));
        t.Add(new("session_list", "List sessions on this machine.", Object([]), async (_, _, ct) =>
        {
            var infos = new JsonArray();
            foreach (var s in b.Sessions.Values)
            {
                infos.Add(Json.ToNode(await b.InfoAsync(s, ct)));
            }

            return new JsonObject { ["sessions"] = infos };
        }));
        t.Add(new("session_inspect", "Session state, lease holder and windows.", Object([SessionId], "sessionId"),
            async (_, a, ct) => Json.ToNode(await b.InfoAsync(b.GetSession(a), ct))!));
        t.Add(new("session_stop", "Stop a session: release input, kill its processes, close its desktop.", Object([SessionId], "sessionId"),
            async (_, a, _) =>
            {
                var s = b.GetSession(a);
                await b.StopSessionAsync(s.Id);
                return new JsonObject { ["sessionId"] = s.Id, ["state"] = SessionStates.Stopped };
            }));
        RegisterPauseResume(t, b);
        RegisterLeaseAndApps(t, b, run);
    }

    private static void RegisterPauseResume(OperationTable t, Broker b)
    {
        t.Add(new("session_pause", "Pause input on a session (held input is released).", Object([SessionId], "sessionId"),
            async (_, a, ct) =>
            {
                var s = b.GetSession(a);
                RequireRunningOrPaused(s);
                s.State = SessionStates.Paused;
                s.Interrupt();
                await b.Backend.Input.ReleaseAllAsync(s.Handle);
                return Json.ToNode(await b.InfoAsync(s, ct))!;
            }));
        t.Add(new("session_resume", "Resume a paused session.", Object([SessionId], "sessionId"),
            async (_, a, ct) =>
            {
                var s = b.GetSession(a);
                RequireRunningOrPaused(s);
                s.State = SessionStates.Running;
                return Json.ToNode(await b.InfoAsync(s, ct))!;
            }));
    }

    private static void RequireRunningOrPaused(SessionRecord s)
    {
        if (s.State != SessionStates.Paused)
        {
            ActionRunner.RequireRunning(s);
        }
    }

    private static void RegisterLeaseAndApps(OperationTable t, Broker b, ActionRunner run)
    {
        t.Add(new("lease_acquire", "Take the session's input lease for this connection.",
            Object([SessionId, Str("agentId", "Who holds the lease.")], "sessionId"),
            async (ctx, a, _) =>
            {
                var s = b.GetSession(a);
                ActionRunner.RequireRunning(s);
                var lease = await b.Leases.AcquireAsync(s.Id, Json.Str(a, "agentId") ?? "agent", ctx.ConnectionId, s.Spec.IdleSeconds, s.Spec.TtlSeconds);
                return Json.ToNode(lease)!;
            }));
        t.Add(new("lease_release", "Release the lease (held input is released first).",
            Object([SessionId, Str("leaseId", "Lease id.")], "sessionId", "leaseId"),
            async (ctx, a, _) =>
            {
                var s = b.GetSession(a);
                await b.Leases.ReleaseAsync(s.Id, Json.RequireStr(a, "leaseId"), ctx.ConnectionId);
                return new JsonObject { ["released"] = true };
            }));
        t.Add(new("app_launch", "Start an allowlisted executable inside the session. Returns {pid, path, window, windowPid}: window is the first new " +
            "window of the started process, else of any session process (a launcher may start the real app), and windowPid is its owner.", Object(
            [
                SessionId, Str("leaseId", "Lease id."), Str("path", "Fully qualified executable path (must match an allowedApps entry)."), Arr("args", "Arguments.", "string"),
                Str("cwd", "Working directory."), Int("waitForWindowMs", "Wait for a first window (default 10000, 0 = no wait)."),
            ], "sessionId", "leaseId", "path"),
            (ctx, a, ct) => Launch(b, ctx, a, ct)));
        t.Add(new("window_list", "List session windows (owned windows, dialogs, menus included); with hwnd and tree=true, the control tree.",
            Object([SessionId, Int("hwnd", "Window for the control tree."), Bool("tree", "Return the control tree of hwnd.")], "sessionId"),
            async (_, a, ct) =>
            {
                var s = b.GetSession(a);
                var windows = await b.Backend.Sessions.ListWindowsAsync(s.Handle, ct);
                var result = new JsonObject { ["windows"] = Json.ToNode(windows) };
                if (Json.Bool(a, "tree") && Json.Long(a, "hwnd") is { } hwnd)
                {
                    await run.RequireWindowAsync(s, hwnd, ct);
                    var tree = await b.Backend.Accessibility.GetTreeAsync(s.Handle, hwnd, ct);
                    result["tree"] = Json.ToNode(tree.Nodes);
                    result["accessibility"] = tree.Accessibility;
                    result["uia"] = b.Backend.Accessibility.UiaStatus;
                }

                return result;
            }));
        t.Add(new("recover_report", "Actions interrupted by a daemon stop (interrupted_ambiguous; never replayed).", Object([]),
            (_, _, _) => Task.FromResult<JsonNode>(new JsonObject { ["interrupted"] = Json.ToNode(b.Journal.Interrupted) })));
    }

    private static async Task<SessionInfo> Start(Broker b, JsonObject a, CancellationToken ct)
    {
        if (Json.Strings(a, "allowedApps").FirstOrDefault(p => !SpecPermissionPolicy.IsQualified(p)) is { } bad)
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, $"allowedApps entry '{bad}' is not a fully qualified path (for example C:\\Tools\\app.exe).");
        }

        var spec = new SessionSpec
        {
            AllowedApps = Json.Strings(a, "allowedApps"),
            ReadableFolders = Json.Strings(a, "readableFolders"),
            WritableFolders = Json.Strings(a, "writableFolders"),
            SaveCaptures = Json.Bool(a, "saveCaptures"),
            LogText = Json.Bool(a, "logText"),
            IdleSeconds = Math.Clamp(Json.Int(a, "idleSeconds", 15), 1, 3600),
            TtlSeconds = Math.Clamp(Json.Int(a, "ttlSeconds", 300), 1, 86400),
            ObservationTtlSeconds = Math.Clamp(Json.Int(a, "observationTtlSeconds", 30), 1, 3600),
            SettleMs = Math.Clamp(Json.Int(a, "settleMs", 150), 0, 5000),
            Accessibility = Json.Str(a, "accessibility") ?? "auto",
            Desktop = Json.Str(a, "desktop") ?? SessionSpec.VisibleDesktop,
            History = Json.Bool(a, "history", true),
        };
        var id = "s_" + Guid.NewGuid().ToString("N")[..12];
        var handle = await b.Backend.Sessions.StartAsync(id, spec, ct);
        var rec = new SessionRecord(handle, spec, b.Clock.UtcNow);
        b.Sessions[id] = rec;
        return await b.InfoAsync(rec, ct);
    }

    private static async Task<JsonNode> Launch(Broker b, OpContext ctx, JsonObject a, CancellationToken ct)
    {
        var s = b.GetSession(a);
        await b.Leases.RequireAsync(s.Id, Json.Str(a, "leaseId"), ctx.ConnectionId);
        ActionRunner.RequireRunning(s);
        var requested = Json.RequireStr(a, "path");
        if (!SpecPermissionPolicy.IsQualified(requested))
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, "path must be a fully qualified path to the executable.");
        }

        var path = Path.GetFullPath(requested); // canonical: the backend launches exactly this file, no search
        if (!s.Policy.IsAppAllowed(path))
        {
            throw new BackdeskException(ErrorCodes.AppNotAllowed, $"'{Path.GetFileName(path)}' is not in the session's allowedApps.");
        }

        var actionId = b.Journal.Intent("app_launch", s.Id, new JsonObject { ["path"] = s.Spec.LogText ? path : Path.GetFileName(path) });
        var before = (await b.Backend.Sessions.ListWindowsAsync(s.Handle, ct)).Select(w => w.Hwnd).ToHashSet();
        LaunchResult launched;
        try
        {
            launched = await b.Backend.Sessions.LaunchAppAsync(s.Handle, path, Json.Strings(a, "args"), Json.Str(a, "cwd"), ct);
        }
        catch (BackdeskException e)
        {
            b.Journal.Complete(actionId, false, e.Code);
            throw;
        }

        b.Journal.Complete(actionId, true, null);
        b.Leases.Touch(s.Id);
        var window = await WaitForWindow(b, s, launched.Pid, before, Json.Int(a, "waitForWindowMs", 10000), ct);
        return new JsonObject { ["pid"] = launched.Pid, ["path"] = launched.Path, ["window"] = Json.ToNode(window), ["windowPid"] = window?.Pid };
    }

    /// <summary>First new window of the launched process, else of any session process (a launcher may start the real app).</summary>
    private static async Task<WindowRef?> WaitForWindow(Broker b, SessionRecord s, int pid, HashSet<long> before, int timeoutMs, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            var fresh = (await b.Backend.Sessions.ListWindowsAsync(s.Handle, ct)).Where(x => !before.Contains(x.Hwnd)).ToList();
            var w = fresh.FirstOrDefault(x => x.Pid == pid) ?? fresh.FirstOrDefault();
            if (w is not null || DateTime.UtcNow >= until)
            {
                return w;
            }

            await Task.Delay(100, ct);
        }
    }

    private static async Task<JsonNode> Doctor(Broker b, CancellationToken ct)
    {
        var report = await b.Backend.Sessions.DoctorAsync(ct);
        report["machineId"] = b.Options.MachineId;
        report["dataDir"] = b.Options.DataDir;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(b.Options.DataDir));
            report["dataDirFreeBytes"] = root is null ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (IOException e)
        {
            report["dataDirFreeBytes"] = null;
            report["dataDirError"] = e.Message;
        }

        return report;
    }
}
