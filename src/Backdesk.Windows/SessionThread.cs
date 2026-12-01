using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Backdesk.Core;

namespace Backdesk.Windows;

/// <summary>
/// The one thread that touches a session's desktop. Its first call is SetThreadDesktop; every capture,
/// enumeration and input call for the session runs here, in order.
/// </summary>
internal sealed class SessionThread : IDisposable
{
    private readonly BlockingCollection<Action> _queue = [];
    private readonly Thread _thread;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SessionThread(IntPtr desktop, string name)
    {
        _thread = new Thread(() => Loop(desktop)) { IsBackground = true, Name = "backdesk " + name };
        _thread.Start();
        _started.Task.GetAwaiter().GetResult();
    }

    public uint ThreadId { get; private set; }

    public Task<T> RunAsync<T>(Func<T> work, CancellationToken ct, int timeoutMs = 15000, string timeoutCode = ErrorCodes.InternalError)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(ct);
                    return;
                }

                try
                {
                    tcs.TrySetResult(work());
                }
#pragma warning disable CA1031 // surfaced to the awaiting caller
                catch (Exception e)
#pragma warning restore CA1031
                {
                    tcs.TrySetException(e);
                }
            }, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            throw new BackdeskException(ErrorCodes.SessionNotFound, "The session is stopping.");
        }

        return Await(tcs.Task, ct, timeoutMs, timeoutCode);
    }

    private static async Task<T> Await<T>(Task<T> task, CancellationToken ct, int timeoutMs, string timeoutCode)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
        }
        catch (TimeoutException)
        {
            throw new BackdeskException(timeoutCode, $"The session thread did not answer within {timeoutMs} ms (a target app may be hung).");
        }
    }

    public Task RunAsync(Action work, CancellationToken ct, int timeoutMs = 15000) =>
        RunAsync(() =>
        {
            work();
            return true;
        }, ct, timeoutMs);

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(5000);
        _queue.Dispose();
    }

    private void Loop(IntPtr desktop)
    {
        if (!Native.SetThreadDesktop(desktop))
        {
            _started.SetException(new BackdeskException(ErrorCodes.InternalError, $"SetThreadDesktop failed ({Marshal.GetLastPInvokeError()})."));
            return;
        }

        Native.SetThreadDpiAwarenessContext(Native.DpiAwarenessPerMonitorV2);
        Native.PeekMessageW(out _, IntPtr.Zero, 0, 0, 0); // creates this thread's message queue (needed by AttachThreadInput)
        ThreadId = Native.GetCurrentThreadId();
        _started.SetResult();
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            work();
            while (Native.PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1))
            {
                Native.DispatchMessageW(ref msg);
            }
        }
    }
}
