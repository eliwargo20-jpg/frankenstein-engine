using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Scripting;

/// <summary>
/// Per-user list of projects whose C# scripts may run. C# scripts run with the same rights as the editor or game (files,
/// network, processes), so a project downloaded from somewhere must not run its scripts just because it was opened.
/// The list lives in <c>%APPDATA%/Tessera/trusted-projects.json</c> (override with the TESSERA_TRUST_FILE environment variable).
/// Compiling and validating scripts never needs trust; only running them does.
/// </summary>
public static class ScriptTrust
{
    public const string Explanation =
        "C# scripts are programs: they run with the same access to your computer as Tessera itself (files, network, other programs). " +
        "Only trust projects you made yourself or got from someone you trust. Block scripts are not affected; they cannot do this.";

    private static readonly object Lock = new();

    public static string StoreFile =>
        Environment.GetEnvironmentVariable("TESSERA_TRUST_FILE") is { Length: > 0 } f ? f
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tessera", "trusted-projects.json");

    private static string Key(string projectRoot)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? full.ToLowerInvariant() : full;
    }

    public static bool IsTrusted(string projectRoot)
    {
        lock (Lock) return Read().Contains(Key(projectRoot));
    }

    public static void Trust(string projectRoot)
    {
        lock (Lock)
        {
            var set = Read();
            if (set.Add(Key(projectRoot))) Write(set);
        }
    }

    public static void Revoke(string projectRoot)
    {
        lock (Lock)
        {
            var set = Read();
            if (set.Remove(Key(projectRoot))) Write(set);
        }
    }

    private static HashSet<string> Read()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(StoreFile)) return set;
            var root = Json.ParseObject(SafeFile.ReadAllTextLimited(StoreFile), new IssueList());
            if (root?["projects"] is JsonArray arr)
                foreach (var n in arr)
                    if (n is JsonValue v && v.TryGetValue<string>(out var s)) set.Add(s);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return set;
    }

    private static void Write(HashSet<string> set)
    {
        var arr = new JsonArray(set.OrderBy(s => s, StringComparer.Ordinal).Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
        SafeFile.WriteAllText(StoreFile, Json.Format(new JsonObject { ["formatVersion"] = 1, ["projects"] = arr }));
    }
}
