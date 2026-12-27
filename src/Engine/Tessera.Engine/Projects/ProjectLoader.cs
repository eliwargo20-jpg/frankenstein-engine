using System.Text.Json.Nodes;
using System.Numerics;
using System.Text.RegularExpressions;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Projects;

/// <summary>Result of opening a project.</summary>
public sealed record ProjectLoadResult(GameProject? Project, IssueList Issues)
{
    public bool Success => Project is not null;
    /// <summary>Files in a format only a newer version can read. With any, the project must not be edited: parts of it would be missing.</summary>
    public IReadOnlyList<string> NewerFiles { get; init; } = [];
    /// <summary>The engine version that last saved the project, when it is newer than this one.</summary>
    public string? NewerEngine { get; init; }
}

/// <summary>Opens projects from disk. Accepts a project folder or a path to the .gameproj file.</summary>
public static class ProjectLoader
{
    /// <summary>Finds the .gameproj file for a folder or file path. Returns null and records an issue if not found.</summary>
    public static string? ResolveProjectFile(string path, IssueList issues)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            if (full.EndsWith(EngineInfo.ProjectExtension, StringComparison.OrdinalIgnoreCase)) return full;
            issues.Error(IssueCodes.ProjectNotFound, $"'{path}' is not a {EngineInfo.ProjectExtension} file.");
            return null;
        }
        if (!Directory.Exists(full))
        {
            issues.Error(IssueCodes.ProjectNotFound, $"'{path}' does not exist.", hint: "Pass a project folder or its .gameproj file. Create one with 'tessera new <Name>'.");
            return null;
        }
        var files = Directory.GetFiles(full, "*" + EngineInfo.ProjectExtension);
        if (files.Length == 0)
        {
            issues.Error(IssueCodes.ProjectNotFound, $"No {EngineInfo.ProjectExtension} file in '{path}'.", hint: "Create one with 'tessera new <Name>'.");
            return null;
        }
        if (files.Length > 1)
        {
            issues.Error(IssueCodes.MultipleProjectFiles, $"'{path}' contains several {EngineInfo.ProjectExtension} files: {string.Join(", ", files.Select(Path.GetFileName))}.",
                hint: "Keep exactly one project file per folder, or pass the file path explicitly.");
            return null;
        }
        return files[0];
    }

    /// <summary>
    /// Opens a project: reads the project file, indexes scenes and scans assets. When <paramref name="createMissingMeta"/>
    /// is true (editor), asset files without .meta get one; the CLI validator leaves the disk untouched.
    /// </summary>
    public static ProjectLoadResult Open(string path, bool createMissingMeta = false)
    {
        var issues = new IssueList();
        var file = ResolveProjectFile(path, issues);
        if (file is null) return new(null, issues);
        var root = Path.GetDirectoryName(file)!;
        var newer = NewerFiles.Find(file); // before anything is read or written
        issues.CurrentFile = Path.GetFileName(file);
        ProjectSettings? settings;
        try { settings = ProjectSettings.Deserialize(SafeFile.ReadAllTextLimited(file), issues); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { issues.Error(IssueCodes.FileUnreadable, ex.Message); settings = null; }
        var madeWith = settings is not null && EngineInfo.IsNewer(settings.EngineVersion) ? settings.EngineVersion : null;
        if (madeWith is not null)
            issues.Warning(IssueCodes.NewerEngine, $"This project was last saved with version {madeWith}, and this is {EngineInfo.Version}. Parts this version doesn't know are kept in the files but don't work.",
                "engineVersion", "Update the engine.");
        issues.CurrentFile = null;
        if (settings is null) return new(null, issues) { NewerFiles = newer, NewerEngine = newer.Count > 0 ? NewerEngineOf(file) : null };

        var project = new GameProject(root, file, settings);
        if (createMissingMeta && newer.Count == 0) SafeFile.DeleteLeftovers(root); // the editor opens it, not a game or a check
        project.RefreshScenes(issues);
        project.Assets.Refresh(issues, createMissingMeta && newer.Count == 0);
        return new(project, issues) { NewerFiles = newer, NewerEngine = madeWith };
    }

    /// <summary>The newer version named in a project file that can't be read as a whole.</summary>
    private static string? NewerEngineOf(string file)
    {
        try
        {
            return Json.ParseObject(SafeFile.ReadAllTextLimited(file), new IssueList())?["engineVersion"] is JsonValue v && v.TryGetValue<string>(out var s) && EngineInfo.IsNewer(s) ? s : null;
        }
        catch (IOException) { return null; }
    }
}

