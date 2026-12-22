using Tessera.Core;

namespace Tessera.Projects;

/// <summary>An unsaved version of a text file, left behind by a crash.</summary>
public sealed record Draft(string RelativePath, string Text, DateTime SavedUtc);

/// <summary>
/// Autosave for text files edited outside the scene (block scripts and C# scripts), next to the scene autosaves of
/// <see cref="RecoveryStore"/>. Drafts live in ".tessera/autosave/files/" and never replace the real file: a normal save or a
/// deliberate discard deletes them, so any draft found when a project opens is work that was not saved.
/// </summary>
public sealed class DraftStore(GameProject project)
{
    private const string Suffix = ".draft";
    private string Dir => Path.Combine(project.InternalPath, "autosave", "files");

    private string PathFor(string relativePath) =>
        ProjectPaths.ResolveInside(Dir, relativePath + Suffix) ?? throw new ArgumentException($"Path '{relativePath}' is outside the project.");

    public void Save(string relativePath, string text) => SafeFile.WriteAllText(PathFor(relativePath), text);

    public void Clear(string relativePath)
    {
        var p = PathFor(relativePath);
        if (File.Exists(p)) File.Delete(p);
    }

    public void ClearAll()
    {
        foreach (var d in Find()) Clear(d.RelativePath);
    }

    /// <summary>Drafts whose text differs from the saved file. Drafts that match it are deleted.</summary>
    public IReadOnlyList<Draft> Find()
    {
        var found = new List<Draft>();
        if (!Directory.Exists(Dir)) return found;
        foreach (var file in Directory.EnumerateFiles(Dir, "*" + Suffix, SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var rel = ProjectPaths.ToRelative(Dir, file)[..^Suffix.Length];
            var text = SafeFile.ReadAllTextLimited(file, Drawings.DrawingLibrary.MaxFileBytes);
            var real = project.FullPath(rel);
            if (File.Exists(real) && File.ReadAllText(real) == text) { File.Delete(file); continue; }
            found.Add(new Draft(rel, text, File.GetLastWriteTimeUtc(file)));
        }
        return found;
    }
}
