using System.Text.Json.Nodes;
using Backdesk.Core;

namespace Backdesk.Core.Tests;

public sealed class PolicyTests
{
    [Fact]
    public void Default_policy_denies_everything()
    {
        var p = new SpecPermissionPolicy(new SessionSpec());
        Assert.False(p.IsAppAllowed(@"C:\Windows\System32\notepad.exe"));
        Assert.False(p.CanRead(Path.GetTempPath()));
        Assert.False(p.CanWrite(Path.GetTempPath()));
    }

    [Fact]
    public void Listed_apps_and_folders_are_allowed()
    {
        using var dir = new TempDir();
        var app = Path.Combine(dir.Path, "tool.exe");
        var spec = new SessionSpec { AllowedApps = [app], ReadableFolders = [dir.Path], WritableFolders = [Path.Combine(dir.Path, "out")] };
        var p = new SpecPermissionPolicy(spec);
        Assert.True(p.IsAppAllowed(app));
        Assert.True(p.IsAppAllowed(app.ToUpperInvariant()));
        Assert.False(p.IsAppAllowed(Path.Combine(dir.Path, "other.exe")));
        Assert.True(p.CanRead(Path.Combine(dir.Path, "a", "b.txt")));
        Assert.False(p.CanRead(dir.Path + "-sibling"));
        Assert.False(p.CanRead(Path.Combine(dir.Path, "..", "escape.txt")));
        Assert.True(p.CanWrite(Path.Combine(dir.Path, "out", "x.json")));
        Assert.True(p.CanRead(Path.Combine(dir.Path, "out", "x.json")));
        Assert.False(p.CanWrite(Path.Combine(dir.Path, "x.json")));
    }

    [Fact]
    public void Bare_name_entry_never_matches()
    {
        var p = new SpecPermissionPolicy(new SessionSpec { AllowedApps = ["charmap.exe"] });
        Assert.False(p.IsAppAllowed(@"C:\Windows\System32\charmap.exe"));
        Assert.False(p.IsAppAllowed("charmap.exe"));
        Assert.False(p.IsAppAllowed(""));
    }

    [Fact]
    public void Only_the_exact_fully_qualified_path_is_allowed()
    {
        using var dir = new TempDir();
        var app = Path.Combine(dir.Path, "tool.exe");
        var p = new SpecPermissionPolicy(new SessionSpec { AllowedApps = [app] });
        Assert.True(p.IsAppAllowed(app));
        Assert.True(p.IsAppAllowed(Path.Combine(dir.Path, "sub", "..", "tool.exe"))); // '..' is normalized
        Assert.False(p.IsAppAllowed("tool.exe")); // relative: CreateProcess would search
        Assert.False(p.IsAppAllowed(Path.Combine("sub", "..", "tool.exe")));
        Assert.False(p.IsAppAllowed(Path.GetPathRoot(dir.Path)!.TrimEnd('\\') + "tool.exe")); // drive-relative
        Assert.False(p.IsAppAllowed(Path.Combine(dir.Path + "-other", "tool.exe"))); // same file name, other folder
    }

    [Fact]
    public void Relative_allowed_app_entries_never_match()
    {
        var p = new SpecPermissionPolicy(new SessionSpec { AllowedApps = [@"sub\tool.exe"] });
        Assert.False(p.IsAppAllowed(Path.GetFullPath(@"sub\tool.exe")));
    }
}

public sealed class JournalTests
{
    private readonly FakeClock _clock = new();

    [Fact]
    public void Completed_actions_are_not_reported()
    {
        using var dir = new TempDir();
        var j = ActionJournal.Open(dir.Path, _clock);
        var id = j.Intent("click", "s1", new JsonObject { ["hwnd"] = 5 });
        j.Complete(id, true, null);
        Assert.Empty(ActionJournal.Open(dir.Path, _clock).Interrupted);
    }

    [Fact]
    public void Interrupted_intents_are_reported_once_and_never_replayed()
    {
        using var dir = new TempDir();
        var j = ActionJournal.Open(dir.Path, _clock);
        j.Intent("type_text", "s1", new JsonObject { ["hwnd"] = 5 });
        var done = j.Intent("click", "s1", new JsonObject());
        j.Complete(done, false, ErrorCodes.WindowGone);

        var reopened = ActionJournal.Open(dir.Path, _clock);
        var report = Assert.Single(reopened.Interrupted);
        Assert.Equal(ErrorCodes.InterruptedAmbiguous, (string?)report["code"]);
        Assert.Equal("type_text", (string?)report["op"]);
        Assert.False((bool?)report["replayed"]);

        Assert.Empty(ActionJournal.Open(dir.Path, _clock).Interrupted);
    }

    [Fact]
    public void Entries_older_than_seven_days_are_pruned()
    {
        using var dir = new TempDir();
        var j = ActionJournal.Open(dir.Path, _clock);
        var old = j.Intent("click", "s1", new JsonObject());
        j.Complete(old, true, null);
        _clock.Advance(TimeSpan.FromDays(8).TotalSeconds);
        var recent = ActionJournal.Open(dir.Path, _clock).Intent("key", "s1", new JsonObject());
        var text = File.ReadAllText(Path.Combine(dir.Path, ActionJournal.FileName));
        Assert.DoesNotContain(old, text, StringComparison.Ordinal);
        Assert.Contains(recent, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupt_lines_are_skipped()
    {
        using var dir = new TempDir();
        var j = ActionJournal.Open(dir.Path, _clock);
        j.Intent("key", "s1", new JsonObject());
        File.AppendAllText(Path.Combine(dir.Path, ActionJournal.FileName), "{not json\n");
        Assert.Single(ActionJournal.Open(dir.Path, _clock).Interrupted);
    }

    [Fact]
    public void Machine_id_is_random_and_persistent()
    {
        using var dir = new TempDir();
        var a = MachineIdentity.LoadOrCreate(dir.Path);
        Assert.Equal(a, MachineIdentity.LoadOrCreate(dir.Path));
        Assert.DoesNotContain(Environment.MachineName, a, StringComparison.OrdinalIgnoreCase);
        Assert.True(a.Length >= 16);
    }
}
