using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Projects;

/// <summary>Game window settings stored in the project file.</summary>
public sealed class WindowSettings
{
    public string Title { get; set; } = "Game";
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public bool VSync { get; set; } = true;
    public bool Resizable { get; set; } = true;
    internal KeptJson? Kept { get; set; }
}

/// <summary>2D physics settings stored in the project file.</summary>
public sealed class PhysicsSettings
{
    /// <summary>World gravity in units/s².</summary>
    public System.Numerics.Vector2 Gravity { get; set; } = new(0, -20f);
    /// <summary>Fixed simulation step in seconds (1/60 by default).</summary>
    public float FixedTimestep { get; set; } = 1f / 60f;
    /// <summary>
    /// 3D objects collide the way they are turned, and can tip over and roll (<see cref="Physics3D.RigidWorld3D"/>). New projects have it on.
    /// A project without the setting keeps the simpler 3D physics it was made with.
    /// </summary>
    public bool Realistic3D { get; set; }
    internal KeptJson? Kept { get; set; }
}

/// <summary>Contents of the &lt;Name&gt;.gameproj file.</summary>
public sealed class ProjectSettings
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Game";
    public string Description { get; set; } = "";
    /// <summary>What the file has that could not be read. Saving puts it back.</summary>
    internal KeptJson? Kept { get; set; }
    /// <summary>Engine version that last saved the project, or the newest one that did when an older version saved it again.</summary>
    public string EngineVersion { get; set; } = EngineInfo.Version;
    /// <summary>Id of the scene loaded when the game starts.</summary>
    public string? StartupScene { get; set; }
    public WindowSettings Window { get; set; } = new();
    public PhysicsSettings Physics { get; set; } = new();

    /// <summary>
    /// Loops that only calculate do their turns at once, instead of one in each frame. New projects have it on. A project without
    /// the setting keeps the loops it was made with.
    /// </summary>
    public bool FastLoops { get; set; }

    private static readonly string[] Keys = ["formatVersion", "id", "name", "description", "engineVersion", "startupScene", "fastLoops", "window", "physics"];
    private static readonly string[] WindowKeys = ["title", "width", "height", "vsync", "resizable"];
    private static readonly string[] PhysicsKeys = ["gravity", "fixedTimestep", "realistic3D"];
    /// <summary>Largest allowed magnitude of each gravity component (units/s²); larger values make physics unstable.</summary>
    public const double MaxGravity = 1_000_000;

    public string Serialize()
    {
        var root = ToJson();
        Window.Kept?.WriteTo((JsonObject)root["window"]!);
        Physics.Kept?.WriteTo((JsonObject)root["physics"]!);
        Kept?.WriteTo(root);
        return Json.Format(root);
    }

    private JsonObject ToJson()
    {
        var root = new JsonObject
        {
            ["formatVersion"] = EngineInfo.FormatVersion,
            ["id"] = Id,
            ["name"] = Name,
            ["description"] = Description,
            ["engineVersion"] = EngineVersion,
            ["startupScene"] = StartupScene,
            ["window"] = new JsonObject
            {
                ["title"] = Window.Title,
                ["width"] = Window.Width,
                ["height"] = Window.Height,
                ["vsync"] = Window.VSync,
                ["resizable"] = Window.Resizable,
            },
            ["physics"] = new JsonObject
            {
                ["gravity"] = Json.Vec(Physics.Gravity),
                ["fixedTimestep"] = Json.R(Physics.FixedTimestep),
            },
        };
        if (Physics.Realistic3D) ((JsonObject)root["physics"]!)["realistic3D"] = true; // the same for this one
        if (FastLoops) root.Insert(6, "fastLoops", true); // left out when off, so that saving an older project doesn't add it
        return root;
    }

    public static ProjectSettings? Deserialize(string text, IssueList issues)
    {
        var root = Json.ParseObject(text, issues);
        if (root is null || !FormatMigrations.Migrate(DocumentKind.Project, root, issues, out _)) return null;
        int first = issues.Items.Count;
        Json.CheckUnknownKeys(root, Keys, "", issues, "project file");
        var s = new ProjectSettings
        {
            Id = Json.ReadId(root, "id", "", issues, required: true) ?? Ids.New(),
            Name = Json.ReadString(root, "name", "", issues, required: true) ?? "Game",
            Description = Json.ReadString(root, "description", "", issues, required: false, fallback: "") ?? "",
            EngineVersion = Json.ReadString(root, "engineVersion", "", issues, required: false, fallback: EngineInfo.Version) ?? EngineInfo.Version,
        };
        s.FastLoops = Json.ReadBool(root, "fastLoops", "", issues, false);
        if (root.TryGetPropertyValue("startupScene", out var ss) && ss is not null)
            s.StartupScene = Json.ReadId(root, "startupScene", "", issues, required: false);

        if (root.TryGetPropertyValue("window", out var wn) && wn is not null)
        {
            if (wn is JsonObject w)
            {
                Json.CheckUnknownKeys(w, WindowKeys, "window", issues, "window settings");
                s.Window.Title = Json.ReadString(w, "title", "window", issues, false, s.Name) ?? s.Name;
                s.Window.Width = Json.ReadInt(w, "width", "window", issues, 1280, 64, 16384);
                s.Window.Height = Json.ReadInt(w, "height", "window", issues, 720, 64, 16384);
                s.Window.VSync = Json.ReadBool(w, "vsync", "window", issues, true);
                s.Window.Resizable = Json.ReadBool(w, "resizable", "window", issues, true);
                s.Window.Kept = KeptJson.Collect(w, "window", WindowKeys, [], issues, first, () => (JsonObject)s.ToJson()["window"]!);
            }
            else issues.Error(IssueCodes.WrongType, $"\"window\" must be an object, but got {Json.Describe(wn)}.", "window", "Write \"window\": { \"width\": 1280, \"height\": 720 }.");
        }
        else s.Window.Title = s.Name;

        if (root.TryGetPropertyValue("physics", out var pn) && pn is not null)
        {
            if (pn is JsonObject p)
            {
                Json.CheckUnknownKeys(p, PhysicsKeys, "physics", issues, "physics settings");
                if (p.TryGetPropertyValue("gravity", out var g) && g is not null)
                {
                    if (g is JsonArray { Count: 2 } ga && Json.TryNumber(ga[0], out var gx) && Json.TryNumber(ga[1], out var gy))
                    {
                        if (Math.Abs(gx) <= MaxGravity && Math.Abs(gy) <= MaxGravity)
                            s.Physics.Gravity = new System.Numerics.Vector2((float)gx, (float)gy);
                        else issues.Error(IssueCodes.ValueOutOfRange, $"\"gravity\" [{gx}, {gy}] is too large; each part must be between -{MaxGravity} and {MaxGravity}.", "physics.gravity",
                            "Use two regular numbers, e.g. [0, -20] (Earth-like gravity in units per second squared).");
                    }
                    else issues.Error(IssueCodes.WrongType, "\"gravity\" must be an array of 2 numbers, e.g. [0, -20].", "physics.gravity",
                        "Write \"gravity\": [0, -20] (x and y in world units per second squared).");
                }
                s.Physics.Realistic3D = Json.ReadBool(p, "realistic3D", "physics", issues, false);
                if (p.TryGetPropertyValue("fixedTimestep", out var ft) && ft is not null)
                {
                    if (Json.TryNumber(ft, out var step) && step >= 0.001 && step <= 0.1) s.Physics.FixedTimestep = (float)step;
                    else issues.Error(IssueCodes.ValueOutOfRange, "\"fixedTimestep\" must be a number between 0.001 and 0.1 seconds.", "physics.fixedTimestep",
                        "Use 0.016667 for 60 Hz.");
                }
                s.Physics.Kept = KeptJson.Collect(p, "physics", PhysicsKeys, [], issues, first, () => (JsonObject)s.ToJson()["physics"]!);
            }
            else issues.Error(IssueCodes.WrongType, $"\"physics\" must be an object, but got {Json.Describe(pn)}.", "physics", "Write \"physics\": { \"gravity\": [0, -20], \"fixedTimestep\": 0.016667 }.");
        }
        s.Kept = KeptJson.Collect(root, "", Keys, ["window", "physics"], issues, first, s.ToJson, except: ["id"]);
        return s;
    }
}

