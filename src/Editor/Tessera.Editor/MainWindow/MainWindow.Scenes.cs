using Avalonia.Controls;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Editor.MainWindow;

/// <summary>The scenes of the open project: switching, making, renaming, copying, deleting and choosing the first one.</summary>
public partial class MainWindow
{
    private void SetUpScenes()
    {
        MenuNewScene.Click += async (_, _) => await NewSceneAsync();
        MenuOpenScene.SubmenuOpened += (_, _) => FillSceneMenu();
        MenuOpenScene.Items.Add(new MenuItem { Header = "(no project)" });
        MenuPlayFirst.Click += (_, _) => Play(fromFirst: true);
        Hierarchy.FillSceneMenu = FillScenePicker;
    }

    private bool SceneIsSaved => _session is { } s && s.Project.FindScene(s.Scene.Id) is not null;

    /// <summary>The scene the exported game starts with.</summary>
    private static SceneInfo? FirstScene(GameProject project) => project.FindScene(project.Settings.StartupScene) ?? project.Scenes.FirstOrDefault();

    private IEnumerable<MenuItem> SceneItems()
    {
        var project = _session!.Project;
        var first = FirstScene(project)?.Id;
        foreach (var info in project.Scenes)
        {
            bool open = info.Id == _session.Scene.Id;
            var mi = new MenuItem { Header = info.Name + (info.Id == first ? "   (the game starts here)" : ""), IsEnabled = !open, ToggleType = MenuItemToggleType.Radio, IsChecked = open };
            ToolTip.SetTip(mi, info.RelativePath);
            mi.Click += async (_, _) => await OpenSceneAsync(info.Id);
            yield return mi;
        }
    }

    private void FillSceneMenu()
    {
        MenuOpenScene.Items.Clear();
        if (_session is null) { MenuOpenScene.Items.Add(new MenuItem { Header = "(no project)", IsEnabled = false }); return; }
        foreach (var mi in SceneItems()) MenuOpenScene.Items.Add(mi);
    }

    /// <summary>The menu of the scene name above the objects: all scenes, and what can be done with the open one.</summary>
    private void FillScenePicker(ItemCollection items)
    {
        items.Clear();
        if (_session is not { } session) return;
        foreach (var mi in SceneItems()) items.Add(mi);
        items.Add(new Separator());
        void Add(string header, Func<Task> run, bool enabled = true, string? tip = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (tip is not null) { ToolTip.SetTip(mi, tip); ToolTip.SetShowOnDisabled(mi, true); }
            mi.Click += async (_, _) => await run();
            items.Add(mi);
        }
        bool isFirst = FirstScene(session.Project)?.Id == session.Scene.Id;
        Add("New Scene…", NewSceneAsync);
        Add("Rename This Scene…", RenameSceneAsync, tip: "Blocks that go to this scene get the new name too");
        Add("Duplicate This Scene", DuplicateSceneAsync, tip: "Makes a copy, for example as a start for the next level");
        Add("Start the Game Here", () => { MakeFirstScene(); return Task.CompletedTask; }, SceneIsSaved && !isFirst, isFirst ? "The game already starts with this scene" : "Makes this the first scene of the finished game");
        Add("Delete This Scene…", DeleteSceneAsync, session.Project.Scenes.Count > 1, session.Project.Scenes.Count > 1 ? null : "A game needs at least one scene");
    }

    private async Task<string?> AskSceneNameAsync(string title, string name, string? sceneId)
    {
        while (_session is { } session)
        {
            if (await Dialogs.Prompt(this, title, "Scene name (blocks use it to find the scene)", name) is not { } typed) return null;
            name = typed.Trim();
            if (SceneFiles.WhyNotName(session.Project, name, sceneId) is not { } why) return name;
            await Dialogs.Ask(this, title, why, "OK");
        }
        return null;
    }

    private async Task NewSceneAsync()
    {
        if (_session is null || !await ConfirmDiscardAsync()) return;
        if (await AskSceneNameAsync("New Scene", SceneFiles.FreeName(_session.Project, "Level 2"), null) is not { } name) return;
        var scene = new Scene(name);
        scene.CreateObject("Main Camera").AddComponent(new Camera());
        AttachSession(new EditorSession(_session.Project, scene));
        Save();
    }

