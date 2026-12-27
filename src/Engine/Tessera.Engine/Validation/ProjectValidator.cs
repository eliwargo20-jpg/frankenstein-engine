using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;

namespace Tessera.Validation;

/// <summary>Result of validating a whole project.</summary>
public sealed class ValidationReport
{
    public required string ProjectPath { get; init; }
    public string? ProjectName { get; init; }
    public required IReadOnlyList<ValidationIssue> Issues { get; init; }
    public int SceneCount { get; init; }
    public int ObjectCount { get; init; }
    public int AssetCount { get; init; }

    public int ErrorCount => Issues.Count(i => i.Severity == IssueSeverity.Error);
    public int WarningCount => Issues.Count(i => i.Severity == IssueSeverity.Warning);
    /// <summary>True when there are no errors (warnings allowed). The project can run and build.</summary>
    public bool IsValid => ErrorCount == 0;
}

/// <summary>
/// Validates every file of a project without modifying anything on disk. The same loaders are used as by the runtime
/// and the editor, so "validate passes" means "the game will load".
/// </summary>
public static class ProjectValidator
{
    /// <summary>
    /// Extra project checks registered by modules outside the core engine (e.g. C# script compilation). They must not run
    /// project code.
    /// </summary>
    public static readonly List<Action<GameProject, IssueList>> Extensions = new();

    public static ValidationReport Validate(string projectPath, ComponentRegistry? registry = null)
    {
        var opened = ProjectLoader.Open(projectPath, createMissingMeta: false);
        var (project, issues) = opened;
        if (project is null)
            return new ValidationReport { ProjectPath = projectPath, Issues = issues.Items };

        int objectCount = 0;
        CheckStructure(project, issues);
        Input.InputMap.ValidateProject(project.RootPath, issues); // Settings/input.json (optional file; read-only)

        if (project.Scenes.Count == 0)
            issues.Error(IssueCodes.NoScenes, "The project has no scenes.", hint: "Add a file Scenes/Main.scene.json (see docs/ai/PROJECT_FORMAT.md).");

        issues.CurrentFile = Path.GetFileName(project.ProjectFilePath);
        if (project.Settings.StartupScene is null)
            issues.Error(IssueCodes.StartupSceneMissing, "No \"startupScene\" is set.", "startupScene",
                project.Scenes.Count > 0 ? $"Set \"startupScene\": \"{project.Scenes[0].Id}\" (scene '{project.Scenes[0].Name}')." : "Create a scene and set its id here.");
        else if (project.FindScene(project.Settings.StartupScene) is null)
            issues.Error(IssueCodes.StartupSceneMissing, $"startupScene '{project.Settings.StartupScene}' does not match any scene id.", "startupScene",
                project.Scenes.Count > 0 ? $"Available scene ids: {string.Join(", ", project.Scenes.Select(s => $"'{s.Id}' ({s.Name})"))}." : "Create a scene first.");
        issues.CurrentFile = null;

        var serializer = new Serialization.SceneSerializer(registry, project.ScriptComponentNames);
        foreach (var info in project.Scenes)
        {
            issues.CurrentFile = info.RelativePath;
            Scene? scene;
            try { scene = serializer.Deserialize(SafeFile.ReadAllTextLimited(project.FullPath(info.RelativePath)), issues); }
            catch (IOException ex) { issues.Error(IssueCodes.FileUnreadable, ex.Message); scene = null; }
            if (scene is null) continue;
            project.UpdatePrefabCopies(scene, issues); // check what the game will run
            objectCount += scene.Objects.Count;
            ValidateSceneContent(scene, info.RelativePath, project.Assets, issues, registry ?? ComponentRegistry.Default);
        }
        issues.CurrentFile = null;

        // Animations/*.anim.json against the asset database. File-level problems of clip files were already reported by
        // the document indexer while the project was opened, so they are not repeated here.
        Animation.AnimationLibrary.ValidateProject(project, issues);
        issues.CurrentFile = null;

        // Extensions (C# script compilation from Tessera.Scripting) report their problems here too.
        foreach (var extension in Extensions.ToArray()) extension(project, issues);
        issues.CurrentFile = null;

        // VisualScripts/*.blocks.json: semantic checks (blocks, types, variables, functions). File-level problems were
        // reported by the document indexer.
        VisualScripting.VisualScriptLibrary.ValidateProject(project, issues);
        issues.CurrentFile = null;

        // Materials/*.material.json: texture references.
        Rendering3D.MaterialLibrary.ValidateProject(project, issues);
        issues.CurrentFile = null;

        // Effects/*.effect.json: images and other effects they use.
        Particles.ParticleEffectLibrary.ValidateProject(project, issues);
        issues.CurrentFile = null;

        // Drawings/*.drawing.json: that they can be opened, and their pictures.
        Drawings.DrawingLibrary.ValidateProject(project, issues);
        issues.CurrentFile = null;

        // Prefabs/*.prefab.json: their objects are checked like a scene's.
        Prefabs.PrefabLibrary.ValidateProject(project, issues, registry);
        issues.CurrentFile = null;

        // Some of the checks above don't look at a file they can't read.
        foreach (var file in opened.NewerFiles)
            if (!issues.Items.Any(i => i.File == file && i.Code is IssueCodes.NewerFormat or Animation.AnimationIssueCodes.UnsupportedClipFormat))
                issues.Add(new ValidationIssue(IssueSeverity.Error, IssueCodes.NewerFormat, $"This file was made with a newer version of {EngineInfo.ProductName}.", file, "formatVersion", "Update the engine."));

        return new ValidationReport
        {
            ProjectPath = project.RootPath,
            ProjectName = project.Name,
            Issues = issues.Items,
            SceneCount = project.Scenes.Count,
            ObjectCount = objectCount,
            AssetCount = project.Assets.Assets.Count,
        };
    }