/// <summary>Index entry for a scene file.</summary>
public sealed record SceneInfo(string Id, string Name, string RelativePath);

/// <summary>
/// An opened project: its settings, scene index and asset database. All paths are project-relative with forward
/// slashes. Loading is done by <see cref="ProjectLoader"/>; creation by <see cref="ProjectCreator"/>.
/// </summary>
public sealed class GameProject
{
    /// <summary>Standard folders created in every project.</summary>
    public static readonly string[] StandardFolders =
        ["Scenes", "Objects", "Scripts", "VisualScripts", "Assets", "Animations", "UI", "Materials", "Effects", "Settings", "Builds"];

    public const string ScenesFolder = "Scenes";

    private readonly List<SceneInfo> _scenes = [];

    internal GameProject(string root, string projectFile, ProjectSettings settings)
    {
        RootPath = Path.GetFullPath(root);
        ProjectFilePath = Path.GetFullPath(projectFile);
        Settings = settings;
        Assets = new AssetDatabase(RootPath);
    }

    public string RootPath { get; }
    public string ProjectFilePath { get; }
    public ProjectSettings Settings { get; }
    public AssetDatabase Assets { get; }
    public IReadOnlyList<SceneInfo> Scenes => _scenes;
    public string Name => Settings.Name;

    private HashSet<string>? _scriptComponents;

