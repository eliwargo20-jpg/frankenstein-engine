using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.AssetManagement;

/// <summary>Kind of asset. Determines which importer handles a file and which properties may reference it.</summary>
public enum AssetType
{
    Any, Texture, Audio, Model, Font, Other,
    /// <summary>Sprite animation clip document (Animations/*.anim.json). Indexed by the animation system, no .meta file.</summary>
    AnimationClip,
    /// <summary>Block script document (VisualScripts/*.blocks.json). Indexed by the visual scripting system, no .meta file.</summary>
    VisualScript,
    /// <summary>Material document (Materials/*.material.json). Indexed by the 3D renderer, no .meta file.</summary>
    Material,
    /// <summary>Particle effect document (Effects/*.effect.json). Indexed by the particle system, no .meta file.</summary>
    ParticleEffect,
    /// <summary>Prefab document (Prefabs/*.prefab.json): a reusable object with its children. No .meta file.</summary>
    Prefab,
    /// <summary>An editable drawing (Drawings/*.drawing.json). Its picture is a Texture of its own.</summary>
    Drawing,
}

/// <summary>Texture sampling filter.</summary>
public enum TextureFilter { Linear, Point }

/// <summary>
/// Contents of an asset's sidecar ".meta" file (e.g. "Assets/player.png.meta"). The id in the meta file is the
/// asset's stable identity: scenes reference assets by this id, so files can be renamed or moved together with their
/// meta file without breaking references.
/// </summary>
public sealed class AssetMeta
{
    public string Id { get; set; } = Ids.New();
    public AssetType Type { get; set; } = AssetType.Other;
    /// <summary>Texture: sampling filter. "Point" for pixel art.</summary>
    public TextureFilter Filter { get; set; } = TextureFilter.Linear;
    /// <summary>Texture: how many pixels make one world unit (used for native sprite size).</summary>
    public float PixelsPerUnit { get; set; } = 100f;
    /// <summary>Texture: sprite-sheet cell width in pixels (0 = not a sprite sheet).</summary>
    public int SliceWidth { get; set; }
    /// <summary>Texture: sprite-sheet cell height in pixels (0 = not a sprite sheet).</summary>
    public int SliceHeight { get; set; }
    /// <summary>Texture: pixels around the whole sheet before the first cell.</summary>
    public int SliceMargin { get; set; }
    /// <summary>Texture: pixels between cells.</summary>
    public int SliceSpacing { get; set; }

    /// <summary>Names of the frames, when the picture was made from a drawing. Empty for other pictures.</summary>
    public IReadOnlyList<string> Costumes { get; set; } = [];

    /// <summary>True when the texture is sliced into grid frames.</summary>
    public bool IsSpriteSheet => SliceWidth > 0 && SliceHeight > 0;

    /// <summary>What the file has that could not be read. Saving puts it back.</summary>
    private KeptJson? _kept;

    /// <summary>Takes over what could not be read from the settings these replace, so saving these doesn't lose it.</summary>
    public AssetMeta Replacing(AssetMeta? old)
    {
        _kept = old?._kept;
        return this;
    }

    private static readonly string[] Keys = ["formatVersion", "id", "type", "filter", "pixelsPerUnit", "slice", "costumes"];
    private static readonly string[] SliceKeys = ["width", "height", "margin", "spacing"];

    public string Serialize()
    {
        var json = ToJson();
        _kept?.WriteTo(json);
        return Json.Format(json);
    }

