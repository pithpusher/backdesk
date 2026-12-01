using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backdesk.Core;

/// <summary>
/// Write-ahead journal of actions (JSONL). Intent is written before dispatch, completion after.
/// An intent without completion at open time is reported once as interrupted_ambiguous and never replayed.
/// Never stores typed text.
/// </summary>
public sealed class ActionJournal
{
    public const string FileName = "actions.jsonl";

    private readonly string _file;
    private readonly IClock _clock;
    private readonly Lock _gate = new();

    private ActionJournal(string file, IClock clock, IReadOnlyList<JsonObject> interrupted)
    {
        _file = file;
        _clock = clock;
        Interrupted = interrupted;
    }

    /// <summary>Actions found unfinished when this journal was opened.</summary>
    public IReadOnlyList<JsonObject> Interrupted { get; }

    /// <summary>Records older than this are dropped when the journal is opened.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    public static ActionJournal Open(string dir, IClock clock)
    {
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, FileName);
        var open = new Dictionary<string, JsonObject>();
        var records = ReadRecords(file).ToList();
        var cutoff = clock.UtcNow - Retention;
        var kept = records.Where(r => r["at"] is not JsonValue v || !v.TryGetValue(out DateTimeOffset at) || at >= cutoff).ToList();
        if (kept.Count < records.Count)
        {
            File.WriteAllText(file, string.Concat(kept.Select(r => Json.Compact(r) + "\n")));
        }

        foreach (var rec in records)
        {
            var id = Json.Str(rec, "actionId");
            if (id is null)
            {
                continue;
            }

            if (Json.Str(rec, "type") == "intent")
            {
                open[id] = rec;
            }
            else
            {
                open.Remove(id);
            }
        }

        var journal = new ActionJournal(file, clock, [.. open.Values.Select(ToReport)]);
        foreach (var id in open.Keys)
        {
            journal.Append(new JsonObject { ["type"] = "abandoned", ["actionId"] = id, ["code"] = ErrorCodes.InterruptedAmbiguous });
        }

        return journal;
    }

    public string Intent(string op, string sessionId, JsonObject target)
    {
        var id = "act_" + Guid.NewGuid().ToString("N")[..16];
        Append(new JsonObject { ["type"] = "intent", ["actionId"] = id, ["op"] = op, ["sessionId"] = sessionId, ["target"] = target.DeepClone() });
        return id;
    }

    public void Complete(string actionId, bool ok, string? code) =>
        Append(new JsonObject { ["type"] = "done", ["actionId"] = actionId, ["ok"] = ok, ["code"] = code });

    private void Append(JsonObject rec)
    {
        rec["at"] = _clock.UtcNow;
        var line = Json.Compact(rec) + "\n";
        lock (_gate)
        {
            File.AppendAllText(_file, line);
        }
    }

    private static JsonObject ToReport(JsonObject intent) => new()
    {
        ["actionId"] = intent["actionId"]?.DeepClone(),
        ["op"] = intent["op"]?.DeepClone(),
        ["sessionId"] = intent["sessionId"]?.DeepClone(),
        ["target"] = intent["target"]?.DeepClone(),
        ["startedAt"] = intent["at"]?.DeepClone(),
        ["code"] = ErrorCodes.InterruptedAmbiguous,
        ["replayed"] = false,
        ["message"] = "The daemon stopped after this action was dispatched or about to be; its effect is unknown. It was not replayed.",
    };

    private static IEnumerable<JsonObject> ReadRecords(string file)
    {
        if (!File.Exists(file))
        {
            yield break;
        }

        foreach (var line in File.ReadLines(file))
        {
            JsonObject? rec = null;
            try
            {
                rec = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
            }

            if (rec is not null)
            {
                yield return rec;
            }
        }
    }
}
