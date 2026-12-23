using System.Text.Json;
using Tessera.Animation;
using Tessera.Core;
using Tessera.Input;

namespace Tessera.Projects;

/// <summary>
/// Finds files that a newer version of the engine wrote in a format this version doesn't know. Only the start of each file is
/// read, and nothing is changed, so this can run before a project is opened.
/// </summary>
public static class NewerFiles
{
    /// <summary>The search stops after this many; one is enough to know that the project needs an update.</summary>
    public const int MaxFound = 20;
    private const int HeadBytes = 16 * 1024;

    // Folder, file suffix and the newest format this version reads.
    private static readonly (string Folder, string Suffix, int Format)[] Documents =
    [
        (GameProject.ScenesFolder, EngineInfo.SceneExtension, EngineInfo.FormatVersion),
        (VisualScripting.BlockScriptDocument.Folder, VisualScripting.BlockScriptDocument.FileExtension, EngineInfo.FormatVersion),
        (Prefabs.Prefab.Folder, Prefabs.Prefab.FileExtension, EngineInfo.FormatVersion),
        (Particles.ParticleEffect.Folder, Particles.ParticleEffect.FileExtension, EngineInfo.FormatVersion),
        (AnimationLibrary.AnimationsFolder, AnimationClip.FileExtension, AnimationClip.FormatVersion),
        (Drawings.Drawing.Folder, Drawings.Drawing.FileExtension, EngineInfo.FormatVersion),
        (Rendering3D.Material.Folder, Rendering3D.Material.FileExtension, EngineInfo.FormatVersion),
        (AssetManagement.AssetDatabase.AssetsFolder, EngineInfo.MetaExtension, EngineInfo.FormatVersion),
    ];

    /// <summary>Project-relative paths of the files that need a newer version, the project file first.</summary>
    public static IReadOnlyList<string> Find(string projectFile)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        var found = new List<string>();
        void Check(string file, int format)
        {
            if (FormatOf(file) > format) found.Add(ProjectPaths.ToRelative(root, file));
        }
        Check(projectFile, EngineInfo.FormatVersion);
        Check(Path.Combine(root, InputMap.FileRelativePath), InputMap.FormatVersion);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 16, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var (folder, suffix, format) in Documents)
        {
            var dir = new DirectoryInfo(Path.Combine(root, folder));
            if (!dir.Exists || dir.LinkTarget is not null) continue;
            foreach (var file in Directory.EnumerateFiles(dir.FullName, "*" + suffix, options))
            {
                if (found.Count >= MaxFound) return found;
                Check(file, format);
            }
        }
        return found;
    }

    /// <summary>The "formatVersion" of a file, or 0 when it has none or can't be read.</summary>
    public static double FormatOf(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[(int)Math.Min(stream.Length, HeadBytes)];
            stream.ReadExactly(head);
            if (Read(head, head.Length == stream.Length) is { } format) return format;
            // Written by hand with the version further down. Drawings can be huge and always start with it.
            if (head.Length == stream.Length || stream.Length > EngineInfo.MaxJsonFileBytes) return 0;
            var all = new byte[(int)stream.Length];
            stream.Position = 0;
            stream.ReadExactly(all);
            return Read(all, true) ?? 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; } // reported when it is loaded
    }

    private static double? Read(ReadOnlySpan<byte> json, bool whole)
    {
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        var reader = new Utf8JsonReader(json, whole, new JsonReaderState(new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = EngineInfo.MaxJsonDepth * 4,
        }));
        try
        {
            while (reader.Read())
                if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("formatVersion"u8))
                    return reader.Read() ? reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var d) ? d : 0 : null;
        }
        catch (JsonException) { return 0; }
        return whole ? 0 : null;
    }
}