    private JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["formatVersion"] = EngineInfo.FormatVersion,
            ["id"] = Id,
            ["type"] = Type.ToString(),
        };
        if (Type == AssetType.Texture)
        {
            json["filter"] = Filter.ToString();
            json["pixelsPerUnit"] = Json.R(PixelsPerUnit);
            if (IsSpriteSheet)
                json["slice"] = new JsonObject { ["width"] = SliceWidth, ["height"] = SliceHeight, ["margin"] = SliceMargin, ["spacing"] = SliceSpacing };
            if (Costumes.Count > 0) json["costumes"] = new JsonArray(Costumes.Select(c => (JsonNode)c).ToArray());
        }
        return json;
    }

    public static AssetMeta? Deserialize(string text, IssueList issues)
    {
        var root = Json.ParseObject(text, issues);
        if (root is null || !FormatMigrations.Migrate(DocumentKind.AssetMeta, root, issues, out _)) return null;
        int first = issues.Items.Count;
        Json.CheckUnknownKeys(root, Keys, "", issues, "asset meta file");
        var id = Json.ReadId(root, "id", "", issues, required: true);
        if (id is null) return null;
        var meta = new AssetMeta { Id = id };
        var type = Json.ReadString(root, "type", "", issues, required: true);
        if (type is not null)
        {
            if (Enum.TryParse<AssetType>(type, true, out var t) && t is not (AssetType.Any or AssetType.AnimationClip or AssetType.VisualScript or AssetType.Material or AssetType.ParticleEffect or AssetType.Prefab or AssetType.Drawing) && Enum.IsDefined(t)) meta.Type = t;
            else if (string.Equals(type, nameof(AssetType.AnimationClip), StringComparison.OrdinalIgnoreCase) || string.Equals(type, nameof(AssetType.VisualScript), StringComparison.OrdinalIgnoreCase)
                     || string.Equals(type, nameof(AssetType.Material), StringComparison.OrdinalIgnoreCase) || string.Equals(type, nameof(AssetType.ParticleEffect), StringComparison.OrdinalIgnoreCase)
                     || string.Equals(type, nameof(AssetType.Prefab), StringComparison.OrdinalIgnoreCase) || string.Equals(type, nameof(AssetType.Drawing), StringComparison.OrdinalIgnoreCase))
                issues.Error(IssueCodes.InvalidValue, $"\"{type}\" is not a valid .meta asset type.", "type",
                    "Animation clips (Animations/*.anim.json) and block scripts (VisualScripts/*.blocks.json) are documents and need no .meta; use Texture, Audio, Model, Font or Other here.");
            else issues.Error(IssueCodes.InvalidValue, $"Unknown asset type \"{type}\".", "type", "Use Texture, Audio, Model, Font or Other.");
        }
        var filter = Json.ReadString(root, "filter", "", issues, required: false);
        if (filter is not null)
        {
            if (Enum.TryParse<TextureFilter>(filter, true, out var f)) meta.Filter = f;
            else issues.Error(IssueCodes.InvalidValue, $"Unknown filter \"{filter}\".", "filter", "Use \"Linear\" or \"Point\".");
        }
        if (root.TryGetPropertyValue("pixelsPerUnit", out var ppu) && ppu is not null)
        {
            if (Json.TryNumber(ppu, out var d) && d > 0 && float.IsFinite((float)d)) meta.PixelsPerUnit = (float)d;
            else issues.Error(IssueCodes.InvalidValue, "\"pixelsPerUnit\" must be a positive number.", "pixelsPerUnit", "Use e.g. 16 for 16x16 pixel art or 100 for high-resolution art.");
        }
        if (root.TryGetPropertyValue("slice", out var sliceNode) && sliceNode is not null)
        {
            if (sliceNode is JsonObject slice)
            {
                const string cellHint = "Use the cell size in pixels, a whole number from 1 to 16384 (e.g. 16).";
                const string gapHint = "Use a whole number of pixels from 0 to 16384 (0 when the cells touch).";
                Json.CheckUnknownKeys(slice, SliceKeys, "slice", issues, "slice settings");
                meta.SliceWidth = Json.ReadInt(slice, "width", "slice", issues, 0, 1, 16384, cellHint);
                meta.SliceHeight = Json.ReadInt(slice, "height", "slice", issues, 0, 1, 16384, cellHint);
                meta.SliceMargin = Json.ReadInt(slice, "margin", "slice", issues, 0, 0, 16384, gapHint);
                meta.SliceSpacing = Json.ReadInt(slice, "spacing", "slice", issues, 0, 0, 16384, gapHint);
                if (!meta.IsSpriteSheet)
                    issues.Error(IssueCodes.MissingField, "\"slice\" needs both \"width\" and \"height\" (cell size in pixels).", "slice",
                        "Write \"slice\": { \"width\": 16, \"height\": 16 } with your cell size, or remove \"slice\" if the image is not a sprite sheet.");
            }
            else issues.Error(IssueCodes.WrongType, $"\"slice\" must be an object, but got {Json.Describe(sliceNode)}.", "slice",
                "Write \"slice\": { \"width\": 16, \"height\": 16 } with your cell size, or remove \"slice\".");
        }
        if (root["costumes"] is { } names)
        {
            if (names is JsonArray list && list.All(n => n is JsonValue v && v.TryGetValue<string>(out _))) meta.Costumes = list.Select(n => n!.GetValue<string>()).ToList();
            else issues.Error(IssueCodes.WrongType, "\"costumes\" must be a list of names.", "costumes", "Saving the drawing in the editor writes this list; remove it if the picture has no drawing.");
        }
        meta._kept = KeptJson.Collect(root, "", Keys, [], issues, first, meta.ToJson);
        if (meta.Type != AssetType.Texture) // only pictures write their picture settings, and a type from a newer version may be one
            foreach (var key in new[] { "filter", "pixelsPerUnit", "slice", "costumes" })
                if (root[key] is { } setting) (meta._kept ??= new()).Keep(key, setting, null);
        return meta;
    }
}

