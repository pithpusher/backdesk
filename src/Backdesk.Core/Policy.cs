using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Backdesk.Core;

/// <summary>Policy declared up front in the SessionSpec. Anything not listed is denied.</summary>
public sealed class SpecPermissionPolicy(SessionSpec spec) : IPermissionPolicy
{
    private static readonly StringComparison Cmp = StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// True only for a fully qualified path whose canonical form equals a fully qualified allowedApps entry.
    /// Bare names and relative paths never match: CreateProcess would search the exe dir, cwd and PATH for them.
    /// </summary>
    public bool IsAppAllowed(string path)
    {
        if (!IsQualified(path))
        {
            return false;
        }

        var full = Normalize(path);
        return spec.AllowedApps.Any(a => IsQualified(a) && string.Equals(Normalize(a), full, Cmp));
    }

    public static bool IsQualified(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path);

    public bool CanRead(string path) => Inside(path, spec.ReadableFolders) || CanWrite(path);

    public bool CanWrite(string path) => Inside(path, spec.WritableFolders);

    private static bool Inside(string path, IReadOnlyList<string> folders)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var full = Normalize(path);
        return folders.Any(f =>
        {
            var root = Normalize(f).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, Cmp) || string.Equals(full + Path.DirectorySeparatorChar, root, Cmp);
        });
    }

    private static string Normalize(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar);
}

/// <summary>Random machine id in machine.json (never the host name).</summary>
public static class MachineIdentity
{
    public static string LoadOrCreate(string dataDir)
    {
        var file = Path.Combine(dataDir, "machine.json");
        if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject o && Json.Str(o, "machineId") is { Length: > 0 } id)
        {
            return id;
        }

        Directory.CreateDirectory(dataDir);
        var created = "m_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        File.WriteAllText(file, new JsonObject { ["machineId"] = created, ["createdAt"] = DateTimeOffset.UtcNow }.ToJsonString());
        return created;
    }
}

/// <summary>Run data locations. BACKDESK_HOME overrides the root (tests use it).</summary>
public static class DataPaths
{
    public static string Root =>
        Environment.GetEnvironmentVariable("BACKDESK_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "backdesk");

    public static string Logs(string root) => Path.Combine(root, "logs");

    public static string Journal(string root) => Path.Combine(root, "journal");

    public static string Captures(string root) => Path.Combine(root, "captures");

    public static string Workflows(string root) => Path.Combine(root, "workflows");
}
