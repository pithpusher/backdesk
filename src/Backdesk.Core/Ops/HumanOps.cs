using System.Text.Json.Nodes;
using static Backdesk.Core.Schema;

namespace Backdesk.Core.Ops;

/// <summary>Handoff to a human, handback, and takeover of the session desktop.</summary>
internal static class HumanOps
{
    private const string HandedBack = "handed_back", Declined = "declined", SessionStopped = "session_stopped";
    private static readonly (string, JsonObject) SessionId = Str("sessionId", "Session id.");

    public static void Register(OperationTable t, Broker b)
    {
        t.Add(new("handoff_request",
            "Ask a human to take over (sign-in, payment, sensitive or confusing steps). The lease is released and input is refused " +
            "with human_in_control until the human hands back. With waitSeconds the call waits for the answer: handback returns " +
            "outcome handed_back, a refusal returns permission_denied, no answer in time returns approval_timeout.",
            Object([SessionId, Str("reason", "What the human should do, shown in the viewer."),
                Int("waitSeconds", "Wait this long for the human's answer (default 0: return at once).")], "sessionId", "reason"),
            (ctx, a, ct) => Request(b, ctx, a, ct)));
        t.Add(new("handback", "Human: return control to the agent (ends a takeover first).", Object([SessionId], "sessionId"),
            async (_, a, ct) =>
            {
                var s = b.GetSession(a);
                await b.EndTakeoverAsync(s);
                Answer(s, HandedBack);
                return Json.ToNode(await b.InfoAsync(s, ct))!;
            }, HumanOnly: true));
        t.Add(new("handoff_decline", "Human: refuse the pending handoff request (the agent gets permission_denied).", Object([SessionId], "sessionId"),
            async (_, a, ct) =>
            {
                var s = b.GetSession(a);
                if (s.State != SessionStates.AwaitingHuman)
                {
                    throw new BackdeskException(ErrorCodes.InvalidArgument, $"Session {s.Id} has no pending handoff request.");
                }

                Answer(s, Declined);
                return Json.ToNode(await b.InfoAsync(s, ct))!;
            }, HumanOnly: true));
        t.Add(new("takeover",
            "Human: show the session desktop on this screen with a guard bar (return button, Ctrl+Alt+Backspace, timeout). Agent input " +
            "is refused with human_in_control until it ends.",
            Object([SessionId, Int("timeoutSeconds", "Return automatically after this long (default 120)."),
                Bool("dryRun", "Run the guard without switching desktops (testing).")], "sessionId"),
            (_, a, ct) => Takeover(b, a, ct), HumanOnly: true));
        t.Add(new("takeover_end", "Human: end the takeover and return to the previous desktop.", Object([SessionId], "sessionId"),
            async (_, a, ct) =>
            {
                var s = b.GetSession(a);
                await b.EndTakeoverAsync(s);
                return Json.ToNode(await b.InfoAsync(s, ct))!;
            }, HumanOnly: true));
    }

    private static void Answer(SessionRecord s, string outcome)
    {
        if (s.State == SessionStates.AwaitingHuman)
        {
            s.State = SessionStates.Running;
            s.Reason = null;
        }

        s.HandoffAnswer?.TrySetResult(outcome);
        s.HandoffAnswer = null;
    }

    private static async Task<JsonNode> Request(Broker b, OpContext ctx, JsonObject a, CancellationToken ct)
    {
        var s = b.GetSession(a);
        if (s.State is not (SessionStates.Running or SessionStates.Paused))
        {
            ActionRunner.RequireRunning(s);
        }

        if (b.Leases.Current(s.Id) is { } held && held.ConnectionId != ctx.ConnectionId)
        {
            throw new BackdeskException(ErrorCodes.LeaseHeldByOther, $"Session {s.Id} is leased by agent {held.AgentId}.");
        }

        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.HandoffAnswer?.TrySetResult(Declined);
        s.HandoffAnswer = answer;
        s.State = SessionStates.AwaitingHuman;
        s.Reason = Json.RequireStr(a, "reason");
        s.Interrupt();
        await b.Leases.EndSessionLeaseAsync(s.Id, "handoff");
        var wait = Json.Int(a, "waitSeconds", 0);
        if (wait <= 0)
        {
            return Json.ToNode(await b.InfoAsync(s, ct))!;
        }

        string outcome;
        try
        {
            outcome = await answer.Task.WaitAsync(TimeSpan.FromSeconds(Math.Min(wait, 3600)), ct);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            if (s.HandoffAnswer == answer)
            {
                Answer(s, "withdrawn"); // nobody answered: the request is withdrawn, the session runs again
            }

            if (e is OperationCanceledException)
            {
                throw;
            }

            throw new BackdeskException(ErrorCodes.ApprovalTimeout, $"No human answered the handoff request within {wait} s; it was withdrawn.");
        }

        switch (outcome)
        {
            case Declined:
                throw new BackdeskException(ErrorCodes.PermissionDenied, "The human declined the handoff request.");
            case SessionStopped:
                throw new BackdeskException(ErrorCodes.SessionNotFound, $"Session {s.Id} was stopped.");
        }

        var info = Json.ToObject(await b.InfoAsync(s, ct));
        info["outcome"] = outcome;
        return info;
    }

    private static async Task<JsonNode> Takeover(Broker b, JsonObject a, CancellationToken ct)
    {
        var s = b.GetSession(a);
        var human = b.Backend.Human ?? throw new BackdeskException(ErrorCodes.Unsupported, "This backend cannot hand its desktop to a human.");
        if (s.Takeover is not null || s.State == SessionStates.HumanControl)
        {
            throw new BackdeskException(ErrorCodes.HumanInControl, $"A human already has control of session {s.Id}.");
        }

        var before = s.State;
        s.State = SessionStates.HumanControl;
        s.Interrupt();
        await b.Backend.Input.ReleaseAllAsync(s.Handle);
        TakeoverRun run;
        try
        {
            run = await human.BeginTakeoverAsync(s.Handle, Math.Clamp(Json.Int(a, "timeoutSeconds", 120), 5, 3600), Json.Bool(a, "dryRun"), ct);
        }
        catch
        {
            s.State = before;
            throw;
        }

        s.Takeover = run;
        s.TakeoverWatch = Watch(s, run, before);
        return Json.ToNode(await b.InfoAsync(s, ct))!;
    }

    private static async Task Watch(SessionRecord s, TakeoverRun run, string before)
    {
        string reason;
        try
        {
            reason = await run.Ended;
        }
#pragma warning disable CA1031 // any guard failure still has to restore the state
        catch (Exception e)
#pragma warning restore CA1031
        {
            reason = "error: " + e.Message;
        }

        if (s.Takeover == run)
        {
            s.Takeover = null;
            s.LastTakeoverEnd = reason;
            if (s.State == SessionStates.HumanControl)
            {
                s.State = before;
            }
        }
    }
}
