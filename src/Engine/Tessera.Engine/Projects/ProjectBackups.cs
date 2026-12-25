using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Drawings;
using Tessera.Input;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Projects;

/// <summary>One older version of a file. <see cref="Meta"/> is the settings file next to a deleted picture or sound.</summary>
public sealed record BackupCopy(string File, DateTime SavedUtc, bool FromTrash, string? Meta = null);

/// <summary>Something of the project that has older versions, or that was deleted and can come back. The newest copy comes first.</summary>
/// <param name="Kind">What it is, in plain words.</param>
/// <param name="Name">Its name now, or the last one it had.</param>
/// <param name="Target">Its file, relative to the project. For something deleted: where it was.</param>
/// <param name="Id">Its id, when it has one.</param>
/// <param name="Deleted">It is not in the project any more.</param>
/// <param name="Copies">The versions that can be restored.</param>
public sealed record BackupItem(string Kind, string Name, string Target, string? Id, bool Deleted, IReadOnlyList<BackupCopy> Copies)
{
    public bool IsScene => Target.EndsWith(EngineInfo.SceneExtension, StringComparison.OrdinalIgnoreCase);
    public bool IsDrawing => Target.EndsWith(Drawing.FileExtension, StringComparison.OrdinalIgnoreCase);
    public bool IsProjectFile => Target.EndsWith(EngineInfo.ProjectExtension, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Finds the versions that saving and deleting left in <c>.tessera/backups</c> and <c>.tessera/trash</c>, and puts one back. What
/// is there now becomes a backup first, so restoring can be taken back in the same way.
/// </summary>
public static partial class ProjectBackups
{
    /// <summary>Folder in the backups with what was deleted in the Effects, Animation and Draw workspaces.</summary>
    public const string DeletedFolder = "Deleted";
    private const string DeletedTime = "yyyyMMdd-HHmmss.fff";
    private const int HeadBytes = 16 * 1024;

    private static readonly (string Folder, string Suffix, string Kind)[] Documents =
    [
        (GameProject.ScenesFolder, EngineInfo.SceneExtension, "Scene"),
        (BlockScriptDocument.Folder, BlockScriptDocument.FileExtension, "Block script"),
        (Prefabs.Prefab.Folder, Prefabs.Prefab.FileExtension, "Prefab"),
        (Particles.ParticleEffect.Folder, Particles.ParticleEffect.FileExtension, "Effect"),
        (Animation.AnimationLibrary.AnimationsFolder, Animation.AnimationClip.FileExtension, "Animation"),
        (Drawing.Folder, Drawing.FileExtension, "Drawing"),
        (Rendering3D.Material.Folder, Rendering3D.Material.FileExtension, "Material"),
    ];

    [GeneratedRegex(@"^(?<name>.+)\.(?<time>\d{8}-\d{6}-\d{3})\.bak$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    [GeneratedRegex(@"^(?<time>\d{8}-\d{6}(?<ms>\.\d{3})?)-(?<name>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex DeletedName();

    // ------------------------------------------------------------------------------------------------ finding

    /// <summary>Everything that can be restored, sorted by name; what was deleted comes last. Copies that no longer belong to anything are left out and counted.</summary>
    public static IReadOnlyList<BackupItem> Find(GameProject project, out int unmatched)
    {
        var now = new Now(project);
        var items = new Dictionary<string, (string Kind, string Name, string Target, string? Id, bool Deleted, List<BackupCopy> Copies)>(StringComparer.OrdinalIgnoreCase);
        int lost = 0;

        void Add(string kind, string name, string target, string? id, bool deleted, BackupCopy copy)
        {
            var key = id is null ? target : kind + ":" + id;
            if (!items.TryGetValue(key, out var item)) items[key] = item = (kind, name, target, id, deleted, []);
            else if (deleted && copy.SavedUtc > item.Copies.Max(c => c.SavedUtc)) items[key] = item = item with { Name = name, Target = target };
            item.Copies.Add(copy);
        }

        void AddDocument((string Folder, string Suffix, string Kind) type, string fileName, string? place, BackupCopy copy)
        {
            var head = ReadHead(copy.File);
            if (head.Id is not null && now.ById.TryGetValue((type.Suffix, head.Id), out var file)) Add(type.Kind, file.Name, file.Path, head.Id, false, copy);
            // A file that can't be read any more has no id, but the same name.
            else if (now.Unreadable.FirstOrDefault(p => string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase)) is { } broken)
                Add(type.Kind, head.Name ?? AssetFiles.SplitName(fileName).Name, broken, null, false, copy);
            else if (head.Id is not null) Add(type.Kind, head.Name ?? AssetFiles.SplitName(fileName).Name, place ?? $"{type.Folder}/{fileName}", head.Id, true, copy);
            else lost++;
        }

        foreach (var file in FilesIn(project.BackupPath, deep: false))
        {
            if (BackupName().Match(Path.GetFileName(file)) is not { Success: true } m || TimeOf(m.Groups["time"].Value, "yyyyMMdd-HHmmss-fff", utc: true) is not { } time) continue;
            var name = m.Groups["name"].Value;
            var copy = new BackupCopy(file, time, false);
            if (DocumentType(name) is { } type) AddDocument(type, name, null, copy);
            else if (string.Equals(name, Path.GetFileName(project.ProjectFilePath), StringComparison.OrdinalIgnoreCase)) Add("Project settings", project.Name, name, null, false, copy);
            else if (string.Equals(name, Path.GetFileName(InputMap.FileRelativePath), StringComparison.OrdinalIgnoreCase))
                Add("Keys and buttons", "Input map", InputMap.FileRelativePath, null, false, copy);
            else if (name.EndsWith(EngineInfo.MetaExtension, StringComparison.OrdinalIgnoreCase))
            {
                if (project.Assets.Get(ReadHead(file).Id) is not { } asset || !File.Exists(asset.FullPath + EngineInfo.MetaExtension)) lost++;
                else if (!now.Drawn.Contains(asset.Id))
                    Add(KindOf(asset.Type) + " settings", AssetFiles.SplitName(asset.FileName).Name, asset.RelativePath + EngineInfo.MetaExtension, asset.Id, false, copy);
            }
            else
            {
                // Pictures say nothing about where they were, so the name must fit exactly one.
                var fits = project.Assets.Assets.Where(a => string.Equals(a.FileName, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (fits.Count != 1) lost++;
                else if (!now.Drawn.Contains(fits[0].Id)) Add(KindOf(fits[0].Type), AssetFiles.SplitName(name).Name, fits[0].RelativePath, fits[0].Id, false, copy);
            }
        }

        foreach (var file in FilesIn(Path.Combine(project.BackupPath, DeletedFolder), deep: false))
            if (DeletedName().Match(Path.GetFileName(file)) is { Success: true } m && TimeOf(m.Groups["time"].Value, m.Groups["ms"].Success ? DeletedTime : "yyyyMMdd-HHmmss", utc: false) is { } time
                && DocumentType(m.Groups["name"].Value) is { } type)
                AddDocument(type, m.Groups["name"].Value, null, new BackupCopy(file, time, true));

        var trash = Path.Combine(project.InternalPath, AssetFiles.TrashFolder);
        foreach (var file in FilesIn(trash, deep: true))
        {
            var rel = ProjectPaths.ToRelative(trash, file);
            int cut = rel.IndexOf('/');
            if (cut < 0 || TimeOf(rel[..cut], "yyyyMMdd-HHmmss-fff", utc: false) is not { } time) continue;
            var place = rel[(cut + 1)..];
            if (place.EndsWith(EngineInfo.MetaExtension, StringComparison.OrdinalIgnoreCase) && File.Exists(file[..^EngineInfo.MetaExtension.Length])) continue; // goes with its file
            if (DocumentType(place) is { } type) { AddDocument(type, Path.GetFileName(place), place, new BackupCopy(file, time, true)); continue; }
            var meta = file + EngineInfo.MetaExtension;
            var id = File.Exists(meta) ? ReadHead(meta).Id : null;
            var here = project.Assets.Get(id);
            if (here is not null && now.Drawn.Contains(here.Id)) continue;
            Add(KindOf(AssetDatabase.TypeForExtension(place)), AssetFiles.SplitName(Path.GetFileName(place)).Name, here?.RelativePath ?? place, id, here is null, new BackupCopy(file, time, true, File.Exists(meta) ? meta : null));
        }

        unmatched = lost;
        return items.Values.Select(i => new BackupItem(i.Kind, i.Name, i.Target, i.Id, i.Deleted, i.Copies.OrderByDescending(Order).ToList()))
            .OrderBy(i => i.Deleted).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Kind, StringComparer.Ordinal).ToList();
    }

    /// <summary>Where a workspace keeps a file that it deletes. Nothing is there yet.</summary>
    public static string PathForDeleted(GameProject project, string file)
    {
        for (var time = DateTime.Now; ; time = time.AddMilliseconds(1))
        {
            var path = Path.Combine(project.BackupPath, DeletedFolder, $"{time.ToString(DeletedTime, CultureInfo.InvariantCulture)}-{Path.GetFileName(file)}");
            if (!File.Exists(path)) return path;
        }
    }

    /// <summary>Up to version 0.12 deleted files were dated to the second. Deleting came after the saves of that second.</summary>
    private static DateTime Order(BackupCopy copy) =>
        copy.FromTrash && copy.SavedUtc.Ticks % TimeSpan.TicksPerSecond == 0 ? copy.SavedUtc.AddMilliseconds(999) : copy.SavedUtc;

    /// <summary>What is in a copy, in plain words, compared with the project as it is saved now.</summary>
    public static string Describe(GameProject project, BackupItem item, BackupCopy copy)
    {
        try
        {
            if (item.IsDrawing || !IsJson(item)) return SizeText(new FileInfo(copy.File).Length);
            var text = ReadText(item, copy, project);
            if (item.Target.EndsWith(BlockScriptDocument.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                int blocks = BlockScriptDocument.Deserialize(text, new IssueList())?.AllNodes().Count() ?? 0;
                return Count(blocks, "block");
            }
            var then = Objects(text);
            if (then is null) return SizeText(new FileInfo(copy.File).Length);
            var about = Count(then.Count, "object") + (then.Count > 0 ? ": " + Names(then.Values) : "");
            var file = project.FullPath(item.Target);
            if (item.Deleted || !File.Exists(file) || Objects(SafeFile.ReadAllTextLimited(file)) is not { } here) return about;
            var back = then.Where(o => !here.ContainsKey(o.Key)).Select(o => o.Value).ToList();
            var gone = here.Where(o => !then.ContainsKey(o.Key)).Select(o => o.Value).ToList();
            if (back.Count > 0) about += $"\nComes back: {Names(back)}";
            if (gone.Count > 0) about += $"\nNot in this version: {Names(gone)}";
            return about;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return ex.Message; }
    }

    // ------------------------------------------------------------------------------------------------ restoring

    /// <summary>
    /// Puts a copy back and returns its project-relative path. The version that is there now becomes a backup. Something that was
    /// deleted comes back to its place, or next to a file that is there by now. It keeps the name it has now, because blocks find
    /// scenes and effects by name. Reads the project again afterwards; open editors must do the same.
    /// </summary>
    /// <exception cref="InvalidDataException">The copy is damaged or was made with a newer version. Nothing was changed.</exception>
    public static string Restore(GameProject project, BackupItem item, BackupCopy copy)
    {
        var target = TargetOf(project, item);
        var full = project.FullPath(target);
        // Read first: writing makes a new backup, which can push out the oldest one.
        if (IsJson(item)) SafeFile.WriteAllText(full, item.IsDrawing ? ReadText(item, copy, project) : ReadText(item, copy, project, keepName: true), project.BackupPath);
        else
        {
            var bytes = File.ReadAllBytes(copy.File);
            if (bytes.Length == 0) throw new InvalidDataException("This copy is empty, so it can't be restored.");
            SafeFile.WriteAllBytes(full, bytes, project.BackupPath);
            if (item.Deleted && copy.Meta is { } meta) SafeFile.WriteAllBytes(full + EngineInfo.MetaExtension, File.ReadAllBytes(meta), project.BackupPath);
        }
        if (item.Deleted) Forget(project, copy);
        project.RefreshScenes(new IssueList());
        project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        return target;
    }

    /// <summary>Where a restored copy goes, relative to the project.</summary>
    public static string TargetOf(GameProject project, BackupItem item)
    {
        if (!item.Deleted) return item.Target;
        if (item.Id is not null && (project.Assets.Get(item.Id)?.RelativePath ?? project.FindScene(item.Id)?.RelativePath) is { } there)
            throw new InvalidDataException($"'{item.Name}' is already in the project: {there}.");
        _ = project.FullPath(item.Target); // must be inside the project
        var folder = Path.GetDirectoryName(item.Target)?.Replace('\\', '/') is { Length: > 0 } f ? f + "/" : "";
        var (name, ending) = AssetFiles.SplitName(Path.GetFileName(item.Target));
        var target = item.Target;
        for (int i = 2; File.Exists(project.FullPath(target)) || File.Exists(project.FullPath(target + EngineInfo.MetaExtension)); i++) target = $"{folder}{name} {i}{ending}";
        return target;
    }

    /// <summary>The text of a copy, checked so that it can be used.</summary>
    /// <exception cref="InvalidDataException">The copy is damaged or was made with a newer version.</exception>
    public static string ReadText(BackupItem item, BackupCopy copy, GameProject project, bool keepName = false)
    {
        const string damaged = "This copy is damaged, so it can't be restored. Choose another one.";
        var text = SafeFile.ReadAllTextLimited(copy.File, item.IsDrawing ? DrawingLibrary.MaxFileBytes : EngineInfo.MaxJsonFileBytes);
        if (NewerFiles.FormatOf(copy.File) > (item.Target == InputMap.FileRelativePath ? InputMap.FormatVersion
                : item.Target.EndsWith(Animation.AnimationClip.FileExtension, StringComparison.OrdinalIgnoreCase) ? Animation.AnimationClip.FormatVersion : EngineInfo.FormatVersion))
            throw new InvalidDataException($"This copy was made with a newer version of {EngineInfo.ProductName}, so it can't be restored here.");
        if (item.IsDrawing) return DrawingFormat.Deserialize(text, new IssueList()) is null ? throw new InvalidDataException(damaged) : text;
        if (Json.ParseObject(text, new IssueList()) is not { } root) throw new InvalidDataException(damaged);
        if (!keepName || item.Id is null || root["name"] is not JsonValue old || !old.TryGetValue<string>(out var was)) return text;
        var name = item.IsScene && item.Deleted ? SceneFiles.FreeName(project, was) : item.Deleted ? was : item.Name;
        if (name == was) return text;
        root["name"] = name;
        return Json.Format(root);
    }

    /// <summary>Takes a copy out of the trash after it was put back. Copies that saving made stay.</summary>
    public static void Forget(GameProject project, BackupCopy copy)
    {
        if (!copy.FromTrash) return;
        try
        {
            File.Delete(copy.File);
            if (copy.Meta is not null) File.Delete(copy.Meta);
            var root = Path.GetFullPath(project.InternalPath) + Path.DirectorySeparatorChar;
            for (var dir = Path.GetDirectoryName(Path.GetFullPath(copy.File)); dir is not null && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                 && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir)) Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // it is back; a copy too many does no harm
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>The project's files as they are now.</summary>
    private sealed class Now
    {
        public readonly Dictionary<(string Suffix, string Id), (string Name, string Path)> ById = new();
        /// <summary>Files without an id, which means that they are damaged.</summary>
        public readonly List<string> Unreadable = [];
        /// <summary>Pictures made from drawings. They come back with their drawing.</summary>
        public readonly HashSet<string> Drawn = new(StringComparer.Ordinal);

        public Now(GameProject project)
        {
            foreach (var (folder, suffix, _) in Documents)
            foreach (var file in FilesIn(Path.Combine(project.RootPath, folder), deep: true).Where(f => f.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
            {
                var rel = ProjectPaths.ToRelative(project.RootPath, file);
                var head = ReadHead(file, checkAll: suffix != Drawing.FileExtension);
                if (head.Id is null) Unreadable.Add(rel);
                else ById.TryAdd((suffix, head.Id), (head.Name ?? AssetFiles.SplitName(Path.GetFileName(file)).Name, rel));
            }
            foreach (var (_, full) in DrawingLibrary.Files(project.RootPath))
                if (DrawingLibrary.ReadHeader(full) is { } h) Drawn.Add(h.Texture);
        }
    }

    private static (string Folder, string Suffix, string Kind)? DocumentType(string file)
    {
        foreach (var type in Documents) if (file.EndsWith(type.Suffix, StringComparison.OrdinalIgnoreCase)) return type;
        return null;
    }

    private static bool IsJson(BackupItem item) => item.IsProjectFile || item.Target == InputMap.FileRelativePath || DocumentType(item.Target) is not null || item.Target.EndsWith(EngineInfo.MetaExtension, StringComparison.OrdinalIgnoreCase);

    private static string KindOf(AssetType type) => type switch
    {
        AssetType.Texture => "Picture", AssetType.Audio => "Sound", AssetType.Font => "Font", AssetType.Model => "3D model", _ => "File",
    };

    private static DateTime? TimeOf(string text, string format, bool utc) =>
        DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, utc ? DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal : DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;

    private static List<string> FilesIn(string folder, bool deep)
    {
        try
        {
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists || dir.LinkTarget is not null) return [];
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = true, MaxRecursionDepth = 16, AttributesToSkip = FileAttributes.ReparsePoint }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The id and name of a document, usually from its start only. With <paramref name="checkAll"/> nothing is returned when a later part can't be read.</summary>
    private static (string? Id, string? Name) ReadHead(string file, bool checkAll = false)
    {
        try
        {
            using var stream = SafeFile.OpenShared(file);
            if (!checkAll && stream.Length > HeadBytes)
            {
                var start = new byte[HeadBytes];
                stream.ReadExactly(start);
                if (Parse(start, false) is { Id: not null, Name: not null } head) return (head.Id, head.Name);
                stream.Position = 0;
            }
            if (stream.Length > EngineInfo.MaxJsonFileBytes) return default;
            var all = new byte[(int)stream.Length];
            stream.ReadExactly(all);
            return Parse(all, true) is { } h ? (h.Id, h.Name) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }

        static (string? Id, string? Name)? Parse(ReadOnlySpan<byte> json, bool whole)
        {
            if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[3..];
            var reader = new Utf8JsonReader(json, whole, new JsonReaderState(new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = EngineInfo.MaxJsonDepth }));
            string? id = null, name = null;
            try
            {
                while (reader.Read())
                {
                    if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName) continue;
                    bool isId = reader.ValueTextEquals("id"u8), isName = reader.ValueTextEquals("name"u8);
                    if (!reader.Read()) break;
                    if (reader.TokenType != JsonTokenType.String) continue;
                    if (isId) id = reader.GetString();
                    else if (isName) name = reader.GetString();
                }
            }
            catch (JsonException) { return null; }
            return (Ids.IsValid(id) ? id : null, name);
        }
    }

    private static Dictionary<string, string>? Objects(string text)
    {
        if (Json.ParseObject(text, new IssueList())?["objects"] is not JsonArray list) return null;
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var o in list.OfType<JsonObject>())
            if (o["id"] is JsonValue i && i.TryGetValue<string>(out var id)) found[id] = o["name"] is JsonValue n && n.TryGetValue<string>(out var name) ? name : id;
        return found;
    }

    private static string Names(IReadOnlyCollection<string> names) => string.Join(", ", names.Take(8)) + (names.Count > 8 ? $" and {names.Count - 8} more" : "");
    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
    private static string SizeText(long bytes) => bytes < 1024 ? $"{bytes} bytes" : bytes < 1024 * 1024 ? $"{bytes / 1024} KB" : $"{bytes / 1024.0 / 1024:0.#} MB";
}
