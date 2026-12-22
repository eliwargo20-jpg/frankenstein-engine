using System.Text;
using System.Text.Json;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Drawings;

/// <summary>Finds the project's drawings. Only the editor opens them whole; the game uses the pictures made from them.</summary>
public static class DrawingLibrary
{
    public const int MaxFiles = 4096;
    /// <summary>Largest drawing file. Pixels are compressed in it.</summary>
    public const long MaxFileBytes = 512L * 1024 * 1024;

    /// <summary>What a drawing says about itself at the start of its file.</summary>
    public sealed record Header(string Id, string Name, string Texture);

    public static readonly AssetDatabase.DocumentIndexer Indexer = Index;

    private static IEnumerable<AssetEntry> Index(string projectRoot, IssueList issues)
    {
        // The list of assets is made often, so it reads only the start of each file.
        foreach (var (rel, full) in Files(projectRoot))
            if (ReadHeader(full) is { } h)
                yield return new AssetEntry(h.Id, AssetType.Drawing, rel, full, new AssetMeta { Id = h.Id, Type = AssetType.Drawing });
            else
            {
                var saved = issues.CurrentFile;
                issues.CurrentFile = rel;
                issues.Error(DrawingIssueCodes.Unreadable, "This drawing can't be read: it has no valid \"id\" and \"texture\".", hint: "Get an older version from the project's backup folder (.tessera/backups).");
                issues.CurrentFile = saved;
            }
    }

    public static List<(string Relative, string Full)> Files(string projectRoot)
    {
        var root = Path.GetFullPath(projectRoot);
        var dir = Path.Combine(root, Drawing.Folder);
        try
        {
            if (!Directory.Exists(dir) || new DirectoryInfo(dir).LinkTarget is not null) return [];
            return Directory.EnumerateFiles(dir, "*" + Drawing.FileExtension, new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 16, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            }).Where(f => new FileInfo(f).LinkTarget is null).Order(StringComparer.OrdinalIgnoreCase).Take(MaxFiles).Select(f => (ProjectPaths.ToRelative(root, f), f)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Reads id, name and texture without reading the pixels. Null when they are not there.</summary>
    public static Header? ReadHeader(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var bytes = new byte[Math.Min(file.Length, 16 * 1024)];
            file.ReadExactly(bytes);
            if (Parse(bytes, file.Length <= bytes.Length) is { } h) return h;
            if (file.Length is <= 16 * 1024 or > MaxFileBytes) return null;
            return Parse(File.ReadAllBytes(path), true); // written by hand, with the costumes first
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static Header? Parse(ReadOnlySpan<byte> json, bool whole)
    {
        if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[3..];
        var reader = new Utf8JsonReader(json, whole, new JsonReaderState(new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = EngineInfo.MaxJsonDepth }));
        string? id = null, name = null, texture = null;
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName) continue;
                var key = reader.GetString();
                if (!reader.Read()) break;
                if (reader.TokenType == JsonTokenType.String)
                {
                    if (key == "id") id = reader.GetString();
                    else if (key == "name") name = reader.GetString();
                    else if (key == "texture") texture = reader.GetString();
                }
                if (id is not null && name is not null && texture is not null) break;
            }
        }
        catch (JsonException) { return null; }
        return Ids.IsValid(id) && Ids.IsValid(texture) ? new(id!, name ?? id!, texture!) : null;
    }

    /// <summary>Reads a drawing's file, or returns null and says what is wrong.</summary>
    public static Drawing? Load(string relative, string full, IssueList issues)
    {
        var saved = issues.CurrentFile;
        issues.CurrentFile = relative;
        try
        {
            if (new FileInfo(full).Length > MaxFileBytes) { issues.Error(DrawingIssueCodes.Unreadable, $"The drawing is larger than {MaxFileBytes / 1024 / 1024} MB."); return null; }
            var d = DrawingFormat.Deserialize(File.ReadAllText(full), issues);
            if (d is not null) d.RelativePath = relative;
            return d;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { issues.Error(DrawingIssueCodes.Unreadable, $"The drawing can't be read: {ex.Message}"); return null; }
        finally { issues.CurrentFile = saved; }
    }

    /// <summary>Checks every drawing, and that its picture exists.</summary>
    public static void ValidateProject(GameProject project, IssueList issues)
    {
        foreach (var (rel, full) in Files(project.RootPath))
        {
            if (Load(rel, full, issues) is not { } d) continue;
            if (project.Assets.Get(d.Texture) is { Type: AssetType.Texture }) continue;
            issues.CurrentFile = rel;
            issues.Error(DrawingIssueCodes.PictureMissing, $"The picture of drawing '{d.Name}' is missing, so the game can't show it.", "texture", "Open the project in the editor and save: this makes the picture again.");
            issues.CurrentFile = null;
        }
    }
}
