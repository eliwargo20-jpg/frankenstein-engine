using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Drawings;
using Tessera.Editor.Backups;
using Tessera.Editor.Drawings;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Restoring backups, and renaming and deleting block scripts, in the real window.</summary>
public sealed class BackupEditorTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-restore-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly GameProject _project;
    private readonly MainWindow.MainWindow _w;

    public BackupEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
        _project = ProjectCreator.Create(_dir, "Game", "blank");
        foreach (var id in new[] { "enemy", "hero" })
        {
            var doc = BlockCode.Parse($"script \"{id}\"\nglobal var score = 3\nwhen gameStarts {{\n    score = 111\n}}\n").Document!;
            doc.Id = id;
            SafeFile.WriteAllText(_project.FullPath(FileOf(id)), doc.Serialize());
        }
        _w = new MainWindow.MainWindow { Width = 1300, Height = 800 };
        _w.Show();
        Wait(_w.OpenProjectAsync(_project.ProjectFilePath));
        Session.CreateObject("Hero", null, o => o.AddComponent(new VisualScript { Script = new AssetRef("hero") }));
        Save();
    }

    public void Dispose()
    {
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private static string FileOf(string name) => $"{BlockScriptDocument.Folder}/{name}{BlockScriptDocument.FileExtension}";
    private T Get<T>(string field) => (T)typeof(MainWindow.MainWindow).GetField(field, Private)!.GetValue(_w)!;
    private EditorSession Session => Get<EditorSession>("_session");
    private BlockWorkspace Blocks => Get<BlockWorkspace>("_blocks");
    private bool Exists(string name) => File.Exists(_project.FullPath(FileOf(name)));
    private void Save() { typeof(MainWindow.MainWindow).GetMethod("Save", Private)!.Invoke(_w, null); Run(); Thread.Sleep(3); }
    private static void Run() { for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs(); }
    private void EditBlocks(Action change) { typeof(BlockWorkspace).GetMethod("Edit", Private)!.Invoke(Blocks, ["Edit", change]); Run(); }
    private void AddBlock(string block) => EditBlocks(() => Blocks.Current!.Scripts[0].Body.Add(new BlockNode(block)));

    private static void Wait(Task task)
    {
        for (int i = 0; i < 1000 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "Did not finish.");
        Run();
    }

    private Window Dialog()
    {
        for (int i = 0; i < 1000 && _w.OwnedWindows.Count == 0; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Run();
        return Assert.Single(_w.OwnedWindows);
    }

    private static void Press(Avalonia.Visual of, string button)
    {
        of.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Run();
    }

    private static string TextOf(Window w) => string.Join("\n", w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private BackupsWindow OpenBackups()
    {
        _w.FindControl<MenuItem>("MenuRestore")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.IsType<BackupsWindow>(Dialog());
    }

    /// <summary>Chooses the newest version of something in the window and restores it.</summary>
    private void Restore(string kind, string name)
    {
        var w = OpenBackups();
        var list = w.GetVisualDescendants().OfType<ListBox>().First();
        list.SelectedItem = list.Items.OfType<Control>().Single(c => c.Tag is BackupItem i && i.Kind == kind && i.Name == name);
        Run();
        Press(w, "Restore");
        string Status() => _w.FindControl<TextBlock>("StatusText")!.Text ?? "";
        for (int i = 0; i < 1000 && !Status().StartsWith("Restored", StringComparison.Ordinal); i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.StartsWith($"Restored {kind.ToLowerInvariant()} '{name}'", Status());
        Run();
    }

    private void Delete(string script, string answer)
    {
        Assert.True(Blocks.OpenScriptById(script));
        var task = Blocks.DeleteAsync();
        Press(Dialog(), answer);
        Wait(task);
    }

    [AvaloniaFact]
    public void AnOlderScene_IsRestoredFromTheMenu()
    {
        Session.Delete([Session.Scene.FindByName("Hero")!]);
        Save();
        var w = OpenBackups();
        Assert.Contains("Comes back: Hero", TextOf(w));
        if (Environment.GetEnvironmentVariable("ZZSHOT") is { } file) { using var frame = w.CaptureRenderedFrame(); frame!.Save(file); }
        Press(w, "Cancel");
        Assert.Null(Session.Scene.FindByName("Hero"));
        Restore("Scene", Session.Scene.Name);
        Assert.NotNull(Session.Scene.FindByName("Hero"));
        Assert.False(Session.IsDirty);
        Restore("Scene", Session.Scene.Name); // and back again
        Assert.Null(Session.Scene.FindByName("Hero"));
    }

    [AvaloniaFact]
    public void UnsavedChanges_AreAskedAboutFirst()
    {
        Session.CreateObject("Unsaved", null);
        _w.FindControl<MenuItem>("MenuRestore")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Press(Dialog(), "Cancel");
        Assert.Empty(_w.OwnedWindows);
        Assert.NotNull(Session.Scene.FindByName("Unsaved"));
        Assert.True(Session.IsDirty);
    }

    [AvaloniaFact]
    public void ADeletedScript_ComesBackWithItsLastChanges()
    {
        Session.CreateObject("New", null, o => o.AddComponent(new VisualScript { Script = new AssetRef("hero") })); // not saved yet
        Assert.True(Blocks.OpenScriptById("hero"));
        AddBlock("graphics.hide");
        Assert.Equal(["'Hero' in this scene", "'New' in this scene"], Blocks.UsersOf(Blocks.Current!));

        Delete("hero", "Cancel");
        Assert.True(Exists("hero"));
        Delete("hero", "Delete Script");
        Assert.False(Exists("hero"));
        Assert.Equal(["enemy"], Blocks.ScriptIds);
        Assert.Equal("enemy", Blocks.Current!.Id);
        Assert.Equal("hero", Session.Scene.FindByName("Hero")!.GetComponent<VisualScript>()!.Script.Id);
        Save();
        Assert.False(Exists("hero"));

        Restore("Block script", "hero");
        Assert.True(Blocks.OpenScriptById("hero"));
        Assert.Contains("graphics.hide", Blocks.Current!.Serialize());

        Delete("hero", "Delete Script");
        Delete("enemy", "Delete Script");
        Assert.Null(Blocks.Current);
        Wait(Blocks.DeleteAsync()); // nothing left to delete
    }

    [AvaloniaFact]
    public void RenamingAScript_RenamesItsFile_AndCanBeUndone()
    {
        Assert.True(Blocks.OpenScriptById("hero"));
        EditBlocks(() => Blocks.Current!.Name = "Brave Knight");
        Blocks.SaveDrafts(new DraftStore(_project));
        Assert.True(Exists("hero")); // until it is saved
        Save();
        Assert.True(Exists("BraveKnight"));
        Assert.False(Exists("hero"));
        Assert.Empty(new DraftStore(_project).Find());
        Assert.Equal("hero", Blocks.Current!.Id);
        Blocks.Undo();
        Save();
        Assert.True(Exists("hero"));
        Assert.False(Exists("BraveKnight"));

        EditBlocks(() => Blocks.Current!.Name = "enemy"); // the file of another script
        Save();
        Assert.True(Exists("enemy2"));
        Assert.Equal(2, VisualScriptLibrary.Load(_project.RootPath, new IssueList()).All.Count());
    }

    [AvaloniaFact]
    public void ScriptsChangedInTheAssetList_AreFollowedInLogic()
    {
        var assets = Get<Tessera.Editor.Debugger.BottomPanel>("Bottom").Assets;
        AssetFiles.Rename(Session.Project, Session.Project.Assets.Get("hero")!, "Knight");
        assets.Refresh(rescan: true);
        Run();
        Assert.True(Blocks.OpenScriptById("hero"));
        Assert.Equal("Knight", Blocks.Current!.Name);
        AddBlock("graphics.hide");
        Save();
        Assert.True(Exists("Knight"));
        Assert.False(Exists("hero")); // used to come back here, with the same id

        AssetFiles.MoveToTrash(Session.Project, Session.Project.Assets.Get("hero")!);
        assets.Refresh(rescan: true);
        Run();
        Assert.Equal(["enemy"], Blocks.ScriptIds);
        Save();
        Assert.False(Exists("Knight"));
    }

    [AvaloniaFact]
    public void ADrawing_IsRestoredTogetherWithItsPicture()
    {
        var store = Get<DrawingStore>("_drawings");
        var d = new Drawing { Name = "Slime", Width = 16, Height = 16 };
        d.Costumes.Add(Costume.Empty(CostumeKind.Bitmap, "one", 16, 16));
        store.Add(d);
        string Picture() => Session.Project.Assets.Get(d.Texture)!.FullPath;
        var before = File.ReadAllBytes(Picture());
        Thread.Sleep(3);
        store.Edit(d.Id, "Add", null, x => x.Costumes.Add(Costume.Empty(CostumeKind.Bitmap, "two", 16, 16)));
        Save();
        Assert.NotEqual(before, File.ReadAllBytes(Picture()));

        Restore("Drawing", "Slime");
        Assert.Equal(before, File.ReadAllBytes(Picture()));
        Assert.Single(store.Get(d.Id)!.Costumes);

        Assert.True(store.Delete(d.Id));
        Restore("Drawing", "Slime");
        Assert.Single(store.Get(d.Id)!.Costumes);
        Assert.False(store.IsDirty);
    }
}
