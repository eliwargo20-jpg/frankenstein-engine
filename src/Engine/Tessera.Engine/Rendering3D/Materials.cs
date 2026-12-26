using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Rendering3D;

/// <summary>
/// Surface settings for 3D meshes, stored in <c>Materials/&lt;Name&gt;.material.json</c>. Shading is "PBR-lite": base
/// color (and texture), metallic and roughness drive diffuse and specular light; emissive adds light of its own.
/// </summary>
public sealed class Material
{
    public const string FileExtension = ".material.json";
    public const string Folder = "Materials";
    private static readonly string[] Keys = ["formatVersion", "id", "name", "baseColor", "texture", "tiling", "metallic", "roughness", "emissive", "unlit"];

    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Material";
    /// <summary>Surface color (multiplied with the texture and the MeshRenderer's color).</summary>
    public Color BaseColor { get; set; } = Color.White;
    /// <summary>Texture asset id (Assets/*.png with .meta), or empty.</summary>
    public AssetRef Texture { get; set; }
    /// <summary>How often the texture repeats across the mesh's UVs.</summary>
    public Vector2 Tiling { get; set; } = Vector2.One;
    /// <summary>0 = plastic/wood/stone, 1 = metal (tints reflections with the base color).</summary>
    public float Metallic { get; set; }
    /// <summary>0 = mirror-smooth, 1 = fully rough (no visible highlight).</summary>
    public float Roughness { get; set; } = 0.6f;
    /// <summary>Light the surface gives off by itself (black = none).</summary>
    public Color Emissive { get; set; } = Color.Black;
    /// <summary>Ignore lights and shadows: draw the base color as is.</summary>
    public bool Unlit { get; set; }
    public string? RelativePath { get; set; }
    /// <summary>What the file has that could not be read. Saving puts it back.</summary>
    private KeptJson? _kept;

    public static Material Default { get; } = new() { Id = "default", Name = "Default" };

    public static Material? Deserialize(string text, IssueList issues)
    {
        var root = Json.ParseObject(text, issues);
        if (root is null) return null;
        if (!FormatMigrations.Migrate(DocumentKind.Material, root, issues, out _)) return null;
        int first = issues.Items.Count;
        Json.CheckUnknownKeys(root, Keys, "", issues, "material");
        var id = Json.ReadId(root, "id", "", issues, required: true);
        if (id is null) return null;
        var m = new Material { Id = id, Name = Json.ReadString(root, "name", "", issues, required: false, fallback: id) ?? id };
        m.BaseColor = ReadColor(root, "baseColor", issues, Color.White);
        m.Emissive = ReadColor(root, "emissive", issues, Color.Black);
        if (root["texture"] is JsonValue tv && tv.TryGetValue<string>(out var tex) && tex.Length > 0) m.Texture = new AssetRef(tex);
        else if (root["texture"] is not null and not JsonValue)
            issues.Error(Model3DIssueCodes.InvalidMaterial, "\"texture\" must be a texture asset id string or null.", "texture");
        m.Metallic = ReadUnit(root, "metallic", issues, 0f);
        m.Roughness = ReadUnit(root, "roughness", issues, 0.6f);
        if (root["tiling"] is JsonArray t && t.Count == 2 && Json.TryNumber(t[0], out var tx) && Json.TryNumber(t[1], out var ty) && double.IsFinite(tx) && double.IsFinite(ty))
            m.Tiling = new Vector2((float)tx, (float)ty);
        else if (root["tiling"] is not null)
            issues.Error(Model3DIssueCodes.InvalidMaterial, "\"tiling\" must be [x, y], e.g. [2, 2].", "tiling");
        m.Unlit = Json.ReadBool(root, "unlit", "", issues, false);
        m._kept = KeptJson.Collect(root, "", Keys, [], issues, first, m.ToJson);
        return m;
    }

