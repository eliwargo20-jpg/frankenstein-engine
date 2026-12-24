using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Projects;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.AssetManagement;

/// <summary>Where an asset is used: a project file, and the objects in it that refer to the asset (when it has objects).</summary>
public sealed record AssetUsage(string File, IReadOnlyList<string> Objects);

/// <summary>
/// File operations on assets that keep references working: renaming moves the .meta file along (the id stays),
/// duplicating gives the copy a new id, and deleting moves the files to the project's trash folder
/// (<c>.tessera/trash</c>) instead of erasing them. Also finds which project files use an asset.
/// </summary>
public static class AssetFiles
{
    public const string TrashFolder = "trash";
    private const int MaxNameLength = 100;
    private const int MaxScannedFiles = 20_000;
    private const long MaxScannedBytes = 16 * 1024 * 1024;

    /// <summary>Endings that belong to a document type, so "Fire.effect.json" has the name "Fire".</summary>
    private static readonly string[] CompoundExtensions =
    [
        Prefabs.Prefab.FileExtension, Particles.ParticleEffect.FileExtension, Animation.AnimationClip.FileExtension,
        VisualScripting.BlockScriptDocument.FileExtension, Rendering3D.Material.FileExtension, EngineInfo.SceneExtension, Drawings.Drawing.FileExtension,
    ];

    /// <summary>Splits a file name into the name a person sees and its ending ("Fire.effect.json" → "Fire", ".effect.json").</summary>
    public static (string Name, string Extension) SplitName(string fileName)
    {
        foreach (var ext in CompoundExtensions)
            if (fileName.Length > ext.Length && fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return (fileName[..^ext.Length], fileName[^ext.Length..]);
        var dot = Path.GetExtension(fileName);
        return (Path.GetFileNameWithoutExtension(fileName), dot);
    }

    /// <summary>Why a name cannot be used for a file, or null when it can.</summary>
    public static string? CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Type a name.";
        if (name.Length > MaxNameLength) return $"Use at most {MaxNameLength} characters.";
        if (name.StartsWith('.') || name.EndsWith('.') || name.EndsWith(' ')) return "A name cannot start or end with a dot, or end with a space.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            return "A name cannot contain / \\ : * ? \" < > |.";
        return null;
    }

    /// <summary>
    /// Renames an asset's file in its folder, with its .meta file. The id does not change, so nothing that uses the
    /// asset breaks; blocks that play a sound by its name get the new name. A document with a "name" (prefab, effect, clip, block script) gets the new name inside too.
    /// Returns the new project-relative path. Throws <see cref="ArgumentException"/> for a bad or taken name.
    /// </summary>
    public static string Rename(GameProject project, AssetEntry asset, string newName)
    {
        newName = newName.Trim();
        if (CheckName(newName) is { } problem) throw new ArgumentException(problem);
        var (_, ext) = SplitName(Path.GetFileName(asset.FullPath));
        var dir = Path.GetDirectoryName(asset.FullPath)!;
        var target = Path.Combine(dir, newName + ext);
        var sameFile = string.Equals(target, asset.FullPath, StringComparison.OrdinalIgnoreCase);
        if (!sameFile && (File.Exists(target) || Directory.Exists(target)))
            throw new ArgumentException($"There is already a file named '{newName + ext}' in this folder.");
        var meta = asset.FullPath + EngineInfo.MetaExtension;
        var hasMeta = File.Exists(meta);
        if (hasMeta && !sameFile && File.Exists(target + EngineInfo.MetaExtension))
            throw new ArgumentException($"There is already a file named '{newName + ext + EngineInfo.MetaExtension}' in this folder.");

        if (asset.Type == AssetType.Audio) Audio.Sounds.KeepNames(project, Move);
        else Move();
        SetDocumentName(target, newName, keepId: true, project.BackupPath);
        return ProjectPaths.ToRelative(project.RootPath, target);

        void Move()
        {
            if (target == asset.FullPath) return;
            File.Move(asset.FullPath, target);
            if (!hasMeta) return;
            try { File.Move(meta, target + EngineInfo.MetaExtension); }
            catch (Exception) { File.Move(target, asset.FullPath); throw; } // keep the asset and its .meta together
        }
    }

    /// <summary>
    /// Copies an asset next to itself ("Name copy", "Name copy 2", ...). The copy gets a new id (in a new .meta file, or
    /// inside the document), so it is a separate asset. Returns the copy's project-relative path.
    /// </summary>
    public static string Duplicate(GameProject project, AssetEntry asset)
    {
        var (name, ext) = SplitName(Path.GetFileName(asset.FullPath));
        var dir = Path.GetDirectoryName(asset.FullPath)!;
        string copyName = name + " copy";
        for (int i = 2; File.Exists(Path.Combine(dir, copyName + ext)); i++) copyName = $"{name} copy {i}";
        var target = Path.Combine(dir, copyName + ext);
        File.Copy(asset.FullPath, target);
        var meta = asset.FullPath + EngineInfo.MetaExtension;
        if (File.Exists(meta))
        {
            var copy = AssetMeta.Deserialize(File.ReadAllText(meta), new IssueList()) ?? new AssetMeta { Type = asset.Type };
            copy.Id = Ids.New();
            SafeFile.WriteAllText(target + EngineInfo.MetaExtension, copy.Serialize());
        }
        else SetDocumentName(target, copyName, keepId: false, null);
        return ProjectPaths.ToRelative(project.RootPath, target);
    }