/// <summary>An asset known to the database.</summary>
public sealed record AssetEntry(string Id, AssetType Type, string RelativePath, string FullPath, AssetMeta Meta)
{
    public string FileName => Path.GetFileName(RelativePath);
}

/// <summary>Describes an importer: which extensions map to which asset type. Plugins may add importers.</summary>
public sealed record AssetImporter(AssetType Type, IReadOnlyList<string> Extensions, string Description);

/// <summary>
/// Index of all assets in a project. Scans the Assets/ folder, reads each file's .meta, and resolves asset ids to
/// files. Also reports missing files, orphaned meta files and duplicate ids.
/// </summary>
public sealed class AssetDatabase
{
    /// <summary>Folder (relative to the project root) that holds imported assets.</summary>
    public const string AssetsFolder = "Assets";

    private static readonly List<AssetImporter> ImporterList =
    [
        new(AssetType.Texture, [".png", ".jpg", ".jpeg", ".bmp", ".tga"], "Images used as sprites and textures"),
        new(AssetType.Audio, [".wav", ".ogg", ".mp3", ".flac"], "Sound effects and music (AudioSource; .wav and .ogg play)"),
        new(AssetType.Model, [".gltf", ".glb", ".obj"], "3D models (MeshRenderer.model)"),
        new(AssetType.Font, [".ttf", ".otf"], "Fonts for texts in the game"),
    ];

    private readonly Dictionary<string, AssetEntry> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _frames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AssetEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public AssetDatabase(string projectRoot) => ProjectRoot = Path.GetFullPath(projectRoot);

    public string ProjectRoot { get; }
    public IReadOnlyCollection<AssetEntry> Assets => _byId.Values;

    /// <summary>Registered importers. Plugins can call <see cref="RegisterImporter"/>.</summary>
    public static IReadOnlyList<AssetImporter> Importers => ImporterList;

    public static void RegisterImporter(AssetImporter importer) => ImporterList.Add(importer);

    /// <summary>
    /// Indexes id-carrying documents outside Assets/ (e.g. Animations/*.anim.json) so they can be referenced through
    /// <see cref="Core.AssetRef"/> like files with .meta. Called with (projectRoot, issues); returns entries whose
    /// <see cref="AssetEntry.Meta"/> carries the id and type. Duplicate ids are reported by the database.
    /// </summary>
    public delegate IEnumerable<AssetEntry> DocumentIndexer(string projectRoot, IssueList issues);

    private static readonly List<DocumentIndexer> Indexers = [];

    /// <summary>
    /// Registers the engine's built-in document indexers (animation clips). Done here, not by the component registry,
    /// so every process (CLI validate/run, editor, tests) indexes clips no matter which subsystem is used first.
    /// </summary>
    static AssetDatabase()
    {
        Indexers.Add(Animation.AnimationLibrary.Indexer);
        Indexers.Add(VisualScripting.VisualScriptLibrary.Indexer);
        Indexers.Add(Rendering3D.MaterialLibrary.Indexer);
        Indexers.Add(Particles.ParticleEffectLibrary.Indexer);
        Indexers.Add(Prefabs.PrefabLibrary.Indexer);
        Indexers.Add(Drawings.DrawingLibrary.Indexer);
    }

    /// <summary>Registers a document indexer (idempotent per delegate).</summary>
    public static void RegisterDocumentIndexer(DocumentIndexer indexer)
    {
        lock (Indexers) if (!Indexers.Contains(indexer)) Indexers.Add(indexer);
    }

