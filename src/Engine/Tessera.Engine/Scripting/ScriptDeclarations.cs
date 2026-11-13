using System.Text.RegularExpressions;
using Tessera.Core;
using Tessera.Projects;

namespace Tessera.Scripting;

/// <summary>
/// Finds what a project's C# scripts declare without compiling or running them: the script files (with limits) and the
/// component names in <c>[ComponentInfo("Name")]</c> attributes. Scenes use the names to keep components from scripts
/// that are not loaded (instead of reporting them as unknown and losing them).
/// </summary>
public static partial class ScriptDeclarations
{
    public const string Folder = "Scripts";
    public const int MaxFiles = 2000;
    public const long MaxFileBytes = 1024 * 1024;

    [GeneratedRegex(@"ComponentInfo(?:Attribute)?\s*\(\s*""([A-Za-z0-9_.\-]+)""")]
    private static partial Regex ComponentInfoPattern();

    /// <summary>
    /// The project's <c>Scripts/**/*.cs</c> files as (project-relative path with '/', full path), sorted. Links and folders
    /// outside the project are skipped; at most <see cref="MaxFiles"/> files.
    /// </summary>
    public static List<(string Relative, string Full)> Files(string projectRoot)
    {
        var result = new List<(string, string)>();
        string root;
        try { root = Path.GetFullPath(projectRoot); }
        catch (Exception) { return result; }
        var dir = ProjectPaths.ResolveInside(root, Folder);
        if (dir is null || !Directory.Exists(dir)) return result;
        try
        {
            if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0) return result;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden, IgnoreInaccessible = true };
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", options))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.StartsWith("..", StringComparison.Ordinal)) continue;
                result.Add((rel, file));
                if (result.Count >= MaxFiles) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        result.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return result;
    }

    /// <summary>Component names declared in the project's scripts (by text search; nothing is compiled).</summary>
    public static HashSet<string> ComponentNames(string projectRoot)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, full) in Files(projectRoot))
        {
            try
            {
                if (new FileInfo(full).Length > MaxFileBytes) continue;
                foreach (Match m in ComponentInfoPattern().Matches(File.ReadAllText(full)))
                    if (Ids.IsValid(m.Groups[1].Value)) names.Add(m.Groups[1].Value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return names;
    }
}