    /// <summary>
    /// Component names declared by the project's C# scripts (found by text search, nothing is compiled). Scenes keep such
    /// components even when the scripts are not loaded. Call <see cref="RefreshScriptDeclarations"/> after editing scripts.
    /// </summary>
    public IReadOnlySet<string> ScriptComponentNames => _scriptComponents ??= Scripting.ScriptDeclarations.ComponentNames(RootPath);

    public void RefreshScriptDeclarations() => _scriptComponents = null;

    /// <summary>Folder for engine-managed data (backups, autosave). Excluded from git by the project template.</summary>
    public string InternalPath => Path.Combine(RootPath, EngineInfo.InternalFolder);
    public string BackupPath => Path.Combine(InternalPath, "backups");

    /// <summary>Scene files that are in the project but can't be opened, relative to the project. <see cref="RefreshScenes"/> says why.</summary>
    public IReadOnlyList<string> UnreadableScenes => _unreadableScenes;
    private readonly List<string> _unreadableScenes = [];

    public SceneInfo? FindScene(string? id) => _scenes.FirstOrDefault(s => s.Id == id);

    public string FullPath(string relative) => ProjectPaths.ResolveInside(RootPath, relative)
        ?? throw new ArgumentException($"Path '{relative}' is outside the project.");

    /// <summary>Re-scans Scenes/ for *.scene.json files. Problems are added to <paramref name="issues"/>.</summary>
    public void RefreshScenes(IssueList issues)
    {
        _scenes.Clear();
        _unreadableScenes.Clear();
        var dir = Path.Combine(RootPath, ScenesFolder);
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*" + EngineInfo.SceneExtension, SearchOption.AllDirectories)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var rel = ProjectPaths.ToRelative(RootPath, file);
            issues.CurrentFile = rel;
            var local = new IssueList { CurrentFile = rel };
            JsonObject? root;
            try { root = Json.ParseObject(SafeFile.ReadAllTextLimited(file), local); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { local.Error(IssueCodes.FileUnreadable, ex.Message); root = null; }
            issues.AddRange(local.Items);
            if (root is null) { _unreadableScenes.Add(rel); continue; }
            var id = root["id"] is JsonValue v && v.TryGetValue<string>(out var s) && Ids.IsValid(s) ? s : null;
            var name = root["name"] is JsonValue n && n.TryGetValue<string>(out var ns) ? ns : Path.GetFileName(file);
            if (id is null) { _unreadableScenes.Add(rel); continue; } // reported in full scene validation
            var dup = _scenes.FirstOrDefault(x => x.Id == id);
            if (dup is not null)
            {
                issues.Error(IssueCodes.DuplicateSceneId, $"Scene id '{id}' is also used by '{dup.RelativePath}'.", "id", "Give each scene a unique id.");
                _unreadableScenes.Add(rel);
                continue;
            }
            _scenes.Add(new SceneInfo(id, name, rel));
        }
        issues.CurrentFile = null;
    }