    /// <summary>Asset type for a file extension, or <see cref="AssetType.Other"/>.</summary>
    public static AssetType TypeForExtension(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ImporterList.FirstOrDefault(i => i.Extensions.Contains(ext))?.Type ?? AssetType.Other;
    }

    public AssetEntry? Get(string? id) => id is null ? null : _byId.GetValueOrDefault(id);
    public AssetEntry? GetByPath(string relativePath) => _byPath.GetValueOrDefault(relativePath.Replace('\\', '/'));

    /// <summary>How many costumes or frames a picture has. 1 for a picture that is not cut.</summary>
    public int FrameCount(string? id)
    {
        if (Get(id) is not { Type: AssetType.Texture } a) return 0;
        if (_frames.TryGetValue(a.Id, out var known)) return known;
        return _frames[a.Id] = !a.Meta.IsSpriteSheet ? 1 : a.Meta.Costumes.Count > 0 ? a.Meta.Costumes.Count
            : ImageInfo.TryGetSize(a.FullPath, out var w, out var h) ? Math.Max(1, Rendering2D.SpriteSheet.FrameCount(a.Meta, w, h)) : 1;
    }

    /// <summary>
    /// Re-scans the Assets folder. When <paramref name="createMissingMeta"/> is true, files without a .meta get one
    /// (with a new id); otherwise they are reported as warnings.
    /// </summary>
    public void Refresh(IssueList issues, bool createMissingMeta)
    {
        // Built-in modules (e.g. the animation clip indexer) register their document indexers while the default
        // component registry is built. Make sure that has happened before indexing: a fresh CLI process may open a
        // project before anything else touches the registry.
        _ = EntityComponentSystem.ComponentRegistry.Default;
        _byId.Clear();
        _byPath.Clear();
        _frames.Clear();
        ScanAssetsFolder(issues, createMissingMeta);

        DocumentIndexer[] indexers;
        lock (Indexers) indexers = Indexers.ToArray();
        foreach (var indexer in indexers)
        foreach (var entry in indexer(ProjectRoot, issues))
        {
            if (_byId.TryGetValue(entry.Id, out var existing))
            {
                issues.CurrentFile = entry.RelativePath;
                issues.Error(IssueCodes.DuplicateAssetId, $"Id '{entry.Id}' is also used by '{existing.RelativePath}'.", "id", "Give it a unique id.");
                continue;
            }
            _byId[entry.Id] = entry;
            _byPath[entry.RelativePath] = entry;
        }
        issues.CurrentFile = null;
    }

    private void ScanAssetsFolder(IssueList issues, bool createMissingMeta)
    {
        var dir = Path.Combine(ProjectRoot, AssetsFolder);
        if (!Directory.Exists(dir)) return;

        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => !IsHidden(f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var fileSet = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var rel = ProjectPaths.ToRelative(ProjectRoot, file);
            if (file.EndsWith(EngineInfo.MetaExtension, StringComparison.OrdinalIgnoreCase))
            {
                var assetFile = file[..^EngineInfo.MetaExtension.Length];
                if (!fileSet.Contains(assetFile))
                {
                    issues.CurrentFile = rel;
                    issues.Error(IssueCodes.MetaWithoutFile, $"Meta file has no matching asset file '{Path.GetFileName(assetFile)}' (missing asset).", null,
                        "Restore the asset file, or delete this .meta file if the asset was removed on purpose.");
                }
                continue;
            }

            var metaPath = file + EngineInfo.MetaExtension;
            AssetMeta? meta;
            if (!File.Exists(metaPath))
            {
                if (!createMissingMeta)
                {
                    issues.CurrentFile = rel;
                    issues.Warning(IssueCodes.FileWithoutMeta, "Asset file has no .meta file, so it has no stable id and cannot be referenced.", null,
                        $"Run 'tessera import' on it, or create '{Path.GetFileName(metaPath)}' with {{ \"formatVersion\": 1, \"id\": \"<unique id>\", \"type\": \"{TypeForExtension(file)}\" }}.");
                    continue;
                }
                meta = new AssetMeta { Type = TypeForExtension(file) };
                SafeFile.WriteAllText(metaPath, meta.Serialize());
            }
            else
            {
                issues.CurrentFile = rel + EngineInfo.MetaExtension;
                try { meta = AssetMeta.Deserialize(SafeFile.ReadAllTextLimited(metaPath), issues); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    issues.Error(IssueCodes.FileUnreadable, $"Meta file could not be read: {ex.Message}", null, "Check that the file exists, is not locked and is a small text file.");
                    continue;
                }
                if (meta is null) continue;
                var expected = TypeForExtension(file);
                if (expected != AssetType.Other && meta.Type != expected)
                    issues.Warning(IssueCodes.AssetTypeMismatch, $"Meta says type {meta.Type} but the file extension suggests {expected}.", "type",
                        $"Set \"type\": \"{expected}\".");
            }

            if (_byId.TryGetValue(meta.Id, out var existing))
            {
                issues.CurrentFile = rel + EngineInfo.MetaExtension;
                issues.Error(IssueCodes.DuplicateAssetId, $"Asset id '{meta.Id}' is also used by '{existing.RelativePath}'.", "id",
                    "Give this asset a new unique id (and update references to it).");
                continue;
            }
            var entry = new AssetEntry(meta.Id, meta.Type, rel, file, meta);
            _byId[meta.Id] = entry;
            _byPath[rel] = entry;
        }
        issues.CurrentFile = null;
    }