    private async Task OpenSceneAsync(string id)
    {
        if (_session is null || !await ConfirmDiscardAsync()) return;
        if (ShowScene(id)) await OfferRecoveryAsync();
    }

    /// <summary>Reads a scene and opens it, together with the project's blocks and other files as they are now on disk.</summary>
    private bool ShowScene(string id)
    {
        var issues = new IssueList();
        var project = _session!.Project;
        var scene = project.LoadScene(id, issues);
        if (scene is not null)
        {
            WarnAboutDamage(scene);
            AttachSession(new EditorSession(project, scene));
        }
        Bottom.ShowProblems(issues.Items, issues.HasErrors); // attaching empties the list
        if (scene is null) return false;
        return true;
    }

    /// <summary>These change files, so nothing may be unsaved, and the scene must have a file.</summary>
    private async Task<bool> SettleAsync()
    {
        if (_session is null || !await ConfirmDiscardAsync()) return false;
        if (!SceneIsSaved) Save();
        return SceneIsSaved;
    }

    private bool TryChangeScenes(string what, Action change)
    {
        try { change(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Log.Error("scene", $"Could not {what} the scene: {ex.Message}");
            Bottom.ShowConsole();
            return false;
        }
    }

    private async Task RenameSceneAsync()
    {
        if (!await SettleAsync()) return;
        var scene = _session!.Project.FindScene(_session.Scene.Id)!;
        if (await AskSceneNameAsync("Rename Scene", scene.Name, scene.Id) is { } name && name != scene.Name) RenameScene(name);
    }

    private void RenameScene(string name)
    {
        var (project, id, old) = (_session!.Project, _session.Scene.Id, _session.Scene.Name);
        int blocks = 0;
        bool done = TryChangeScenes("rename", () => blocks = SceneFiles.Rename(project, id, name));
        ShowScene(id);
        if (done) Log.Info("scene", $"Renamed scene '{old}' to '{name}'" + (blocks > 0 ? $", also in {blocks} block{(blocks == 1 ? "" : "s")}." : "."));
    }

    private async Task DuplicateSceneAsync() { if (await SettleAsync()) DuplicateScene(); }

    private void DuplicateScene()
    {
        SceneInfo? copy = null;
        if (!TryChangeScenes("duplicate", () => copy = SceneFiles.Duplicate(_session!.Project, _session.Scene.Id))) return;
        ShowScene(copy!.Id);
        Log.Info("scene", $"Made scene '{copy.Name}'. It uses the same block scripts as the scene it was made from.");
    }

    private void MakeFirstScene()
    {
        if (_session is null || !SceneIsSaved || !TryChangeScenes("choose", () => SceneFiles.SetFirst(_session.Project, _session.Scene.Id))) return;
        Log.Info("scene", $"The game now starts with '{_session.Scene.Name}'.");
        Hierarchy.Rebuild();
    }

    private async Task DeleteSceneAsync()
    {
        if (!await SettleAsync()) return;
        var project = _session!.Project;
        var scene = project.FindScene(_session.Scene.Id)!;
        var users = SceneFiles.UsedBy(project, scene);
        var message = $"Delete the scene '{scene.Name}' with its {_session.Scene.Objects.Count} objects?\n\nIt moves to the project's trash folder (.tessera/trash), so it can be put back."
            + (FirstScene(project)?.Id == scene.Id ? "\n\nThe game starts with this scene. Another scene will be the first one." : "")
            + (users.Count > 0 ? $"\n\nBlocks in {string.Join(", ", users.Take(5).Select(u => $"'{u}'"))} go to this scene. They will do nothing until you choose another one." : "");
        if (await Dialogs.Ask(this, "Delete Scene", message, "Delete Scene", "Cancel") == "Delete Scene") DeleteScene();
    }

    private void DeleteScene()
    {
        var (project, scene) = (_session!.Project, _session.Scene);
        var trash = "";
        if (!TryChangeScenes("delete", () => trash = SceneFiles.Delete(project, scene.Id))) return;
        _session.DiscardRecovery();
        Log.Info("scene", $"Deleted scene '{scene.Name}'. It is in {trash}.");
        ShowScene(FirstScene(project)!.Id);
    }
}
