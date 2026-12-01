using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Cli;

/// <summary>Colors, fonts and the plain-language text the viewer shows.</summary>
internal static class ViewerTheme
{
    // forest stage, forest ink panels, moss raised fills, one electric-leaf accent
    public static readonly Color Back = Color.FromArgb(0x12, 0x23, 0x14);
    public static readonly Color Panel = Color.FromArgb(0x1B, 0x30, 0x1E);
    public static readonly Color Raised = Color.FromArgb(0x27, 0x3F, 0x2B);
    public static readonly Color Line = Color.FromArgb(0x3E, 0x5B, 0x43);
    public static readonly Color Text = Color.White;
    public static readonly Color Muted = Color.FromArgb(0xB7, 0xBD, 0xA5);
    public static readonly Color Accent = Color.FromArgb(0x68, 0xEF, 0x3F);
    public static readonly Color AccentInk = Color.FromArgb(0x27, 0x3F, 0x2B);
    public static readonly Color Green = Color.FromArgb(0x68, 0xEF, 0x3F);
    public static readonly Color Amber = Color.FromArgb(0xF2, 0xC9, 0x4C);
    public static readonly Color Orange = Color.FromArgb(0xFF, 0x9F, 0x5A);
    public static readonly Color Red = Color.FromArgb(0xFF, 0x6B, 0x5E);

    public static Font Ui(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style);

    /// <summary>Condensed heavy display face for the brand and big status lines (Bahnschrift ships with Windows 10 and 11).</summary>
    public static Font Display(float size) => new("Bahnschrift SemiBold Condensed", size);

    public static Font Mono(float size) => new("Cascadia Mono", size);

    /// <summary>Status pill text and color for a session (null info = no session).</summary>
    public static (string Label, Color Color) Status(JsonObject? info) => (string?)info?["state"] switch
    {
        null => ("Waiting for a Session", Muted),
        SessionStates.Stopped => ("Session Ended", Red),
        SessionStates.Paused => ("Paused", Amber),
        SessionStates.AwaitingHuman => ("Needs You", Orange),
        SessionStates.HumanControl => ("You Have Control", Accent),
        _ when info?["leaseHolder"] is not null => ("Agent Working", Green),
        _ => ("Idle", Muted),
    };

    public static string OpLabel(string? op) => op switch
    {
        "click" => "Click",
        "double_click" => "Double Click",
        "type_text" => "Type Text",
        "key" => "Key Press",
        "scroll" => "Scroll",
        "drag" => "Drag",
        "invoke" => "Press Control",
        "set_text" => "Set Text",
        null => "Action",
        _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(op.Replace('_', ' ')),
    };

    /// <summary>One glyph per operation from Segoe MDL2 Assets (ships with Windows 10 and 11).</summary>
    public static string OpGlyph(string? op) => op switch
    {
        "click" or "double_click" => "",
        "type_text" or "set_text" => "",
        "key" => "",
        "scroll" => "",
        "drag" => "",
        "invoke" => "",
        _ => "",
    };

    /// <summary>"Edit "Name" in Fixture Form": a short control kind, its text when it has one, then the top window's title.</summary>
    public static string Target(JsonNode? target, string? windowTitle)
    {
        var kind = ShortClass((string?)target?["class"]);
        var title = (string?)target?["title"];
        var what = string.IsNullOrWhiteSpace(title) ? kind : $"{kind} “{Trim(title, 28)}”";
        return string.IsNullOrWhiteSpace(windowTitle) ? what : $"{what} in {windowTitle}";
    }

    /// <summary>"WindowsForms10.Edit.app.0.1c1_r3" becomes "Edit"; "#32770" becomes "Dialog".</summary>
    public static string ShortClass(string? cls)
    {
        if (string.IsNullOrWhiteSpace(cls))
        {
            return "Window";
        }

        if (cls == "#32770")
        {
            return "Dialog";
        }

        var parts = cls.Split('.');
        var core = parts.Length > 1 && parts[0].StartsWith("WindowsForms", StringComparison.Ordinal) ? parts[1] : cls;
        return core.Length > 24 ? "Control" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(core.ToLowerInvariant());
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string Ago(DateTimeOffset at)
    {
        var s = Math.Max(0, (DateTimeOffset.UtcNow - at).TotalSeconds);
        return s < 2 ? "just now" : s < 60 ? $"{s:0} s ago" : s < 3600 ? $"{s / 60:0} min ago" : at.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
    }

    public static DateTimeOffset? At(JsonNode? receipt) =>
        DateTimeOffset.TryParse((string?)receipt?["at"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static Button FlatButton(string text, Color fore)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Raised, ForeColor = fore,
            Font = Ui(9.5f, FontStyle.Bold), Padding = new Padding(14, 5, 14, 5), Margin = new Padding(0, 0, 8, 0), Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Line;
        b.SizeChanged += (_, _) => Capsule(b);
        return b;
    }

    /// <summary>Neon capsule for the one lead action.</summary>
    public static Button PrimaryButton(string text)
    {
        var b = FlatButton(text, AccentInk);
        b.BackColor = Accent;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0x32, 0xD2, 0x00);
        return b;
    }

    private static void Capsule(Control c)
    {
        using var path = Rounded(new RectangleF(0, 0, c.Width, c.Height), c.Height / 2f);
        c.Region = new Region(path);
    }

    /// <summary>Dark title bar (Windows 10 2004+ / 11); ignored where unsupported.</summary>
    public static void DarkTitleBar(IntPtr hwnd)
    {
        var on = 1;
        _ = DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
    }

    /// <summary>Dark scrollbars on a list (Windows 10 1809+ / 11); ignored where unsupported.</summary>
    public static void DarkScrollbars(IntPtr hwnd) => _ = SetWindowTheme(hwnd, "DarkMode_Explorer", null);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string appName, string? idList);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
