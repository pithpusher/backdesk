using System.Collections.Concurrent;
using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>
/// Runs one blocking call (capture, UI Automation) on a fresh thread (joined to the session desktop for capture) and abandons it on timeout.
/// A target that hangs inside PrintWindow then blocks only that thread, never the session thread or later calls.
/// </summary>
internal sealed class HelperThreads(IntPtr desktop)
{
    // key -> stuck thread; a second call for the same key fails fast instead of piling up threads behind a hung target
    private readonly ConcurrentDictionary<string, Thread> _stuck = new();

    public int Abandoned => _stuck.Count;

    /// <summary>
    /// joinDesktop false: UI Automation, which works across desktops and must not leave its internal COM windows and threads on
    /// the session desktop (they would keep the desktop and its heap alive after the session stops).
    /// </summary>
    public Task<T> RunAsync<T>(string key, Func<T> work, int timeoutMs, string timeoutCode, CancellationToken ct, bool joinDesktop = true)
    {
        if (_stuck.TryGetValue(key, out var old))
        {
            if (old.IsAlive)
            {
                throw new BackdeskException(timeoutCode, $"An earlier call for {key} is still blocked (the target is not responding).");
            }

            _stuck.TryRemove(key, out _);
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                if (joinDesktop && !Native.SetThreadDesktop(desktop))
                {
                    throw new BackdeskException(ErrorCodes.InternalError, "SetThreadDesktop failed for a helper thread.");
                }

                Native.SetThreadDpiAwarenessContext(Native.DpiAwarenessPerMonitorV2);
                tcs.TrySetResult(work());
            }
#pragma warning disable CA1031 // surfaced to the awaiting caller
            catch (Exception e)
#pragma warning restore CA1031
            {
                tcs.TrySetException(e);
            }
        })
        { IsBackground = true, Name = "backdesk helper " + key };
        thread.Start();
        return Await(key, thread, tcs.Task, timeoutMs, timeoutCode, ct);
    }

    private async Task<T> Await<T>(string key, Thread thread, Task<T> task, int timeoutMs, string timeoutCode, CancellationToken ct)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
        }
        catch (TimeoutException)
        {
            _stuck[key] = thread; // abandoned: it ends when the target answers or its process dies
            throw new BackdeskException(timeoutCode, $"{key} did not finish within {timeoutMs} ms (the target may be hung); the session stays usable.");
        }
    }
}
