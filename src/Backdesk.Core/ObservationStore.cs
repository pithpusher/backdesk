using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Backdesk.Core;

/// <summary>Keeps observations for a short time so actions can be checked against what the agent saw.</summary>
public sealed class ObservationStore(IClock clock)
{
    private static readonly TimeSpan Forget = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, (Observation Obs, DateTimeOffset Expires)> _items = new();

    public Observation Add(string sessionId, WindowRef? window, PixelRect bounds, int dpi, string space, string frameHash, PixelRect frame, int ttlSeconds,
        IReadOnlyList<WindowRef>? desktopWindows = null)
    {
        var now = clock.UtcNow;
        var obs = new Observation("obs_" + Guid.NewGuid().ToString("N")[..16], sessionId, window, now, bounds, dpi, space, frameHash, frame)
        {
            DesktopWindows = desktopWindows,
        };
        _items[obs.ObservationId] = (obs, now.AddSeconds(ttlSeconds));
        return obs;
    }

    public Observation Get(string observationId, string sessionId)
    {
        if (!_items.TryGetValue(observationId, out var item))
        {
            throw new BackdeskException(ErrorCodes.InvalidArgument, $"Unknown observation {observationId}.");
        }

        if (item.Obs.SessionId != sessionId)
        {
            throw new BackdeskException(ErrorCodes.TargetNotInSession, $"Observation {observationId} belongs to another session.");
        }

        if (clock.UtcNow >= item.Expires)
        {
            throw new BackdeskException(ErrorCodes.ObservationExpired, $"Observation {observationId} expired. Observe again.");
        }

        return item.Obs;
    }

    public void Prune()
    {
        var cutoff = clock.UtcNow - Forget;
        foreach (var (id, item) in _items)
        {
            if (item.Expires < cutoff)
            {
                _items.TryRemove(id, out _);
            }
        }
    }

    /// <summary>Rejects the observation when its window moved, resized, changed DPI or is gone.</summary>
    public static void CheckFresh(Observation obs, WindowRef? current)
    {
        if (obs.Window is null)
        {
            return;
        }

        string? why = current is null ? "window_gone"
            : current.Hwnd != obs.Window.Hwnd ? "handle_changed"
            : current.Bounds != obs.Bounds ? "bounds_changed"
            : current.Dpi != obs.Dpi ? "dpi_changed"
            : null;
        if (why is not null)
        {
            throw new BackdeskException(ErrorCodes.StaleObservation, $"Observation {obs.ObservationId} is stale ({why}). Observe again.", new JsonObject
            {
                ["reason"] = why,
                ["observedBounds"] = Json.ToNode(obs.Bounds),
                ["currentBounds"] = current is null ? null : Json.ToNode(current.Bounds),
            });
        }
    }

    /// <summary>desktop-px: rejects the observation when any visible session window appeared, closed, moved, resized or changed z-order.</summary>
    public static void CheckFreshDesktop(Observation obs, IReadOnlyList<WindowRef> current)
    {
        static IEnumerable<(long, PixelRect)> Layout(IEnumerable<WindowRef> w) => w.Select(x => (x.Hwnd, x.Bounds));
        if (obs.DesktopWindows is { } seen && !Layout(seen).SequenceEqual(Layout(current)))
        {
            throw new BackdeskException(ErrorCodes.StaleObservation, $"Observation {obs.ObservationId} is stale (windows_changed). Observe again.", new JsonObject
            {
                ["reason"] = "windows_changed",
                ["observedWindows"] = seen.Count,
                ["currentWindows"] = current.Count,
            });
        }
    }

    /// <summary>Maps frame coordinates to the observation's coordinate space; rejects points outside the frame.</summary>
    public static (int X, int Y) ToWindowPoint(Observation obs, int x, int y)
    {
        var f = obs.Frame;
        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height)
        {
            throw new BackdeskException(ErrorCodes.OutsideAuthorizedSurface, $"Point ({x},{y}) is outside the observed frame {f.Width}x{f.Height}.",
                new JsonObject { ["x"] = x, ["y"] = y, ["frame"] = Json.ToNode(f) });
        }

        return (f.X + x, f.Y + y);
    }
}