/// <summary>Creates new projects from the built-in template.</summary>
public static partial class ProjectCreator
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_ -]{0,63}$")]
    private static partial Regex NameRegex();

    /// <summary>True when <paramref name="name"/> can be used as a project name (letters, digits, space, '_', '-').</summary>
    public static bool IsValidName(string name) => NameRegex().IsMatch(name);

    /// <summary>
    /// Creates "&lt;parentDirectory&gt;/&lt;name&gt;/" with the standard folder layout, a project file and a starter 2D scene
    /// (camera, player, ground), or the scene and block scripts of another <paramref name="templateId"/> from
    /// <see cref="ProjectTemplates"/>. Throws if the folder already exists and is not empty.
    /// </summary>
    public static GameProject Create(string parentDirectory, string name, string templateId = ProjectTemplates.DefaultId, int width = 1280, int height = 720)
    {
        var template = ProjectTemplates.Find(templateId)
            ?? throw new ArgumentException($"Unknown template '{templateId}'. Use one of: {string.Join(", ", ProjectTemplates.All.Select(t => t.Id))}.");
        if (width is < 64 or > 16384 || height is < 64 or > 16384) throw new ArgumentException("The game size must be between 64 and 16384 pixels.");
        if (!IsValidName(name))
            throw new ArgumentException($"'{name}' is not a valid project name. Start with a letter; use letters, digits, spaces, '_' or '-' (max 64).");
        var root = Path.Combine(Path.GetFullPath(parentDirectory), name);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException($"'{root}' already exists and is not empty. Choose another name or location.");
        var createdRoot = !Directory.Exists(root);
        Directory.CreateDirectory(root);
        try
        {
            return CreateContents(root, name, template, width, height);
        }
        catch
        {
            // Don't leave a half-created project behind (only remove what we created).
            if (createdRoot) try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    private static GameProject CreateContents(string root, string name, ProjectTemplate template, int width, int height)
    {
        foreach (var f in GameProject.StandardFolders)
        {
            Directory.CreateDirectory(Path.Combine(root, f));
            File.WriteAllText(Path.Combine(root, f, ".gitkeep"), "");
        }
        File.WriteAllText(Path.Combine(root, ".gitignore"), "# Engine-managed data and build output\n.tessera/\nBuilds/*\n!Builds/.gitkeep\n");
        File.WriteAllText(Path.Combine(root, "README.md"),
            $"# {name}\n\nA {EngineInfo.ProductName} project ({template.Name} template).\n\n## How to play\n\n{template.HowToPlay}\n\n## Files\n\n- `{name}{EngineInfo.ProjectExtension}`: project settings (startup scene, window).\n" +
            "- `Scenes/*.scene.json`: scenes (objects and components).\n- `Settings/input.json`: named input actions and axes (MoveX, MoveY, Jump, ...).\n" +
            "- `Animations/*.anim.json`: sprite animation clips.\n- `Assets/`: images, audio, models. Each file has a `.meta` sidecar with its stable id.\n\n" +
            "Validate with `tessera validate .`, run with `tessera run .`.\n");

        // Default input map (MoveX/MoveY/Jump/Fire/...), so the bindings are visible and editable from the start.
        Input.InputMap.CreateDefault().SaveForProject(root);

        foreach (var (file, json) in template.BlockScripts)
        {
            var issues = new IssueList();
            var doc = VisualScripting.BlockScriptDocument.Deserialize(json, issues);
            if (doc is null || issues.HasErrors) throw new InvalidOperationException($"Template script '{file}' is invalid: {string.Join("; ", issues.Items)}");
            SafeFile.WriteAllText(Path.Combine(root, VisualScripting.BlockScriptDocument.Folder, file + VisualScripting.BlockScriptDocument.FileExtension), doc.Serialize());
        }

        foreach (var material in template.Materials)
            SafeFile.WriteAllText(Path.Combine(root, Rendering3D.Material.Folder, material.Name + Rendering3D.Material.FileExtension), material.Serialize());

        foreach (var file in template.Files)
        {
            var path = Path.Combine(root, file.Path);
            File.WriteAllBytes(path, file.Make());
            File.WriteAllText(path + EngineInfo.MetaExtension, new AssetManagement.AssetMeta { Id = file.Id, Type = file.Type }.Serialize());
        }

        var scene = template.BuildScene();
        var settings = new ProjectSettings { Name = name, StartupScene = scene.Id, FastLoops = true, Physics = { Realistic3D = true }, Window = { Title = name, Width = width, Height = height } };
        var project = new GameProject(root, Path.Combine(root, name + EngineInfo.ProjectExtension), settings);
        project.SaveScene(scene);
        project.SaveSettings();
        return project;
    }

    /// <summary>The scene every new project starts with.</summary>
    public static Scene CreateStarterScene()
    {
        var scene = new Scene("Main");
        var cam = scene.CreateObject("Main Camera");
        cam.AddComponent(new Camera());

        var ground = scene.CreateObject("Ground");
        ground.Transform!.Position = new Vector3(0, -3, 0);
        ground.AddComponent(new SpriteRenderer { Size = new Vector2(14, 1), Color = Color.FromBytes(0x4C, 0x5A, 0x6E) });

        var player = scene.CreateObject("Player");
        player.Tag = "Player";
        player.AddComponent(new SpriteRenderer { Color = Color.FromBytes(0x4F, 0xA3, 0xF7), Order = 1 });
        return scene;
    }
}
