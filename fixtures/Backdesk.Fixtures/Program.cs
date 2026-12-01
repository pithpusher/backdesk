namespace Backdesk.Fixtures;

/// <summary>
/// Test fixture. Usage: backdesk-fixture &lt;form|canvas|sentinel|black|hang&gt; --state &lt;file&gt; [--out &lt;file&gt;]
/// [--dpi pmv2|system|unaware]. Every mode writes its observable state as JSON to --state.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var mode = args.Length > 0 ? args[0] : "";
        var state = new StateWriter(Arg(args, "--state"), mode);
        var dpi = Arg(args, "--dpi") ?? "pmv2";
        Application.SetHighDpiMode(dpi switch { "system" => HighDpiMode.SystemAware, "unaware" => HighDpiMode.DpiUnaware, _ => HighDpiMode.PerMonitorV2 });
        state.Set("dpiMode", dpi);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Form? form = mode switch
        {
            "form" => new FixtureForm(state, Arg(args, "--out")),
            "canvas" => new CanvasForm(state),
            "sentinel" => new SentinelForm(state),
            "black" => new BlackForm(state),
            "hang" => new HangForm(state),
            _ => null,
        };
        if (form is null)
        {
            Console.Error.WriteLine("usage: backdesk-fixture <form|canvas|sentinel|black|hang> --state <file> [--out <file>] [--dpi pmv2|system|unaware]");
            return 2;
        }

        if (mode != "sentinel")
        {
            Application.AddMessageFilter(new InputRecorder(state, mode == "canvas"));
        }

        form.Shown += (_, _) => state.Set("ready", true);
        Application.Run(form);
        return 0;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
