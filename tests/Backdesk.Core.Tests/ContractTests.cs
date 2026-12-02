using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Core.Tests;

public sealed class ContractTests
{
    private static readonly string[] ExpectedOps =
    [
        "doctor", "session_start", "session_list", "session_inspect", "session_stop", "session_pause", "session_resume",
        "lease_acquire", "lease_release", "app_launch", "window_list", "observe", "click", "double_click", "type_text",
        "key", "scroll", "drag", "invoke", "set_text", "wait_for", "recover_report",
        "handoff_request", "handback", "handoff_decline", "takeover", "takeover_end",
        "workflow_record_start", "workflow_record_stop", "workflow_list", "workflow_delete", "workflow_run", "workflow_history", "workflow_save",
    ];

    private static readonly string[] SchemaTypes = ["string", "integer", "number", "boolean", "object", "array"];

    private static OperationTable Table()
    {
        using var dir = new TempDir();
        var broker = new Broker(new FakeBackend().AsSet(), new BrokerOptions(dir.Path, "m"), new FakeClock());
        return broker.Operations;
    }

    [Fact]
    public void Operation_table_has_every_op_once()
    {
        var names = Table().All.Select(o => o.Name).ToList();
        Assert.Equal(ExpectedOps.Order(), names.Order());
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Fact]
    public void Every_schema_is_a_valid_object_schema()
    {
        foreach (var op in Table().All)
        {
            Assert.False(string.IsNullOrWhiteSpace(op.Description), op.Name);
            Assert.Equal("object", (string?)op.Schema["type"]);
            var props = op.Schema["properties"]!.AsObject();
            Assert.True(props.ContainsKey("machineId"), op.Name);
            foreach (var (name, prop) in props)
            {
                Assert.Contains((string?)prop!["type"], SchemaTypes);
                Assert.False(string.IsNullOrWhiteSpace((string?)prop["description"]), op.Name + "." + name);
            }

            foreach (var req in op.Schema["required"]?.AsArray() ?? [])
            {
                Assert.True(props.ContainsKey((string)req!), op.Name + " requires unknown " + req);
            }
        }
    }

    [Fact]
    public void Validator_checks_required_types_and_enums()
    {
        var schema = Schema.Object(
            [Schema.Str("a", "a"), Schema.Int("n", "n"), Schema.Enum("e", "e", "x", "y"), Schema.Bool("b", "b"), Schema.Arr("l", "l", "string")],
            "a");
        SchemaValidator.Validate(schema, new JsonObject { ["a"] = "v", ["n"] = 3, ["e"] = "x", ["b"] = true, ["l"] = new JsonArray("q") });
        Assertions.ThrowsCode(ErrorCodes.InvalidArgument, () => SchemaValidator.Validate(schema, []));
        Assertions.ThrowsCode(ErrorCodes.InvalidArgument, () => SchemaValidator.Validate(schema, new JsonObject { ["a"] = "v", ["n"] = 1.5 }));
        Assertions.ThrowsCode(ErrorCodes.InvalidArgument, () => SchemaValidator.Validate(schema, new JsonObject { ["a"] = "v", ["e"] = "z" }));
        Assertions.ThrowsCode(ErrorCodes.InvalidArgument, () => SchemaValidator.Validate(schema, new JsonObject { ["a"] = "v", ["l"] = new JsonArray(1) }));
        Assertions.ThrowsCode(ErrorCodes.InvalidArgument, () => SchemaValidator.Validate(schema, new JsonObject { ["a"] = "v", ["zzz"] = 1 }));
    }

    [Fact]
    public void Error_contract_serializes_and_round_trips()
    {
        var e = BackdeskError.Of(ErrorCodes.CaptureBlack, "all black", new JsonObject { ["route"] = "bitblt" });
        var json = e.ToJson();
        Assert.Equal(["code", "message", "retryable", "handoffRecommended", "details"], json.Select(p => p.Key));
        Assert.True((bool?)json["handoffRecommended"]);
        var back = BackdeskError.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
        Assert.Equal(e.Code, back.Code);
        Assert.Equal(e.Message, back.Message);
        Assert.Equal("bitblt", (string?)back.Details!["route"]);
    }

    [Fact]
    public void All_required_codes_exist()
    {
        string[] required =
        [
            "session_not_found", "wrong_machine", "lease_required", "lease_held_by_other", "lease_expired", "human_in_control",
            "session_paused", "stale_observation", "observation_expired", "ambiguous_target", "target_not_in_session",
            "outside_authorized_surface", "isolation_check_failed", "background_input_unavailable", "app_not_allowed",
            "permission_denied", "approval_timeout", "capture_black", "capture_timeout", "window_gone", "window_minimized",
            "unsupported", "wait_timeout", "cancelled", "interrupted_ambiguous", "invalid_argument", "internal_error",
        ];
        Assert.All(required, c => Assert.True(ErrorCodes.IsKnown(c), c));
        Assert.False(BackdeskError.Of("made_up", "x").Retryable);
    }

    [Fact]
    public void Png_encoder_writes_valid_signature_and_analysis_detects_black()
    {
        var black = new byte[4 * 8 * 8];
        var png = Png.Encode(black, 8, 8);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        Assert.True(FrameAnalysis.Analyze(black, 8, 8).IsBlack);
        var mixed = (byte[])black.Clone();
        for (var i = 0; i < mixed.Length; i += 4)
        {
            mixed[i] = (byte)(i % 251);
            mixed[i + 1] = (byte)(i % 13 * 9);
        }

        var stats = FrameAnalysis.Analyze(mixed, 8, 8);
        Assert.False(stats.IsBlack);
        Assert.True(stats.DistinctColors > 2);
        Assert.Equal(64, FrameAnalysis.Hash(mixed).Length);
    }
}
