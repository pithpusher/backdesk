using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Backdesk.Fixtures;

/// <summary>
/// "form" mode: text boxes, check box, combo, Save (button and Ctrl+S), Open... dialog, long task, a click pad that records
/// buttons and double clicks and opens a native popup menu (#32768) on right click, an Alt+M mnemonic button, Minimize.
/// </summary>
internal sealed class FixtureForm : Form
{
    private readonly StateWriter _state;
    private readonly string? _out;
    private readonly TextBox _name = new() { Name = "nameBox", Location = new(110, 15), Size = new(300, 23) };
    private readonly TextBox _notes = new() { Name = "notesBox", Location = new(110, 50), Size = new(300, 70), Multiline = true };
    private readonly CheckBox _agree = new() { Name = "agreeBox", Text = "I agree", Location = new(110, 130), Size = new(150, 24) };
    private readonly ComboBox _color = new() { Name = "colorBox", Location = new(110, 165), Size = new(150, 23), DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _city = new() { Name = "cityBox", Location = new(270, 165), Size = new(140, 23), DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button _save = new() { Name = "saveButton", Text = "Save", Location = new(110, 205), Size = new(90, 30) };
    private readonly Button _open = new() { Name = "openButton", Text = "Open...", Location = new(210, 205), Size = new(90, 30) };
    private readonly Button _long = new() { Name = "longButton", Text = "Start long task", Location = new(310, 205), Size = new(130, 30) };
    private readonly Label _progress = new() { Name = "progressLabel", Text = "Idle", Location = new(110, 250), Size = new(300, 23) };
    private readonly Panel _pad = new() { Name = "pad", Location = new(20, 130), Size = new(80, 60), BackColor = Color.LightSteelBlue };
    private readonly Button _mark = new() { Name = "markButton", Text = "&Mark", Location = new(20, 205), Size = new(80, 30) };
    private readonly Button _minimize = new() { Name = "minimizeButton", Text = "Minimize", Location = new(20, 250), Size = new(80, 30) };
    private readonly JsonArray _padButtons = [];
    private int _saves;
    private int _doubleClicks;
    private int _marks;

    public FixtureForm(StateWriter state, string? outPath)
    {
        _state = state;
        _out = outPath;
        Text = "Backdesk Fixture Form";
        Name = "fixtureForm";
        StartPosition = FormStartPosition.Manual;
        Location = new(60, 60);
        ClientSize = new(480, 300);
        KeyPreview = true;
        _color.Items.AddRange(["Red", "Green", "Blue"]);
        _color.SelectedIndex = 0;
        Controls.AddRange([
            new Label { Text = "Name", Location = new(20, 18), Size = new(80, 23) },
            new Label { Text = "Notes", Location = new(20, 53), Size = new(80, 23) },
            _name, _notes, _agree, _color, _save, _open, _long, _progress, _pad, _mark, _minimize, _city,
        ]);
        _pad.MouseDown += (_, e) =>
        {
            _padButtons.Add(e.Button.ToString());
            _state.Set("padButtons", _padButtons.DeepClone());
        };
        _pad.MouseDoubleClick += (_, _) => _state.Set("padDoubleClicks", ++_doubleClicks);
        _pad.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                PopupMenu(_pad.PointToScreen(e.Location));
            }
        };
        _mark.Click += (_, _) => _state.Set("marks", ++_marks);
        _minimize.Click += (_, _) => WindowState = FormWindowState.Minimized;
        _name.TextChanged += (_, _) => _state.Set("name", _name.Text);
        _notes.TextChanged += (_, _) => _state.Set("notes", _notes.Text);
        _city.Items.AddRange(["Oslo", "Lima"]);
        _city.TextChanged += (_, _) => _state.Set("city", _city.Text);
        _agree.CheckedChanged += (_, _) => _state.Set("agree", _agree.Checked);
        _color.SelectedIndexChanged += (_, _) => _state.Set("color", _color.Text);
        _save.Click += (_, _) => Save("button", _save.Handle);
        _open.Click += (_, _) => OpenFile();
        _long.Click += async (_, _) => await LongTask();
        Shown += (_, _) => _state.Set("controls", ControlMap());
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S))
        {
            Save("shortcut", msg.HWnd);
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private JsonObject ControlMap()
    {
        var map = new JsonObject { ["form"] = Handle.ToInt64() };
        foreach (Control c in Controls)
        {
            if (!string.IsNullOrEmpty(c.Name))
            {
                map[c.Name] = c.Handle.ToInt64();
            }
        }

        return map;
    }

    private void Save(string via, IntPtr receivedBy)
    {
        _saves++;
        var values = new JsonObject
        {
            ["name"] = _name.Text,
            ["notes"] = _notes.Text,
            ["agree"] = _agree.Checked,
            ["color"] = _color.Text,
            ["city"] = _city.Text,
            ["via"] = via,
            ["count"] = _saves,
        };
        if (_out is not null)
        {
            File.WriteAllText(_out, values.ToJsonString());
        }

        _state.Event("save", receivedBy, new JsonObject { ["via"] = via, ["count"] = _saves });
        _state.Set("saves", _saves);
    }

    /// <summary>A real Win32 popup menu (class #32768) via TrackPopupMenuEx; records the chosen item.</summary>
    private void PopupMenu(Point screen)
    {
        var menu = CreatePopupMenu();
        AppendMenuW(menu, 0, 101, "Alpha");
        AppendMenuW(menu, 0, 102, "Beta");
        AppendMenuW(menu, 0, 103, "Gamma");
        _state.Set("menuOpen", true);
        var cmd = TrackPopupMenuEx(menu, 0x0100 | 0x0002, screen.X, screen.Y, Handle, IntPtr.Zero); // TPM_RETURNCMD | TPM_RIGHTBUTTON
        DestroyMenu(menu);
        _state.Set("menuOpen", false);
        _state.Set("menuChoice", cmd switch { 101 => "Alpha", 102 => "Beta", 103 => "Gamma", _ => "none" });
    }

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, nuint id, string text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    private void OpenFile()
    {
        using var dlg = new OpenFileDialog { Title = "Backdesk Open", CheckFileExists = true };
        _state.Set("dialogOpen", true);
        var result = dlg.ShowDialog(this);
        _state.Set("dialogOpen", false);
        _state.Set("dialogResult", result.ToString());
        if (result == DialogResult.OK)
        {
            _state.Set("chosenPath", dlg.FileName);
        }
    }

    private async Task LongTask()
    {
        _long.Enabled = false;
        for (var i = 1; i <= 5; i++)
        {
            _progress.Text = $"Working {i}/5";
            _state.Set("progress", _progress.Text);
            await Task.Delay(1000);
        }

        _progress.Text = "Done";
        _state.Set("progress", "Done");
        if (_out is not null)
        {
            File.WriteAllText(_out + ".long.txt", "long task finished");
        }

        _long.Enabled = true;
    }
}