    private static Color ReadColor(JsonObject root, string key, IssueList issues, Color fallback)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        if (node is JsonValue v && v.TryGetValue<string>(out var s) && Color.TryParse(s, out var c)) return c;
        issues.Error(Model3DIssueCodes.InvalidMaterial, $"\"{key}\" must be a color \"#RRGGBB\".", key, $"Use e.g. \"{key}\": \"#FFFFFF\".");
        return fallback;
    }

    private static float ReadUnit(JsonObject root, string key, IssueList issues, float fallback)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        if (Json.TryNumber(node, out var d) && d >= 0 && d <= 1) return (float)d;
        issues.Error(Model3DIssueCodes.InvalidMaterial, $"\"{key}\" must be a number from 0 to 1.", key);
        return fallback;
    }

    /// <summary>A copy that can be changed on its own, with the same id and file.</summary>
    public Material Copy() => (Material)MemberwiseClone();

    /// <summary>True when both would be saved the same.</summary>
    public bool Same(Material other) => Serialize() == other.Serialize();

    public string Serialize()
    {
        var root = ToJson();
        _kept?.WriteTo(root);
        return Json.Format(root);
    }

    private JsonObject ToJson() => new()
    {
        ["formatVersion"] = EngineInfo.FormatVersion,
        ["id"] = Id,
        ["name"] = Name,
        ["baseColor"] = BaseColor.ToHex(),
        ["texture"] = Texture.IsEmpty ? null : Texture.Id,
        ["tiling"] = Json.Vec(Tiling),
        ["metallic"] = Json.R(Metallic),
        ["roughness"] = Json.R(Roughness),
        ["emissive"] = Emissive.ToHex(),
        ["unlit"] = Unlit,
    };
}

/// <summary>
/// The project's materials (<c>Materials/**/*.material.json</c>), indexed as <see cref="AssetType.Material"/> assets so
/// MeshRenderer.material references validate like other assets.
/// </summary>
public sealed class MaterialLibrary
{
    public const int MaxFiles = 4096;
    public const long MaxFileBytes = 256 * 1024;
    private readonly Dictionary<string, Material> _byId = new(StringComparer.Ordinal);

    public static readonly AssetDatabase.DocumentIndexer Indexer = Index;

    public IReadOnlyCollection<Material> All => _byId.Values;
    public Material? Get(string? id) => id is null ? null : _byId.GetValueOrDefault(id);
    public void Add(Material m) => _byId[m.Id] = m;

    public static MaterialLibrary Load(string projectRoot, IssueList issues)
    {
        var lib = new MaterialLibrary();
        foreach (var m in Scan(projectRoot, issues))
        {
            if (lib._byId.ContainsKey(m.Id))
            {
                issues.CurrentFile = m.RelativePath;
                issues.Error(Model3DIssueCodes.DuplicateMaterial, $"Material id '{m.Id}' is also used by '{lib._byId[m.Id].RelativePath}'; this file is ignored.", "id", "Give each material a unique id.");
                continue;
            }
            lib._byId[m.Id] = m;
        }
        issues.CurrentFile = null;
        return lib;
    }

    /// <summary>The library registered as a runtime service, or loaded from the project on first use.</summary>
    public static MaterialLibrary For(GameServices? game)
    {
        if (game is null) return new MaterialLibrary();
        var lib = game.Get<MaterialLibrary>();
        if (lib is null)
        {
            lib = game.ProjectRoot is { } root ? Load(root, new IssueList()) : new MaterialLibrary();
            game.Register(lib);
        }
        return lib;
    }

    /// <summary>Makes a material file in the project's Materials folder. Throws <see cref="ArgumentException"/> for a bad or taken name.</summary>
    public static Material Create(GameProject project, string name)
    {
        name = name.Trim();
        if (AssetFiles.CheckName(name) is { } problem) throw new ArgumentException(problem);
        var material = new Material { Name = name, RelativePath = Material.Folder + "/" + name + Material.FileExtension };
        if (File.Exists(project.FullPath(material.RelativePath))) throw new ArgumentException($"There is already a material named '{name}'.");
        SafeFile.WriteAllText(project.FullPath(material.RelativePath), material.Serialize());
        return material;
    }