    /// <summary>
    /// Moves an asset (and its .meta) into <c>.tessera/trash/&lt;time&gt;/</c>, keeping its folders, so it can be put back
    /// by hand. Returns the project-relative path of the folder it went to.
    /// </summary>
    public static string MoveToTrash(GameProject project, AssetEntry asset) => MoveToTrash(project, asset.FullPath);

    /// <summary>The same for any file of the project.</summary>
    public static string MoveToTrash(GameProject project, string fullPath)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        var trash = Path.Combine(project.InternalPath, TrashFolder, stamp);
        var rel = ProjectPaths.ToRelative(project.RootPath, fullPath);
        var target = Path.Combine(trash, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(fullPath, target);
        var meta = fullPath + EngineInfo.MetaExtension;
        if (File.Exists(meta))
        {
            try { File.Move(meta, target + EngineInfo.MetaExtension); }
            catch (Exception) { File.Move(target, fullPath); throw; }
        }
        return ProjectPaths.ToRelative(project.RootPath, trash);
    }

    /// <summary>
    /// The project files that refer to an asset id (scenes, prefabs, effects, clips, block scripts, materials and
    /// settings), with the names of the objects that use it in scenes and prefabs. C# scripts that find assets by name
    /// are not found. Blocks can also use a sound by name: <paramref name="soundNames"/> are those names
    /// (<see cref="Audio.Sounds.NamesOf"/>), looked up beforehand when this runs in the background.
    /// </summary>
    public static List<AssetUsage> FindUsages(GameProject project, string id, CancellationToken cancel = default, IReadOnlyCollection<string>? soundNames = null)
    {
        soundNames ??= Audio.Sounds.NamesOf(project.Assets, id);
        var result = new List<AssetUsage>();
        if (!Ids.IsValid(id)) return result;
        var quoted = "\"" + id + "\"";
        foreach (var file in ProjectFiles(project.RootPath).Take(MaxScannedFiles))
        {
            cancel.ThrowIfCancellationRequested();
            string text;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > MaxScannedBytes || info.LinkTarget is not null) continue;
                using var reader = new StreamReader(SafeFile.OpenShared(file));
                text = reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (!text.Contains(quoted, StringComparison.Ordinal))
            {
                if (soundNames.Count > 0 && file.EndsWith(VisualScripting.BlockScriptDocument.FileExtension, StringComparison.OrdinalIgnoreCase)
                    && VisualScripting.BlockScriptDocument.Deserialize(text, new IssueList()) is { } doc && Audio.Sounds.Names(doc, soundNames))
                    result.Add(new AssetUsage(ProjectPaths.ToRelative(project.RootPath, file), []));
                continue;
            }
            // Its own document mentions its id: that is not a use.
            var root = Json.ParseObject(text, new IssueList());
            if (root?["id"] is JsonValue own && own.TryGetValue<string>(out var ownId) && ownId == id
                && !text[(text.IndexOf(quoted, StringComparison.Ordinal) + quoted.Length)..].Contains(quoted, StringComparison.Ordinal))
                continue;
            var objects = new List<string>();
            if (root?["objects"] is JsonArray list)
                foreach (var o in list.OfType<JsonObject>())
                    if (o.ToJsonString().Contains(quoted, StringComparison.Ordinal))
                        objects.Add(o["name"] is JsonValue n && n.TryGetValue<string>(out var s) ? s : "(unnamed object)");
            result.Add(new AssetUsage(ProjectPaths.ToRelative(project.RootPath, file), objects));
        }
        return result;
    }

    private static IEnumerable<string> ProjectFiles(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 16,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(root, "*", options).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var f in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var rel = ProjectPaths.ToRelative(root, f);
            if (rel.Split('/').Any(part => part.StartsWith('.')) || rel.StartsWith("Builds/", StringComparison.OrdinalIgnoreCase)) continue;
            if (f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(EngineInfo.ProjectExtension, StringComparison.OrdinalIgnoreCase))
                yield return f;
        }
    }

    /// <summary>Sets the "name" (and with <paramref name="keepId"/> false, a new "id") inside a JSON document; other files are left alone.</summary>
    private static void SetDocumentName(string path, string name, bool keepId, string? backupDirectory)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return;
        JsonObject? root;
        try { root = Json.ParseObject(File.ReadAllText(path), new IssueList()); }
        catch (IOException) { return; }
        if (root is null || root["id"] is not JsonValue) return; // not a document with an identity
        if (!keepId)
        {
            root["id"] = Ids.New();
            // Two drawings must not write the same picture. The editor makes the new one when it saves.
            if (path.EndsWith(Drawings.Drawing.FileExtension, StringComparison.OrdinalIgnoreCase)) root["texture"] = Ids.New();
        }
        if (root["name"] is JsonValue v && v.TryGetValue<string>(out _)) root["name"] = name;
        else if (keepId) return;
        SafeFile.WriteAllText(path, Json.Format(root), backupDirectory);
    }
}