    /// <summary>Loads a scene by id. Returns null if the file is missing or unusable; issues explain why.</summary>
    public Scene? LoadScene(string sceneId, IssueList issues)
    {
        var info = FindScene(sceneId);
        if (info is null)
        {
            issues.Error(IssueCodes.StartupSceneMissing, $"No scene with id '{sceneId}' exists in Scenes/.");
            return null;
        }
        return LoadSceneFile(info.RelativePath, issues);
    }

    /// <summary>Loads a scene from a project-relative path.</summary>
    public Scene? LoadSceneFile(string relativePath, IssueList issues)
    {
        issues.CurrentFile = relativePath;
        try
        {
            var scene = new SceneSerializer(null, ScriptComponentNames).Deserialize(SafeFile.ReadAllTextLimited(FullPath(relativePath)), issues);
            if (scene is not null) UpdatePrefabCopies(scene, issues);
            return scene;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Error(IssueCodes.FileUnreadable, ex.Message);
            return null;
        }
        finally { issues.CurrentFile = null; }
    }

    /// <summary>
    /// Brings the scene's prefab copies up to date with Prefabs/ (a prefab may have changed since the scene was saved).
    /// Does nothing for a scene without prefab copies. Returns how many copies changed.
    /// </summary>
    public int UpdatePrefabCopies(Scene scene, IssueList issues)
    {
        if (!scene.Objects.Any(o => o.Prefab is not null)) return 0;
        var library = Prefabs.PrefabLibrary.Load(RootPath, new IssueList(), ScriptComponentNames);
        return Prefabs.PrefabSync.UpdateInstances(scene, library, issues);
    }

    /// <summary>Path where a scene is (or will be) stored.</summary>
    public string GetScenePath(Scene scene) =>
        FindScene(scene.Id)?.RelativePath ?? $"{ScenesFolder}/{SafeFileName(scene.Name)}{EngineInfo.SceneExtension}";

    /// <summary>Saves a scene atomically with a backup of the previous version. Returns the relative path.</summary>
    public string SaveScene(Scene scene)
    {
        var rel = GetScenePath(scene);
        var full = FullPath(rel);
        if (FindScene(scene.Id) is null)
            for (int i = 1; File.Exists(full); i++)
            {
                rel = $"{ScenesFolder}/{SafeFileName(scene.Name)}_{i}{EngineInfo.SceneExtension}";
                full = FullPath(rel);
            }
        SafeFile.WriteAllText(full, new SceneSerializer().Serialize(scene), BackupPath);
        var idx = _scenes.FindIndex(s => s.Id == scene.Id);
        var info = new SceneInfo(scene.Id, scene.Name, rel);
        if (idx >= 0) _scenes[idx] = info; else _scenes.Add(info);
        return rel;
    }

    /// <summary>Saves the .gameproj file atomically with a backup.</summary>
    public void SaveSettings()
    {
        if (!EngineInfo.IsNewer(Settings.EngineVersion)) Settings.EngineVersion = EngineInfo.Version;
        SafeFile.WriteAllText(ProjectFilePath, Settings.Serialize(), BackupPath);
    }

    /// <summary>Makes a string safe for use as a file name.</summary>
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().Trim('.');
        return string.IsNullOrEmpty(cleaned) ? "Untitled" : cleaned;
    }
}
