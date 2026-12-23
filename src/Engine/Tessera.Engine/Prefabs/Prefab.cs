using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Prefabs;

/// <summary>Issue codes for prefabs (TS22xx).</summary>
public static class PrefabIssueCodes
{
    /// <summary>The prefab file cannot be read or is not a valid prefab.</summary>
    public const string InvalidPrefab = "TS2201";
    /// <summary>Two prefabs have the same id.</summary>
    public const string DuplicatePrefab = "TS2202";
    /// <summary>A scene object is a copy of a prefab that does not exist. The object is kept as it is.</summary>
    public const string PrefabMissing = "TS2203";
    /// <summary>A prefab must have exactly one top object; the others must be its children.</summary>
    public const string PrefabStructure = "TS2204";
}

/// <summary>
/// Links an object to the prefab it was copied from. Written in the scene as
/// <c>"prefab": { "id": "&lt;prefab id&gt;", "object": "&lt;object id inside the prefab&gt;", "overrides": [...], "added": [...] }</c>.
/// <see cref="Overrides"/> lists what was changed on this copy, so a change to the prefab does not undo it:
/// <c>"name"</c>, <c>"active"</c>, <c>"tag"</c>, <c>"SpriteRenderer.color"</c> (a second component of a type is
/// <c>"VisualScript#1.script"</c>), <c>"-SpriteRenderer"</c> (removed here) and, on the top object only,
/// <c>"-object:&lt;id&gt;"</c> (a child removed here). <see cref="Added"/> holds ids of components added to this copy only.
/// </summary>
public sealed class PrefabLink
{
    public PrefabLink(string prefabId, string objectId)
    {
        PrefabId = prefabId;
        ObjectId = objectId;
    }

    public string PrefabId { get; set; }
    /// <summary>Id of the matching object inside the prefab.</summary>
    public string ObjectId { get; set; }
    public SortedSet<string> Overrides { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Added { get; } = new(StringComparer.Ordinal);

    private static readonly string[] Keys = ["id", "object", "overrides", "added"];

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["id"] = PrefabId, ["object"] = ObjectId };
        if (Overrides.Count > 0) json["overrides"] = new JsonArray(Overrides.Select(o => (JsonNode)o).ToArray());
        if (Added.Count > 0) json["added"] = new JsonArray(Added.Select(o => (JsonNode)o).ToArray());
        return json;
    }

    /// <summary>Reads a link. Returns null (with an issue) when it is unusable; the object then loads as a normal object.</summary>
    public static PrefabLink? FromJson(JsonNode node, string path, IssueList issues)
    {
        if (node is not JsonObject obj)
        {
            issues.Error(IssueCodes.WrongType, $"\"prefab\" must be an object, but got {Json.Describe(node)}.", path,
                "Write \"prefab\": { \"id\": \"<prefab id>\", \"object\": \"<object id inside the prefab>\" }, or remove it.");
            return null;
        }
        Json.CheckUnknownKeys(obj, Keys, path, issues, "prefab link");
        var id = Json.ReadId(obj, "id", path, issues, required: true);
        var objectId = Json.ReadId(obj, "object", path, issues, required: true);
        if (id is null || objectId is null) return null;
        var link = new PrefabLink(id, objectId);
        ReadList(obj, "overrides", link.Overrides);
        ReadList(obj, "added", link.Added);
        return link;

        void ReadList(JsonObject o, string key, SortedSet<string> into)
        {
            if (!o.TryGetPropertyValue(key, out var n) || n is null) return;
            if (n is not JsonArray a)
            {
                issues.Error(IssueCodes.WrongType, $"\"{key}\" must be an array of strings.", $"{path}.{key}");
                return;
            }
            foreach (var item in a)
                if (item is JsonValue v && v.TryGetValue<string>(out var s) && s.Length is > 0 and <= 200) into.Add(s);
                else issues.Error(IssueCodes.WrongType, $"Each entry of \"{key}\" must be a short string.", $"{path}.{key}");
        }
    }

    public PrefabLink Clone()
    {
        var copy = new PrefabLink(PrefabId, ObjectId);
        copy.Overrides.UnionWith(Overrides);
        copy.Added.UnionWith(Added);
        return copy;
    }
}

