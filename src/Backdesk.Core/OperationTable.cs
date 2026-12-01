using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backdesk.Core;

/// <summary>Who is calling. Leases belong to a connection.</summary>
public sealed record OpContext(string ConnectionId);

/// <summary>
/// One operation: the single source for the CLI and the MCP server. HumanOnly operations (handback, takeover, ...)
/// answer for the human and are not offered to agents as MCP tools.
/// </summary>
public sealed record OperationDef(
    string Name, string Description, JsonObject Schema, Func<OpContext, JsonObject, CancellationToken, Task<JsonNode>> Handler,
    bool HumanOnly = false);

public sealed class OperationTable
{
    private readonly Dictionary<string, OperationDef> _ops = new(StringComparer.Ordinal);

    public IEnumerable<OperationDef> All => _ops.Values;

    public void Add(OperationDef op) => _ops.Add(op.Name, op);

    public OperationDef? Get(string name) => _ops.GetValueOrDefault(name);

    public JsonArray Describe() =>
        [.. _ops.Values.Select(o => (JsonNode)new JsonObject
        {
            ["name"] = o.Name, ["description"] = o.Description, ["inputSchema"] = o.Schema.DeepClone(), ["humanOnly"] = o.HumanOnly,
        })];
}

/// <summary>Builders for the JSON-schema subset the table uses.</summary>
public static class Schema
{
    public static (string Name, JsonObject Prop) Str(string name, string description) => Prop(name, "string", description);

    public static (string Name, JsonObject Prop) Int(string name, string description) => Prop(name, "integer", description);

    public static (string Name, JsonObject Prop) Bool(string name, string description) => Prop(name, "boolean", description);

    public static (string Name, JsonObject Prop) Obj(string name, string description) => Prop(name, "object", description);

    public static (string Name, JsonObject Prop) Arr(string name, string description, string itemType)
    {
        var p = Prop(name, "array", description);
        p.Prop["items"] = new JsonObject { ["type"] = itemType };
        return p;
    }

    public static (string Name, JsonObject Prop) Enum(string name, string description, params string[] values)
    {
        var p = Prop(name, "string", description);
        p.Prop["enum"] = new JsonArray([.. values.Select(v => (JsonNode)v)]);
        return p;
    }

    /// <summary>Object schema; every operation accepts machineId.</summary>
    public static JsonObject Object(IEnumerable<(string Name, JsonObject Prop)> props, params string[] required)
    {
        var properties = new JsonObject
        {
            ["machineId"] = new JsonObject { ["type"] = "string", ["description"] = "Expected machine id; a mismatch returns wrong_machine." },
        };
        foreach (var (name, prop) in props)
        {
            properties[name] = prop.DeepClone();
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
            ["additionalProperties"] = false,
        };
    }

    private static (string Name, JsonObject Prop) Prop(string name, string type, string description) =>
        (name, new JsonObject { ["type"] = type, ["description"] = description });
}

/// <summary>Validates arguments against the subset produced by <see cref="Schema"/>.</summary>
public static class SchemaValidator
{
    public static void Validate(JsonObject schema, JsonObject args)
    {
        var props = schema["properties"]!.AsObject();
        foreach (var req in schema["required"]?.AsArray() ?? [])
        {
            if (args[(string)req!] is null)
            {
                Fail($"Argument '{req}' is required.");
            }
        }

        foreach (var (name, value) in args)
        {
            if (props[name] is not JsonObject prop)
            {
                Fail($"Unknown argument '{name}'.");
                return;
            }

            if (value is not null)
            {
                CheckValue(name, prop, value);
            }
        }
    }

    private static void CheckValue(string name, JsonObject prop, JsonNode value)
    {
        var type = (string)prop["type"]!;
        if (!IsType(value, type))
        {
            Fail($"Argument '{name}' must be {type}.");
        }

        if (prop["enum"] is JsonArray allowed && !allowed.Any(a => (string?)a == (string?)value))
        {
            Fail($"Argument '{name}' must be one of {allowed.ToJsonString()}.");
        }

        if (prop["items"] is JsonObject items && value is JsonArray arr && arr.Any(i => i is null || !IsType(i, (string)items["type"]!)))
        {
            Fail($"Items of '{name}' must be {items["type"]}.");
        }
    }

    private static bool IsType(JsonNode node, string type) => (type, node.GetValueKind()) switch
    {
        ("object", JsonValueKind.Object) or ("array", JsonValueKind.Array) or ("string", JsonValueKind.String) => true,
        ("boolean", JsonValueKind.True or JsonValueKind.False) or ("number", JsonValueKind.Number) => true,
        ("integer", JsonValueKind.Number) => long.TryParse(node.ToJsonString(), out _),
        _ => false,
    };

    private static void Fail(string message) => throw new BackdeskException(ErrorCodes.InvalidArgument, message);
}
