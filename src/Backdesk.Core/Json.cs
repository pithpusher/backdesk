using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Backdesk.Core;

/// <summary>One serializer configuration for results, logs and the wire.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static readonly JsonSerializerOptions Line = new(Options) { WriteIndented = false };

    public static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };

    public static JsonNode? ToNode<T>(T value) => JsonSerializer.SerializeToNode(value, Options);

    public static JsonObject ToObject<T>(T value) => (JsonObject)JsonSerializer.SerializeToNode(value, Options)!;

    public static string Compact(JsonNode node) => node.ToJsonString(Line);

    public static string? Str(JsonObject args, string name) => args[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    public static long? Long(JsonObject args, string name) => args[name] is JsonValue v && v.TryGetValue(out long l) ? l : null;

    public static int Int(JsonObject args, string name, int fallback) => args[name] is JsonValue v && v.TryGetValue(out int i) ? i : fallback;

    public static bool Bool(JsonObject args, string name, bool fallback = false) => args[name] is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

    public static IReadOnlyList<string> Strings(JsonObject args, string name) =>
        args[name] is JsonArray a ? [.. a.Select(n => (string?)n).OfType<string>()] : [];

    public static string RequireStr(JsonObject args, string name) =>
        Str(args, name) ?? throw new BackdeskException(ErrorCodes.InvalidArgument, $"Argument '{name}' is required.");

    public static long RequireLong(JsonObject args, string name) =>
        Long(args, name) ?? throw new BackdeskException(ErrorCodes.InvalidArgument, $"Argument '{name}' is required.");
}