    /// <summary>Checks that material textures exist and are textures.</summary>
    public static void ValidateProject(GameProject project, IssueList issues)
    {
        var lib = Load(project.RootPath, new IssueList()); // file problems are reported by the indexer
        foreach (var m in lib.All)
        {
            if (m.Texture.IsEmpty) continue;
            issues.CurrentFile = m.RelativePath;
            var entry = project.Assets.Get(m.Texture.Id);
            if (entry is null)
                issues.Error(Model3DIssueCodes.MaterialTexture, $"Material '{m.Name}' uses texture '{m.Texture.Id}', which does not exist.", "texture",
                    "Use the id from an image's .meta file in Assets/ (tessera inspect lists assets).");
            else if (entry.Type != AssetType.Texture)
                issues.Error(Model3DIssueCodes.MaterialTexture, $"Material '{m.Name}' uses '{m.Texture.Id}' as texture, but it is a {entry.Type}.", "texture", "Pick an image asset.");
        }
        issues.CurrentFile = null;
    }

    private static IEnumerable<AssetEntry> Index(string projectRoot, IssueList issues)
    {
        var root = Path.GetFullPath(projectRoot);
        foreach (var m in Scan(root, issues))
            yield return new AssetEntry(m.Id, AssetType.Material, m.RelativePath!, Path.Combine(root, m.RelativePath!.Replace('/', Path.DirectorySeparatorChar)),
                new AssetMeta { Id = m.Id, Type = AssetType.Material });
    }

    private static List<Material> Scan(string projectRoot, IssueList issues)
    {
        var result = new List<Material>();
        string root;
        try { root = Path.GetFullPath(projectRoot); }
        catch (Exception) { return result; }
        var dir = ProjectPaths.ResolveInside(root, Material.Folder);
        if (dir is null || !Directory.Exists(dir)) return result;
        try { if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0) return result; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return result; }
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*" + Material.FileExtension, new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 16,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
            }).Where(f => !f.Contains(".tmp-", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return result; }
        var saved = issues.CurrentFile;
        foreach (var file in files)
        {
            var rel = ProjectPaths.ToRelative(root, file);
            issues.CurrentFile = rel;
            try
            {
                if (new FileInfo(file).Length > MaxFileBytes) { issues.Error(Model3DIssueCodes.InvalidMaterial, "Material file is too large.", null); continue; }
                var m = Material.Deserialize(File.ReadAllText(file), issues);
                if (m is null) continue;
                m.RelativePath = rel;
                result.Add(m);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Error(Model3DIssueCodes.InvalidMaterial, $"Cannot read material: {ex.Message}");
            }
        }
        issues.CurrentFile = saved;
        return result;
    }
}

/// <summary>
/// Loads model files once and shares the meshes (runtime service and editor). Failed loads are remembered so a broken
/// model is reported once, not every frame.
/// </summary>
public sealed class MeshLibrary
{
    private readonly Dictionary<string, (Mesh? Mesh, DateTime Stamp)> _cache = new(StringComparer.Ordinal);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetDatabase, MeshLibrary> OfProjects = new();

    /// <summary>The models of an open project. Checking, drawing and playing share them, so a file is read once.</summary>
    public static MeshLibrary Shared(AssetDatabase assets) => OfProjects.GetValue(assets, _ => new MeshLibrary());

    /// <summary>Issues from the most recent failed load (for the editor's problems list).</summary>
    public IssueList LastIssues { get; private set; } = new();

    public Mesh? Get(AssetDatabase assets, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var entry = assets.Get(id);
        if (entry is null || entry.Type != AssetType.Model) return null;
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(entry.FullPath); } catch (IOException) { stamp = default; }
        lock (_cache)
        {
            if (_cache.TryGetValue(id, out var c) && c.Stamp == stamp) return c.Mesh;
            var issues = new IssueList { CurrentFile = entry.RelativePath };
            var mesh = ModelImporter.Load(entry.FullPath, issues);
            foreach (var i in issues.Items) Debugging.Log.Write(i.Severity == IssueSeverity.Error ? Debugging.LogLevel.Error : Debugging.LogLevel.Warning, "model", i.ToString());
            if (mesh is null) LastIssues = issues;
            _cache[id] = (mesh, stamp);
            return mesh;
        }
    }

    public static MeshLibrary For(GameServices? game)
    {
        if (game is null) return new MeshLibrary();
        var lib = game.Get<MeshLibrary>();
        if (lib is null) { lib = game.Assets is { } assets ? Shared(assets) : new MeshLibrary(); game.Register(lib); }
        return lib;
    }
}