    /// <summary>
    /// Runs every scene-level check that needs a loaded scene: asset references, then the physics, animation, tilemap,
    /// particle and gameplay hooks. Issues carry <paramref name="sceneFile"/> (project-relative path, or any label for
    /// an unsaved scene) and JSON paths such as <c>objects[2].components[1].size</c>. Read-only; never throws. The
    /// project validator, the game launcher (unsaved editor scenes) and the editor's Problems panel share this method.
    /// </summary>
    public static void ValidateSceneContent(Scene scene, string sceneFile, AssetDatabase assets, IssueList issues, ComponentRegistry? registry = null)
    {
        var previousFile = issues.CurrentFile;
        issues.CurrentFile = sceneFile;
        try
        {
            CheckAssetReferences(scene, assets, issues, registry ?? ComponentRegistry.Default);
            Physics2D.Physics2DValidation.Validate(scene, issues, sceneFile);
            issues.CurrentFile = sceneFile;
            Animation.AnimationLibrary.ValidateScene(scene, issues);
            Animation.ModelAnimator.ValidateScene(scene, issues, assets);
            Rendering3D.AttachToModel.ValidateScene(scene, issues, assets);
            Tilemaps.Tilemap2DValidation.Validate(scene, issues, assets, ImageInfo.TryGetSize);
            Particles.ParticleEmitter2DValidation.Validate(scene, issues, assets, ImageInfo.TryGetSize);
            Particles.ParticleSystem2D.Validate(scene, issues, assets);
            Gameplay.GameplayValidation.Validate(scene, issues);
            Physics3D.Physics3DValidation.Validate(scene, issues);
            Rendering2D.TextValidation.Validate(scene, issues, assets);
            UI.UiValidation.Validate(scene, issues, assets);
            VisualScripting.ScriptValues.Validate(scene, issues, assets);
            Audio.Sounds.ValidateScene(scene, issues, assets);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The hooks are written not to throw; a bug in one must not hide the other results or crash the validator.
            issues.CurrentFile = sceneFile;
            issues.Error(IssueCodes.FileUnreadable, $"Scene validation stopped early: {ex.GetType().Name}: {ex.Message}",
                hint: "This is an engine bug. Report it with the scene file; the checks that ran before it are still valid.");
        }
        finally { issues.CurrentFile = previousFile; }
    }

    private static void CheckStructure(GameProject project, IssueList issues)
    {
        foreach (var folder in GameProject.StandardFolders)
            // Projects made before particle effects existed have no Effects folder; it is made with the first effect.
            if (folder != Particles.ParticleEffect.Folder && !Directory.Exists(Path.Combine(project.RootPath, folder)))
                issues.Warning(IssueCodes.MissingFolder, $"Standard folder '{folder}/' is missing.", hint: $"Create the folder '{folder}/'.");

        var scenesDir = Path.Combine(project.RootPath, GameProject.ScenesFolder);
        if (Directory.Exists(scenesDir))
            foreach (var f in Directory.EnumerateFiles(scenesDir, "*.json", SearchOption.AllDirectories))
                if (!f.EndsWith(EngineInfo.SceneExtension, StringComparison.OrdinalIgnoreCase))
                {
                    issues.CurrentFile = ProjectPaths.ToRelative(project.RootPath, f);
                    issues.Warning(IssueCodes.SceneFileNaming, "JSON file in Scenes/ is ignored because it does not end with '.scene.json'.",
                        hint: "Rename it to <Name>.scene.json if it is a scene.");
                }
        issues.CurrentFile = null;
    }

    /// <summary>Checks that every asset reference in a scene points to an existing asset of the right type.</summary>
    public static void CheckAssetReferences(Scene scene, AssetDatabase assets, IssueList issues, ComponentRegistry registry)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int j = 0; j < o.Components.Count; j++)
            {
                var c = o.Components[j];
                var desc = registry.GetDescriptor(c.GetType());
                if (desc is null) continue;
                foreach (var p in desc.Properties.Where(p => p.Kind == PropertyKind.Asset))
                {
                    var r = (AssetRef)p.GetValue(c)!;
                    if (r.IsEmpty) continue;
                    var path = $"{Serialization.JsonPaths.Component(scene, i, j)}.{p.Name}";
                    var entry = assets.Get(r.Id);
                    if (entry is null)
                    {
                        var candidates = assets.Assets.Where(a => p.AssetType == AssetType.Any || a.Type == p.AssetType).Take(10)
                            .Select(a => $"'{a.Id}' ({a.RelativePath})").ToList();
                        issues.Error(IssueCodes.MissingAsset, $"{desc.Name}.{p.Name} on '{o.Name}' references asset '{r.Id}', which does not exist.", path,
                            candidates.Count > 0 ? $"Use an existing asset id: {string.Join(", ", candidates)}." : "Import the asset with 'tessera import <file> --project <dir>' and use the id it prints.");
                    }
                    else if (p.AssetType != AssetType.Any && entry.Type != p.AssetType)
                        issues.Error(IssueCodes.AssetTypeMismatch, $"{desc.Name}.{p.Name} on '{o.Name}' needs a {p.AssetType} asset but '{entry.RelativePath}' is {entry.Type}.", path);
                }
            }
        }
    }
}
