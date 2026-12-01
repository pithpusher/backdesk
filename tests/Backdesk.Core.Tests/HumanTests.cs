using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Core.Tests;

/// <summary>Handoff, handback, takeover and the approval outcomes (permission_denied vs approval_timeout).</summary>
public sealed class HumanTests : IAsyncDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeClock _clock = new();
    private readonly FakeBackend _backend = new();
    private readonly Broker _broker;

    public HumanTests() => _broker = new Broker(_backend.AsSet(), new BrokerOptions(_dir.Path, "machine-1"), _clock);

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync();
        _dir.Dispose();
    }

    private Task<JsonObject> Call(string op, JsonObject args, string conn = "c1") => _broker.HandleAsync(conn, op, args, CancellationToken.None);

    private async Task<JsonNode> Ok(string op, JsonObject args, string conn = "c1")
    {
        var r = await Call(op, args, conn);
        Assert.True((bool?)r["ok"], r.ToJsonString());
        return r["result"]!;
    }

    private async Task<JsonObject> Fail(string code, string op, JsonObject args, string conn = "c1")
    {
        var r = await Call(op, args, conn);
        Assert.False((bool?)r["ok"], r.ToJsonString());
        Assert.Equal(code, (string?)r["error"]!["code"]);
        return r["error"]!.AsObject();
    }

    private async Task<(string Session, string Lease)> Start()
    {
        var s = (string)(await Ok("session_start", []))["sessionId"]!;
        _backend.AddWindow(s, 11, "Main");
        var l = (string)(await Ok("lease_acquire", new JsonObject { ["sessionId"] = s, ["agentId"] = "agent-a" }))["leaseId"]!;
        return (s, l);
    }

    private static JsonObject Click(string s, string lease) => new() { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["x"] = 1, ["y"] = 1 };

    private async Task<string> State(string s) => (string)(await Ok("session_inspect", new JsonObject { ["sessionId"] = s }))["state"]!;

    [Fact]
    public async Task Handoff_blocks_input_until_handback()
    {
        var (s, lease) = await Start();
        var r = await Ok("handoff_request", new JsonObject { ["sessionId"] = s, ["reason"] = "sign-in needed" });
        Assert.Equal(SessionStates.AwaitingHuman, (string?)r["state"]);
        Assert.Contains("releaseAll:" + s, _backend.Calls);
        var info = await Ok("session_inspect", new JsonObject { ["sessionId"] = s });
        Assert.Equal("sign-in needed", (string?)info["reason"]);
        Assert.Null(info["leaseHolder"]);
        await Fail(ErrorCodes.HumanInControl, "click", Click(s, lease));
        await Fail(ErrorCodes.HumanInControl, "lease_acquire", new JsonObject { ["sessionId"] = s });
        await Fail(ErrorCodes.HumanInControl, "session_resume", new JsonObject { ["sessionId"] = s });

        await Ok("handback", new JsonObject { ["sessionId"] = s });
        Assert.Equal(SessionStates.Running, await State(s));
        var lease2 = (string)(await Ok("lease_acquire", new JsonObject { ["sessionId"] = s }))["leaseId"]!;
        await Ok("click", Click(s, lease2));
    }

    [Fact]
    public async Task Handoff_from_other_connection_is_refused_while_leased()
    {
        var (s, _) = await Start();
        await Fail(ErrorCodes.LeaseHeldByOther, "handoff_request", new JsonObject { ["sessionId"] = s, ["reason"] = "x" }, "c2");
        Assert.Equal(SessionStates.Running, await State(s));
    }

    [Fact]
    public async Task Waiting_handoff_returns_on_handback()
    {
        var (s, _) = await Start();
        var pending = Call("handoff_request", new JsonObject { ["sessionId"] = s, ["reason"] = "captcha", ["waitSeconds"] = 30 });
        await WaitForState(s, SessionStates.AwaitingHuman);
        Assert.False(pending.IsCompleted);
        await Ok("handback", new JsonObject { ["sessionId"] = s }, "viewer");
        var r = await pending;
        Assert.True((bool?)r["ok"], r.ToJsonString());
        Assert.Equal("handed_back", (string?)r["result"]!["outcome"]);
        Assert.Equal(SessionStates.Running, await State(s));
    }

    [Fact]
    public async Task Declined_handoff_is_permission_denied_and_unanswered_is_approval_timeout()
    {
        var (s, _) = await Start();
        var pending = Call("handoff_request", new JsonObject { ["sessionId"] = s, ["reason"] = "pay", ["waitSeconds"] = 30 });
        await WaitForState(s, SessionStates.AwaitingHuman);
        await Ok("handoff_decline", new JsonObject { ["sessionId"] = s }, "viewer");
        var denied = await pending;
        Assert.Equal(ErrorCodes.PermissionDenied, (string?)denied["error"]!["code"]);
        Assert.Equal(SessionStates.Running, await State(s));

        var timedOut = await Call("handoff_request", new JsonObject { ["sessionId"] = s, ["reason"] = "pay", ["waitSeconds"] = 1 });
        Assert.Equal(ErrorCodes.ApprovalTimeout, (string?)timedOut["error"]!["code"]);
        Assert.True((bool?)timedOut["error"]!["retryable"]);
        Assert.Equal(SessionStates.Running, await State(s));
        await Fail(ErrorCodes.InvalidArgument, "handoff_decline", new JsonObject { ["sessionId"] = s });
    }

    [Fact]
    public async Task Takeover_sets_human_control_and_restores_previous_state()
    {
        var (s, lease) = await Start();
        var r = await Ok("takeover", new JsonObject { ["sessionId"] = s, ["timeoutSeconds"] = 30, ["dryRun"] = true });
        Assert.Equal(SessionStates.HumanControl, (string?)r["state"]);
        Assert.Equal(4242, (int?)r["takeover"]!["guardPid"]);
        Assert.True((bool?)r["takeover"]!["dryRun"]);
        Assert.Contains("takeover:" + s + ":30:True", _backend.Calls);
        await Fail(ErrorCodes.HumanInControl, "click", Click(s, lease));
        await Fail(ErrorCodes.HumanInControl, "takeover", new JsonObject { ["sessionId"] = s });

        await Ok("takeover_end", new JsonObject { ["sessionId"] = s });
        Assert.Equal(SessionStates.Running, await State(s));
        await Ok("click", Click(s, lease));

        await Ok("handoff_request", new JsonObject { ["sessionId"] = s, ["reason"] = "sign in" });
        await Ok("takeover", new JsonObject { ["sessionId"] = s });
        _backend.TakeoverEnded!.TrySetResult("hotkey"); // the guard returned by itself
        await WaitForState(s, SessionStates.AwaitingHuman);
        var info = await Ok("session_inspect", new JsonObject { ["sessionId"] = s });
        Assert.Equal("hotkey", (string?)info["lastTakeoverEnd"]);
        Assert.Null(info["takeover"]);
    }

    [Fact]
    public async Task Takeover_interrupts_a_running_drag()
    {
        var (s, lease) = await Start();
        var drag = Call("drag", new JsonObject
        {
            ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["x1"] = 0, ["y1"] = 0, ["x2"] = 100, ["y2"] = 0, ["steps"] = 100, ["stepDelayMs"] = 20,
        });
        await Task.Delay(150);
        await Ok("takeover", new JsonObject { ["sessionId"] = s, ["dryRun"] = true }, "viewer");
        var r = await drag;
        Assert.Equal(ErrorCodes.HumanInControl, (string?)r["error"]!["code"]);
        // the drag's own cancel or takeover's ReleaseAll, whichever reached the session first, released the button
        Assert.Contains(_backend.Calls, c => c == "cancel" || c.StartsWith("releaseAll:", StringComparison.Ordinal));
        Assert.False(_backend.ButtonHeld);
        await Ok("takeover_end", new JsonObject { ["sessionId"] = s }, "viewer");
    }

    [Fact]
    public async Task Session_stop_ends_takeover_first()
    {
        var (s, _) = await Start();
        await Ok("takeover", new JsonObject { ["sessionId"] = s, ["dryRun"] = true });
        await Ok("session_stop", new JsonObject { ["sessionId"] = s });
        Assert.True(_backend.Calls.IndexOf("takeover_end:" + s) < _backend.Calls.IndexOf("stop:" + s));
    }

    [Fact]
    public async Task Takeover_without_backend_support_is_unsupported()
    {
        using var dir = new TempDir();
        var fake = new FakeBackend();
        await using var broker = new Broker(fake.AsSet() with { Human = null }, new BrokerOptions(dir.Path, "m"), _clock);
        var s = (string)(await broker.HandleAsync("c", "session_start", [], CancellationToken.None))["result"]!["sessionId"]!;
        var r = await broker.HandleAsync("c", "takeover", new JsonObject { ["sessionId"] = s }, CancellationToken.None);
        Assert.Equal(ErrorCodes.Unsupported, (string?)r["error"]!["code"]);
    }

    [Fact]
    public async Task Inspect_shows_active_window_and_last_receipt()
    {
        var (s, lease) = await Start();
        await Ok("click", Click(s, lease));
        var info = await Ok("session_inspect", new JsonObject { ["sessionId"] = s });
        Assert.Equal("Main", (string?)info["activeWindow"]!["title"]);
        Assert.Equal("click", (string?)info["lastReceipt"]!["operation"]);
        Assert.Equal("agent-a", (string?)info["leaseHolder"]);
        Assert.Equal("machine-1", (string?)info["machineId"]);
    }

    [Fact]
    public async Task Set_text_receipt_has_text_diff_lengths_only()
    {
        var (s, lease) = await Start();
        var r = await Ok("set_text", new JsonObject { ["sessionId"] = s, ["leaseId"] = lease, ["hwnd"] = 11, ["nodeId"] = "n1", ["text"] = "secret" });
        var diff = (string?)r["receipt"]!["observed"]!["textDiff"];
        Assert.Equal("length 11 -> 6", diff);
        Assert.DoesNotContain("secret", r.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("fake-a11y", (string?)r["receipt"]!["accessibility"]);
    }

    [Fact]
    public async Task Observe_can_include_tree_and_skip_image()
    {
        var (s, _) = await Start();
        var r = await Ok("observe", new JsonObject { ["sessionId"] = s, ["hwnd"] = 11, ["includeImage"] = false, ["includeTree"] = true });
        Assert.Null(r["image"]);
        Assert.Equal(2, r["tree"]!.AsArray().Count);
        Assert.Equal("fake-a11y", (string?)r["accessibility"]);
    }

    [Fact]
    public void Human_only_operations_are_marked()
    {
        var human = _broker.Operations.All.Where(o => o.HumanOnly).Select(o => o.Name).Order();
        Assert.Equal(["handback", "handoff_decline", "takeover", "takeover_end"], human);
    }

    private async Task WaitForState(string s, string state)
    {
        for (var i = 0; i < 100 && await State(s) != state; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(state, await State(s));
    }
}