/// <summary>
/// A reusable object with its children, stored in <c>Prefabs/&lt;Name&gt;.prefab.json</c>. Copies placed in scenes stay
/// linked to it (<see cref="PrefabLink"/>): changing the prefab changes every copy, except what was changed on a copy.
/// </summary>
public sealed class Prefab
{
    public const string Folder = "Prefabs";
    public const string FileExtension = ".prefab.json";
    private static readonly string[] Keys = ["formatVersion", "id", "name", "objects"];

    public Prefab(string name, string? id = null)
    {
        Id = id ?? Ids.New();
        Name = name;
        Content = new Scene(name, Id);
    }

    public string Id { get; }
    public string Name { get; set; }
    /// <summary>The prefab's objects. The first top-level object is the prefab's top object.</summary>
    public Scene Content { get; private set; }
    /// <summary>Project-relative file path once loaded or saved.</summary>
    public string? RelativePath { get; set; }

    /// <summary>The top object (null only for a broken file).</summary>
    public GameObject? Root => Content.Roots.FirstOrDefault();

    /// <summary>Replaces the objects (used when changes of a copy are applied to the prefab).</summary>
    public void SetContent(IEnumerable<GameObject> objects)
    {
        var content = new Scene(Name, Id);
        foreach (var o in objects) content.AddRaw(o, o.ParentId);
        // What could not be read in the prefab's file stays with it.
        content.Kept = Content.Kept;
        foreach (var o in content.Objects)
        {
            if (Content.Find(o.Id) is not { } old) continue;
            o.Kept ??= old.Kept;
            foreach (var c in o.Components.Where(c => c.Kept is null))
                c.Kept = old.Components.Where(b => b.TypeName == c.TypeName).ElementAtOrDefault(o.Components.Where(b => b.TypeName == c.TypeName).TakeWhile(b => b != c).Count())?.Kept;
        }
        Content = content;
    }

    public string Serialize(SceneSerializer? serializer = null)
    {
        serializer ??= new SceneSerializer();
        var objects = new JsonArray();
        foreach (var o in Content.Objects) objects.Add(serializer.ObjectToJson(o));
        var json = new JsonObject
        {
            ["formatVersion"] = EngineInfo.FormatVersion,
            ["id"] = Id,
            ["name"] = Name,
            ["objects"] = objects,
        };
        Content.Kept?.WriteTo(json);
        return Json.Format(json);
    }

    /// <summary>Reads a prefab file. Returns null only when the file cannot be used at all (bad JSON, no id, newer format).</summary>
    public static Prefab? Deserialize(string text, IssueList issues, SceneSerializer? serializer = null)
    {
        var root = Json.ParseObject(text, issues);
        if (root is null || !FormatMigrations.Migrate(DocumentKind.Prefab, root, issues, out _)) return null;
        int first = issues.Items.Count;
        Json.CheckUnknownKeys(root, Keys, "", issues, "prefab");
        var id = Json.ReadId(root, "id", "", issues, required: true);
        if (id is null) return null;
        var name = Json.ReadString(root, "name", "", issues, required: false, fallback: "Prefab") ?? "Prefab";
        var prefab = new Prefab(name, id);

        if (root["objects"] is not JsonArray objs || objs.Count == 0)
        {
            issues.Error(PrefabIssueCodes.PrefabStructure, "A prefab needs \"objects\": an array with at least one object.", "objects",
                "Make prefabs in the editor: right-click an object in the Hierarchy and choose Make Prefab.");
            Collect();
            return prefab;
        }
        serializer ??= new SceneSerializer();
        // Prefabs inside prefabs are not supported; the objects are plain parts of this one.
        serializer.ReadObjects(objs, prefab.Content, issues, "prefab", obj => obj.Prefab = null);
        Collect();
        foreach (var o in prefab.Content.Objects)
            if (o.ParentId is not null && prefab.Content.Find(o.ParentId) is null)
            {
                issues.Error(PrefabIssueCodes.PrefabStructure, $"Object '{o.Name}' has parent '{o.ParentId}', which is not in this prefab.", null,
                    "Set \"parent\" to the id of an object in this prefab.");
                SceneSerializer.DropParent(o);
            }
        var roots = prefab.Content.Roots.ToList();
        if (roots.Count > 1)
            issues.Error(PrefabIssueCodes.PrefabStructure,
                $"A prefab has one top object, but this one has {roots.Count} ({string.Join(", ", roots.Select(r => $"'{r.Name}'"))}). Only '{roots[0].Name}' is used.",
                "objects", "Make the other objects children of the first one.");
        return prefab;

        void Collect() => prefab.Content.Kept = KeptJson.Collect(root, "", Keys, ["objects"], issues, first, () => JsonNode.Parse(prefab.Serialize(serializer))!.AsObject(), prefab.Content.Kept);
    }

