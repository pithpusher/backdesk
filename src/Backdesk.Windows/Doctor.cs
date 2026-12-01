using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Backdesk.Core;
using Microsoft.Win32;

namespace Backdesk.Windows;

/// <summary>Self-test of the hidden-desktop backend. Creates its own desktop and probe window; sends no host input.</summary>
internal static class Doctor
{
    public const string ProbeText = "héllo 日本 😀";

    private static readonly string[] ForbiddenImports =
        ["SendInput", "mouse_event", "keybd_event", "SetCursorPos", "SwitchDesktop", "ShowWindow", "ShowWindowAsync", "BlockInput"];

    public static JsonObject Run(uint timeoutMs)
    {
        var checks = new JsonArray();
        void Add(string name, string verdict, JsonNode? detail) =>
            checks.Add(new JsonObject { ["name"] = name, ["verdict"] = verdict, ["detail"] = detail });

        Add("os", "info", Os());
        var input = Windowing.InputDesktopName();
        Add("input_desktop", input is null ? "warn" : "pass", input ?? "unreadable (locked or secure desktop)");
        var forbidden = HostInputImports();
        Add("no_host_input_api", forbidden.Count == 0 ? "pass" : "fail", forbidden.Count == 0
            ? "backdesk imports none of " + string.Join(", ", ForbiddenImports) + $" (SwitchDesktop only in {nameof(DesktopSwitch)}, the takeover guard)"
            : "imports " + string.Join(", ", forbidden));
        foreach (var c in Probe(timeoutMs))
        {
            checks.Add(c?.DeepClone());
        }

        var verdicts = checks.Select(c => (string?)c!["verdict"]).ToList();
        var supported = verdicts.Contains("fail") ? "failed" : verdicts.Contains("warn") ? "unverified" : "verified";
        return new JsonObject { ["backend"] = "hidden-desktop", ["checks"] = checks, ["supported"] = supported };
    }

    private static JsonObject Os()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var build = int.TryParse(key?.GetValue("CurrentBuildNumber") as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : 0;
        var product = key?.GetValue("ProductName") as string ?? "Windows";
        var caption = build >= 22000 ? product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal) : product;
        return new JsonObject
        {
            ["caption"] = caption,
            ["edition"] = key?.GetValue("EditionID") as string,
            ["displayVersion"] = key?.GetValue("DisplayVersion") as string,
            ["build"] = build,
            ["ubr"] = key?.GetValue("UBR") is int ubr ? ubr : null,
            ["description"] = RuntimeInformation.OSDescription,
        };
    }

    /// <summary>
    /// Static fact, checked by reflection over the backend and the running exe: no P/Invoke can inject host input, and
    /// SwitchDesktop is declared only by <see cref="DesktopSwitch"/> (the takeover guard's single exception).
    /// </summary>
    private static List<string> HostInputImports() =>
        [.. new[] { typeof(Doctor).Assembly, Assembly.GetEntryAssembly() }.OfType<Assembly>().Distinct()
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Select(m => m.GetCustomAttribute<DllImportAttribute>() is { } d ? (Name: d.EntryPoint ?? m.Name, Type: m.DeclaringType) : default)
            .Where(x => x.Name is not null && ForbiddenImports.Contains(x.Name, StringComparer.OrdinalIgnoreCase)
                && !(x.Name == "SwitchDesktop" && x.Type == typeof(DesktopSwitch)))
            .Select(x => $"{x.Type?.FullName}.{x.Name}")];

    private static JsonArray Probe(uint timeoutMs)
    {
        var results = new JsonArray();
        var name = "backdesk_doctor_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var desk = Native.CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, Native.GenericAll, IntPtr.Zero);
        results.Add(Check("create_hidden_desktop", desk != IntPtr.Zero, desk != IntPtr.Zero ? name : $"error {Marshal.GetLastPInvokeError()}"));
        if (desk == IntPtr.Zero)
        {
            return results;
        }

        try
        {
            var t = new Thread(() => ProbeOnDesktop(desk, timeoutMs, results)) { IsBackground = true, Name = "backdesk doctor" };
            t.Start();
            if (!t.Join(20000))
            {
                results.Add(Check("probe_thread", false, "probe did not finish within 20 s"));
            }
        }
        finally
        {
            Native.CloseDesktop(desk);
        }

        return results;
    }

    private static void ProbeOnDesktop(IntPtr desk, uint timeoutMs, JsonArray results)
    {
        if (!Native.SetThreadDesktop(desk))
        {
            results.Add(Check("set_thread_desktop", false, $"error {Marshal.GetLastPInvokeError()}"));
            return;
        }

        Native.SetThreadDpiAwarenessContext(Native.DpiAwarenessPerMonitorV2);
        const uint style = 0x00CF0000 | 0x10000000 | 0x0080; // WS_OVERLAPPEDWINDOW | WS_VISIBLE | ES_AUTOHSCROLL
        var hwnd = Native.CreateWindowExW(0, "EDIT", "", style, 40, 40, 420, 140, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        results.Add(Check("probe_window", hwnd != IntPtr.Zero, hwnd != IntPtr.Zero ? "EDIT window created on the hidden desktop" : $"error {Marshal.GetLastPInvokeError()}"));
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            Pump(300);
            try
            {
                var px = Capturer.CaptureRaw(hwnd, timeoutMs);
                results.Add(Check("capture_non_black", true, px.Diagnostics.DeepClone()));
            }
            catch (BackdeskException e)
            {
                results.Add(Check("capture_non_black", false, e.Error.ToJson()));
            }

            foreach (var unit in ProbeText)
            {
                Native.PostMessageW(hwnd, 0x0102, unit, 1);
            }

            Pump(200);
            var text = Native.GetText(hwnd);
            results.Add(Check("posted_text_round_trip", text == ProbeText, new JsonObject { ["expectedLength"] = ProbeText.Length, ["gotLength"] = text?.Length, ["match"] = text == ProbeText }));
        }
        finally
        {
            Native.DestroyWindow(hwnd);
            Pump(50);
        }
    }

    private static void Pump(int ms)
    {
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            while (Native.PeekMessageW(out var m, IntPtr.Zero, 0, 0, 1))
            {
                Native.TranslateMessage(ref m);
                Native.DispatchMessageW(ref m);
            }

            Thread.Sleep(10);
        }
    }

    private static JsonObject Check(string name, bool ok, JsonNode? detail) =>
        new() { ["name"] = name, ["verdict"] = ok ? "pass" : "fail", ["detail"] = detail };
}