    /// <summary>
    /// Copies an external file into the project's Assets folder (optionally a subfolder) and creates its .meta file.
    /// Returns the new entry. Existing files are never overwritten; a numbered name is chosen instead. A model that needs files
    /// next to it gets a folder of its own with them, because the model finds them by their names.
    /// </summary>
    public AssetEntry Import(string sourceFile, string? subfolder = null, AssetType? type = null)
    {
        if (!File.Exists(sourceFile)) throw new FileNotFoundException($"File '{sourceFile}' does not exist.", sourceFile);
        if ((type ?? TypeForExtension(sourceFile)) == AssetType.Audio && !Audio.Sounds.CanPlay(sourceFile))
            throw new ArgumentException($"The game only plays .wav and .ogg sounds. {Audio.Sounds.ConvertHint}");
        var targetDir = Path.Combine(ProjectRoot, AssetsFolder);
        if (!string.IsNullOrWhiteSpace(subfolder))
        {
            targetDir = ProjectPaths.ResolveInside(targetDir, subfolder)
                        ?? throw new ArgumentException($"Subfolder '{subfolder}' must be a relative path inside Assets/.");
        }
        Directory.CreateDirectory(targetDir);

        var name = Path.GetFileNameWithoutExtension(sourceFile);
        var ext = Path.GetExtension(sourceFile);
        var target = Path.Combine(targetDir, name + ext);
        if (!Path.GetFullPath(sourceFile).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            for (int i = 1; File.Exists(target); i++) target = Path.Combine(targetDir, $"{name}_{i}{ext}");
            var companions = (type ?? TypeForExtension(sourceFile)) == AssetType.Model ? Rendering3D.ModelImporter.Companions(sourceFile) : [];
            if (companions.Count > 0)
            {
                var folder = Path.Combine(targetDir, name);
                for (int i = 1; Directory.Exists(folder); i++) folder = Path.Combine(targetDir, $"{name}_{i}");
                Directory.CreateDirectory(folder);
                target = Path.Combine(folder, name + ext);
                foreach (var file in companions)
                {
                    var copy = Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sourceFile))!, file), copy);
                    SafeFile.WriteAllText(copy + EngineInfo.MetaExtension, new AssetMeta { Type = TypeForExtension(copy) }.Serialize());
                }
            }
            File.Copy(sourceFile, target);
        }

        var metaPath = target + EngineInfo.MetaExtension;
        AssetMeta meta;
        if (File.Exists(metaPath))
        {
            meta = AssetMeta.Deserialize(File.ReadAllText(metaPath), new IssueList()) ?? new AssetMeta { Type = type ?? TypeForExtension(target) };
        }
        else
        {
            meta = new AssetMeta { Type = type ?? TypeForExtension(target) };
            SafeFile.WriteAllText(metaPath, meta.Serialize());
        }
        var rel = ProjectPaths.ToRelative(ProjectRoot, target);
        var entry = new AssetEntry(meta.Id, meta.Type, rel, target, meta);
        _byId[meta.Id] = entry;
        _byPath[rel] = entry;
        return entry;
    }

    private static bool IsHidden(string path) =>
        Path.GetFileName(path).StartsWith('.') || path.Contains(".tmp-", StringComparison.Ordinal);
}