    /// <summary>
    /// Adds a copy of a prefab to a playing scene at a world position, like the "add prefab" block. Finds the prefab by
    /// name (or id) in the project. Returns the new top object, or null when there is no such prefab.
    /// </summary>
    public static GameObject? Spawn(Scene scene, string prefab, float x, float y) => Spawn(scene, prefab, new Vector3(x, y, float.NaN));

    /// <summary>Like <see cref="Spawn(Scene, string, float, float)"/>, at a place in 3D. A z that is not a number keeps the prefab's own depth.</summary>
    public static GameObject? Spawn(Scene scene, string prefab, Vector3 position)
    {
        if (scene.Services is not { } game) return null;
        if (PrefabLibrary.For(game).Find(prefab) is not { } p) return null;
        if (scene.Objects.Count >= PrefabSync.MaxObjects)
        {
            Debugging.Log.Warn("prefab", $"The scene already has {PrefabSync.MaxObjects} objects; no more copies of '{p.Name}' are made.");
            return null;
        }
        return PrefabSync.InstantiateAt(p, scene, null, position);
    }
}

/// <summary>The project's prefabs (<c>Prefabs/**/*.prefab.json</c>), indexed as <see cref="AssetType.Prefab"/> assets.</summary>
public sealed class PrefabLibrary
{
    public const int MaxFiles = 4096;
    public const long MaxFileBytes = 8 * 1024 * 1024;
    private readonly Dictionary<string, Prefab> _byId = new(StringComparer.Ordinal);

    public static readonly AssetDatabase.DocumentIndexer Indexer = Index;

    public IReadOnlyCollection<Prefab> All => _byId.Values;

    public Prefab? Get(string? id) => id is null ? null : _byId.GetValueOrDefault(id);

