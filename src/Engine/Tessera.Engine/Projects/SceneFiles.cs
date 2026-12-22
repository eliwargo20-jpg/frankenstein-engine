using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Projects;

/// <summary>
/// Changes the scenes of a project as files: rename, duplicate, delete, choose the first one. Works on what is saved, so save
/// open changes before. Changed files are kept in the project's backups first, and deleted ones go to its trash.
/// </summary>
public static class SceneFiles
{
    public const int MaxNameLength = 64;

    /// <summary>Why a scene can't get this name, in plain words, or null when it can. Blocks find scenes by name, so names are different.</summary>
    public static string? WhyNotName(GameProject project, string name, string? sceneId = null)
    {
        name = name.Trim();
        if (name.Length == 0) return "The name can't be empty.";
        if (name.Length > MaxNameLength) return $"The name can have at most {MaxNameLength} characters.";
        if (name.Any(char.IsControl)) return "The name can't have line breaks.";
        return project.Scenes.Any(s => s.Id != sceneId && SceneNames.Same(s.Name, name)) ? $"There is already a scene named '{name}'." : null;
    }

    /// <summary>The name, or with a number behind it when another scene has it: "Level 2", "Level 3".</summary>
    public static string FreeName(GameProject project, string name)
    {
        name = name.Trim();
        if (WhyNotName(project, name) is null) return name;
        var stem = name.TrimEnd("0123456789".ToCharArray()).TrimEnd();
        if (stem.Length == 0) stem = "Scene";
        if (stem.Length > MaxNameLength - 8) stem = stem[..(MaxNameLength - 8)].TrimEnd();
        for (int i = 2; ; i++)
            if (WhyNotName(project, $"{stem} {i}") is null) return $"{stem} {i}";
    }

    /// <summary>Renames a scene, also in every block that names it. Its file keeps its place. Returns how many blocks changed.</summary>
    public static int Rename(GameProject project, string sceneId, string newName)
    {
        newName = newName.Trim();
        if (WhyNotName(project, newName, sceneId) is { } why) throw new ArgumentException(why, nameof(newName));
        var (info, json) = Read(project, sceneId);
        int changed = 0;
        foreach (var doc in VisualScriptLibrary.Load(project.RootPath, new IssueList()).All)
        {
            int here = SceneNames.Rename(doc, info.Name, newName);
            if (here == 0) continue;
            SafeFile.WriteAllText(project.FullPath(doc.RelativePath!), doc.Serialize(), project.BackupPath);
            changed += here;
        }
        json["name"] = newName;
        SafeFile.WriteAllText(project.FullPath(info.RelativePath), Json.Format(json), project.BackupPath);
        project.RefreshScenes(new IssueList());
        return changed;
    }

    /// <summary>Makes a copy of a scene as it is saved. Returns the new scene.</summary>
    public static SceneInfo Duplicate(GameProject project, string sceneId)
    {
        var (info, json) = Read(project, sceneId);
        var name = FreeName(project, info.Name);
        var id = Ids.New();
        json["id"] = id;
        json["name"] = name;
        var stem = $"{GameProject.ScenesFolder}/{GameProject.SafeFileName(name)}";
        var file = stem + EngineInfo.SceneExtension;
        for (int i = 1; File.Exists(project.FullPath(file)); i++) file = $"{stem}_{i}{EngineInfo.SceneExtension}";
        SafeFile.WriteAllText(project.FullPath(file), Json.Format(json));
        project.RefreshScenes(new IssueList());
        return project.FindScene(id) ?? throw new IOException($"The copy '{file}' could not be read back.");
    }

    /// <summary>
    /// Moves a scene to the project's trash and returns that folder. A project always keeps one scene; when the first scene of the game goes, the next one in the list takes its place.
    /// </summary>
    public static string Delete(GameProject project, string sceneId)
    {
        var info = project.FindScene(sceneId) ?? throw new ArgumentException("There is no such scene.", nameof(sceneId));
        if (project.Scenes.Count < 2) throw new InvalidOperationException("A game needs at least one scene.");
        var trash = AssetFiles.MoveToTrash(project, project.FullPath(info.RelativePath));
        project.RefreshScenes(new IssueList());
        if (project.Settings.StartupScene == sceneId && project.Scenes.Count > 0) SetFirst(project, project.Scenes[0].Id);
        return trash;
    }

    /// <summary>Makes a scene the one the game starts with.</summary>
    public static void SetFirst(GameProject project, string sceneId)
    {
        if (project.FindScene(sceneId) is null) throw new ArgumentException("There is no such scene.", nameof(sceneId));
        project.Settings.StartupScene = sceneId;
        project.SaveSettings();
    }

    /// <summary>Places in the project's saved blocks that name this scene, as script names.</summary>
    public static IReadOnlyList<string> UsedBy(GameProject project, SceneInfo scene) =>
        VisualScriptLibrary.Load(project.RootPath, new IssueList()).All
            .Where(d => SceneNames.Uses(d).Any(u => SceneNames.Same(u.Name, scene.Name))).Select(d => d.Name).ToList();

    // The text of the file is changed, not a loaded scene: parts this version can't read stay as they are.
    private static (SceneInfo Info, JsonObject Json) Read(GameProject project, string sceneId)
    {
        var info = project.FindScene(sceneId) ?? throw new ArgumentException("There is no such scene.", nameof(sceneId));
        var root = Json.ParseObject(SafeFile.ReadAllTextLimited(project.FullPath(info.RelativePath)), new IssueList())
            ?? throw new IOException($"{info.RelativePath} can't be read.");
        return (info, root);
    }
}
