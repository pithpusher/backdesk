using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backdesk.Fixtures;

/// <summary>Writes the fixture's observable state as JSON (atomically) after every change.</summary>
internal sealed class StateWriter
{
    private static readonly JsonSerializerOptions Opts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string? _path;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Lock _gate = new();
    private readonly JsonObject _state;
    private readonly JsonArray _events = [];

    public StateWriter(string? path, string mode)
    {
        _path = path;
        _state = new JsonObject
        {
            ["mode"] = mode,
            ["pid"] = Environment.ProcessId,
            ["events"] = _events,
        };
    }

    public void Set(string key, JsonNode? value)
    {
        lock (_gate)
        {
            _state[key] = value;
            Flush();
        }
    }

    /// <summary>Records one event; every event names the window that received it.</summary>
    public void Event(string type, IntPtr hwnd, JsonObject? data = null)
    {
        var ctl = Control.FromHandle(hwnd);
        var e = new JsonObject
        {
            ["t"] = _clock.ElapsedMilliseconds,
            ["type"] = type,
            ["window"] = new JsonObject { ["hwnd"] = hwnd.ToInt64(), ["name"] = ctl?.Name ?? "", ["control"] = ctl?.GetType().Name ?? "" },
        };
        foreach (var (k, v) in data ?? [])
        {
            e[k] = v?.DeepClone();
        }

        lock (_gate)
        {
            _events.Add(e);
            Flush();
        }
    }

    private void Flush()
    {
        if (_path is null)
        {
            return;
        }

        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, _state.ToJsonString(Opts));
        for (var i = 0; ; i++)
        {
            try
            {
                File.Move(tmp, _path, overwrite: true);
                return;
            }
            catch (IOException) when (i < 20)
            {
                Thread.Sleep(10); // a reader has the file open
            }
            catch (UnauthorizedAccessException) when (i < 20)
            {
                Thread.Sleep(10);
            }
        }
    }
}

/// <summary>Records every mouse and key message that reaches the UI thread's message loop.</summary>
internal sealed class InputRecorder(StateWriter state, bool includeMoves) : IMessageFilter
{
    public bool PreFilterMessage(ref Message m)
    {
        var name = MessageNames.Input(m.Msg);
        if (name is null || (!includeMoves && m.Msg == 0x0200))
        {
            return false;
        }

        var data = new JsonObject { ["wParam"] = m.WParam.ToInt64(), ["lParam"] = m.LParam.ToInt64() };
        if (m.Msg is >= 0x0200 and <= 0x020E)
        {
            data["x"] = (short)(m.LParam.ToInt64() & 0xFFFF);
            data["y"] = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF);
        }

        state.Event(name, m.HWnd, data);
        return false;
    }
}

internal static class MessageNames
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x0100] = "WM_KEYDOWN", [0x0101] = "WM_KEYUP", [0x0102] = "WM_CHAR", [0x0104] = "WM_SYSKEYDOWN", [0x0105] = "WM_SYSKEYUP",
        [0x0106] = "WM_SYSCHAR", [0x0200] = "WM_MOUSEMOVE", [0x0201] = "WM_LBUTTONDOWN", [0x0202] = "WM_LBUTTONUP",
        [0x0203] = "WM_LBUTTONDBLCLK", [0x0204] = "WM_RBUTTONDOWN", [0x0205] = "WM_RBUTTONUP", [0x0207] = "WM_MBUTTONDOWN",
        [0x0208] = "WM_MBUTTONUP", [0x020A] = "WM_MOUSEWHEEL", [0x020E] = "WM_MOUSEHWHEEL",
        [0x00A0] = "WM_NCMOUSEMOVE", [0x00A1] = "WM_NCLBUTTONDOWN", [0x00A2] = "WM_NCLBUTTONUP", [0x00A4] = "WM_NCRBUTTONDOWN",
        [0x02A3] = "WM_MOUSELEAVE", [0x02A1] = "WM_MOUSEHOVER",
    };

    private static readonly Dictionary<int, string> Focus = new()
    {
        [0x0006] = "WM_ACTIVATE", [0x0007] = "WM_SETFOCUS", [0x0008] = "WM_KILLFOCUS", [0x001C] = "WM_ACTIVATEAPP",
        [0x0021] = "WM_MOUSEACTIVATE", [0x0086] = "WM_NCACTIVATE",
    };

    public static string? Input(int msg) => msg is 0x02A3 or 0x02A1 ? null : Names.GetValueOrDefault(msg);

    /// <summary>Input, hover/leave and focus/activation messages: anything the sentinel must never get.</summary>
    public static string? Any(int msg) => Names.GetValueOrDefault(msg) ?? Focus.GetValueOrDefault(msg);
}
