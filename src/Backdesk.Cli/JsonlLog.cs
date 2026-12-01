using System.Globalization;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Cli;

/// <summary>Daemon log: one JSONL file per day; it and the guard logs (guard-*.log) are pruned to 7 days. Never holds arguments, typed text or images.</summary>
internal sealed class JsonlLog
{
    private readonly string _dir;
    private readonly Lock _gate = new();

    public JsonlLog(string dir)
    {
        _dir = dir;
        Directory.CreateDirectory(dir);
    }

    public int Prune(TimeSpan keep)
    {
        var cutoff = DateTime.UtcNow - keep;
        var removed = 0;
        foreach (var f in Directory.EnumerateFiles(_dir, "*.jsonl").Concat(Directory.EnumerateFiles(_dir, "guard-*.log")))
        {
            if (File.GetLastWriteTimeUtc(f) < cutoff)
            {
                File.Delete(f);
                removed++;
            }
        }

        return removed;
    }

    public void Write(string evt, JsonObject? fields = null)
    {
        var rec = new JsonObject { ["at"] = DateTimeOffset.UtcNow, ["event"] = evt };
        foreach (var (k, v) in fields ?? [])
        {
            rec[k] = v?.DeepClone();
        }

        var file = Path.Combine(_dir, DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
        lock (_gate)
        {
            try
            {
                File.AppendAllText(file, Json.Compact(rec) + "\n");
            }
            catch (IOException)
            {
                // logging must never break the daemon
            }
        }
    }
}