    /// <summary>Finds a prefab by id, then by name, then by file name (case is ignored for names).</summary>
    public Prefab? Find(string? nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return null;
        var key = nameOrId.Trim();
        return Get(key)
               ?? _byId.Values.OrderBy(p => p.RelativePath, StringComparer.OrdinalIgnoreCase).FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
               ?? _byId.Values.FirstOrDefault(p => p.RelativePath is { } r && string.Equals(Path.GetFileName(r)[..^Prefab.FileExtension.Length], key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds or replaces a prefab in this library (does not write a file).</summary>
    public void Put(Prefab p) => _byId[p.Id] = p;

    public void Remove(string id) => _byId.Remove(id);

    /// <summary>Loads every prefab of a project. Problems inside files go to <paramref name="issues"/>.</summary>
    public static PrefabLibrary Load(string projectRoot, IssueList issues, IReadOnlySet<string>? scriptComponents = null)
    {
        var lib = new PrefabLibrary();
        var serializer = new SceneSerializer(null, scriptComponents);
        var saved = issues.CurrentFile;
        foreach (var (file, rel) in Files(projectRoot))
        {
            issues.CurrentFile = rel;
            if (Read(file, issues, serializer) is not { } p) continue;
            p.RelativePath = rel;
            if (lib._byId.TryGetValue(p.Id, out var other))
            {
                issues.Error(PrefabIssueCodes.DuplicatePrefab, $"Prefab id '{p.Id}' is also used by '{other.RelativePath}'; this file is ignored.", "id",
                    "Give each prefab a unique id.");
                continue;
            }
            lib._byId[p.Id] = p;
        }
        issues.CurrentFile = saved;
        return lib;
    }

    /// <summary>The library registered as a runtime service, or loaded from the project on first use.</summary>
    public static PrefabLibrary For(GameServices game)
    {
        var lib = game.Get<PrefabLibrary>();
        if (lib is null)
        {
            lib = game.ProjectRoot is { } root ? Load(root, new IssueList(), Scripting.ScriptDeclarations.ComponentNames(root)) : new PrefabLibrary();
            game.Register(lib);
        }
        return lib;
    }

    /// <summary>
    /// Writes a prefab to <c>Prefabs/</c> (atomically, with a backup of the old file). A new prefab gets a file named
    /// after it that does not exist yet. Returns the project-relative path.
    /// </summary>
    public string Save(Prefab prefab, GameProject project)
    {
        var rel = prefab.RelativePath;
        if (rel is null)
        {
            var name = GameProject.SafeFileName(prefab.Name);
            rel = $"{Prefab.Folder}/{name}{Prefab.FileExtension}";
            for (int i = 1; File.Exists(project.FullPath(rel)); i++) rel = $"{Prefab.Folder}/{name}_{i}{Prefab.FileExtension}";
        }
        var full = project.FullPath(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        SafeFile.WriteAllText(full, prefab.Serialize(), project.BackupPath);
        prefab.RelativePath = rel;
        Put(prefab);
        return rel;
    }

    /// <summary>Checks the contents of every prefab like a scene: components, images and other references.</summary>
    public static void ValidateProject(GameProject project, IssueList issues, ComponentRegistry? registry = null)
    {
        var lib = Load(project.RootPath, issues, project.ScriptComponentNames);
        foreach (var p in lib.All)
            if (p.RelativePath is { } rel) ProjectValidator.ValidateSceneContent(p.Content, rel, project.Assets, issues, registry);
        issues.CurrentFile = null;
    }

    private static Prefab? Read(string file, IssueList issues, SceneSerializer serializer)
    {
        try
        {
            var info = new FileInfo(file);
            if (info.LinkTarget is not null) return null; // never follow links out of the project
            if (info.Length > MaxFileBytes) { issues.Error(PrefabIssueCodes.InvalidPrefab, "The prefab file is larger than 8 MB."); return null; }
            return Prefab.Deserialize(File.ReadAllText(file), issues, serializer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Error(PrefabIssueCodes.InvalidPrefab, $"Cannot read the prefab: {ex.Message}");
            return null;
        }
    }

    /// <summary>Indexes prefabs by reading only their id, so opening a project stays fast.</summary>
    private static IEnumerable<AssetEntry> Index(string projectRoot, IssueList issues)
    {
        foreach (var (file, rel) in Files(projectRoot))
        {
            string? id = null;
            try
            {
                if (new FileInfo(file).Length <= MaxFileBytes && Json.ParseObject(File.ReadAllText(file), new IssueList()) is { } root
                    && root["id"] is JsonValue v && v.TryGetValue<string>(out var s) && Ids.IsValid(s)) id = s;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* reported by validation */ }
            if (id is null)
            {
                issues.CurrentFile = rel;
                issues.Error(PrefabIssueCodes.InvalidPrefab, "This prefab file has no valid \"id\", so it cannot be used.", "id",
                    "Restore the file from Prefabs/ backups (.tessera/backups) or make the prefab again.");
                issues.CurrentFile = null;
                continue;
            }
            yield return new AssetEntry(id, AssetType.Prefab, rel, file, new AssetMeta { Id = id, Type = AssetType.Prefab });
        }
    }

    private static IEnumerable<(string File, string Relative)> Files(string projectRoot)
    {
        string root;
        try { root = Path.GetFullPath(projectRoot); }
        catch (Exception) { yield break; }
        var dir = ProjectPaths.ResolveInside(root, Prefab.Folder);
        if (dir is null || !Directory.Exists(dir)) yield break;
        List<string> files;
        try
        {
            if (new DirectoryInfo(dir).LinkTarget is not null) yield break;
            files = Directory.EnumerateFiles(dir, "*" + Prefab.FileExtension, new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 16,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            }).Where(f => !f.Contains(".tmp-", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var f in files) yield return (f, ProjectPaths.ToRelative(root, f));
    }
}
