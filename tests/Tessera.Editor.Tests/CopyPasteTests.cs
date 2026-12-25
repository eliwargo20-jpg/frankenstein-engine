using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.Hierarchy;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Cut, copy and paste in the real window, with keys and menus.</summary>
public sealed class CopyPasteTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-copy-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly string _level;
    private readonly GameProject _project, _other;
    private readonly MainWindow.MainWindow _w;

    public CopyPasteTests()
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
        _other = ProjectCreator.Create(_dir, "Other", "blank");
        var level = new Scene("Level 2");
        _project.SaveScene(level);
        _level = level.Id;
        Script("hero", "script \"hero\"\nglobal var score = 3\nwhen gameStarts {\n    score = 1\n    score = 2\n    score = 4\n}\n");
        Script("enemy", "script \"enemy\"\nwhen gameStarts {\n}\n");
        _w = new MainWindow.MainWindow { Width = 1300, Height = 800 };
        _w.Show();
        Wait(_w.OpenProjectAsync(_project.ProjectFilePath));
        var hero = Session.CreateObject("Hero", null, o => o.AddComponent(new VisualScript { Script = new AssetRef("hero") }));
        Session.CreateObject("Hat", hero.Id);
        Session.Select(hero);
        Run();
    }

    private void Script(string id, string code)
    {
        var doc = BlockCode.Parse(code).Document!;
        doc.Id = id;
        SafeFile.WriteAllText(_project.FullPath($"VisualScripts/{id}{BlockScriptDocument.FileExtension}"), doc.Serialize());
    }

    public void Dispose()
    {
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private T Get<T>(string field) => (T)typeof(MainWindow.MainWindow).GetField(field, Private)!.GetValue(_w)!;
    private EditorSession Session => Get<EditorSession>("_session");
    private BlockWorkspace Blocks => Get<BlockWorkspace>("_blocks");
    private string Status => _w.FindControl<TextBlock>("StatusText")!.Text!;
    private string[] Names => Session.Scene.Objects.Where(o => o.Name != "Main Camera").Select(o => o.Name).ToArray();

    private static void Run() { for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs(); }

    private static void Wait(Task task)
    {
        for (int i = 0; i < 500 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "Did not finish.");
    }

    /// <summary>The clipboard answers a moment later.</summary>
    private void Finish() { Run(); Wait(Get<Task>("_copying")); Run(); }
    private void Ctrl(PhysicalKey key) { _w.KeyPressQwerty(key, RawInputModifiers.Control); Finish(); }
    private void Clip(string text) => Wait(_w.Clipboard!.SetTextAsync(text));
    private void Tab(string name) { _w.FindControl<TabControl>("Workspaces")!.SelectedItem = _w.FindControl<TabItem>(name); Run(); }
    private void Click(string menu) { _w.FindControl<MenuItem>(menu)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Finish(); }

    private BlockScriptDocument OpenScript(string id)
    {
        Tab("TabBlocks");
        Assert.True(Blocks.OpenScriptById(id));
        Run();
        return Blocks.Current!;
    }

    [AvaloniaFact]
    public void Objects_CopyAndPasteWithKeys_IsOneUndoStep()
    {
        Ctrl(PhysicalKey.C);
        Assert.StartsWith("Copied 'Hero'", Status);
        Ctrl(PhysicalKey.V);
        Assert.Equal(["Hero", "Hat", "Hero (1)", "Hat"], Names);
        Assert.Equal("Hero (1)", Session.Selected!.Name);
        Assert.Equal("Pasted 'Hero (1)'.", Status);
        Ctrl(PhysicalKey.Z);
        Assert.Equal(["Hero", "Hat"], Names);
        Ctrl(PhysicalKey.Y);
        Assert.Equal(4, Names.Length);
    }

    [AvaloniaFact]
    public void QuickKeys_PasteWhatWasJustCopied()
    {
        Clip("Hello!");
        foreach (var key in new[] { PhysicalKey.C, PhysicalKey.V, PhysicalKey.V }) _w.KeyPressQwerty(key, RawInputModifiers.Control);
        Finish();
        Assert.Equal(["Hero", "Hat", "Hero (2)", "Hat", "Hero (1)", "Hat"], Names);
    }

    [AvaloniaFact]
    public void Objects_CutInOneScene_ArriveInAnotherSceneAndProject()
    {
        Ctrl(PhysicalKey.X);
        Assert.Empty(Names);
        Assert.Equal("Cut Hero", Session.UndoDescription);
        Session.Save();
        Wait((Task)typeof(MainWindow.MainWindow).GetMethod("OpenSceneAsync", Private)!.Invoke(_w, [_level])!);
        Assert.Equal("Level 2", Session.Scene.Name);
        Click("MenuPaste");
        Assert.Equal(["Hero", "Hat"], Names);
        Assert.Equal("Pasted 'Hero'.", Status); // the script is a file of this project
        Session.Save();
        Wait(_w.OpenProjectAsync(_other.ProjectFilePath));
        Ctrl(PhysicalKey.V);
        Assert.Contains("Hero", Names);
        Assert.Contains("see the Console", Status); // the script is not in that project
    }

    [AvaloniaFact]
    public void HierarchyMenu_CutsCopiesAndPastesInside()
    {
        var panel = _w.GetVisualDescendants().OfType<HierarchyPanel>().Single();
        void Choose(GameObject on, string what)
        {
            typeof(HierarchyPanel).GetField("_menuFor", Private)!.SetValue(panel, on);
            var items = new MenuFlyout().Items;
            typeof(HierarchyPanel).GetMethod("FillRowMenu", Private)!.Invoke(panel, [items]);
            items.OfType<MenuItem>().Single(m => m.Header as string == what).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Finish();
        }
        var hero = Session.Scene.FindByName("Hero")!;
        var box = Session.CreateObject("Box", null);
        Choose(Session.Scene.FindByName("Hat")!, "Cut");
        Assert.Equal(["Hero", "Box"], Names);
        Choose(box, "Paste Inside");
        Assert.Equal(box.Id, Session.Scene.FindByName("Hat")!.ParentId);
        Choose(hero, "Copy");
        Assert.StartsWith("Copied 'Hero'", Status);
    }

    [AvaloniaFact]
    public void PartOfAPrefabCopy_IsAnOrdinaryObjectOnItsOwn_ButAWholeCopyStaysLinked()
    {
        var hero = Session.Scene.FindByName("Hero")!;
        Session.MakePrefab(hero);
        Session.Select(hero);
        Ctrl(PhysicalKey.C);
        Ctrl(PhysicalKey.V);
        Assert.Equal(hero.Prefab!.PrefabId, Session.Selected!.Prefab!.PrefabId);
        Session.Select(Session.Scene.GetChildren(hero.Id).Single());
        Ctrl(PhysicalKey.C);
        Session.Save();
        Wait((Task)typeof(MainWindow.MainWindow).GetMethod("OpenSceneAsync", Private)!.Invoke(_w, [_level])!);
        Ctrl(PhysicalKey.V);
        Assert.Equal(("Hat", null), (Session.Selected!.Name, Session.Selected.Prefab));
    }

    [AvaloniaFact]
    public void OtherContent_ChangesNothing_AndSaysWhy()
    {
        Clip("Hello!");
        Ctrl(PhysicalKey.V);
        Assert.Equal("There is nothing to paste. Select an object and press Ctrl+C first.", Status);
        Assert.Equal(["Hero", "Hat"], Names);
        Ctrl(PhysicalKey.C);
        var doc = OpenScript("hero");
        var before = doc.Serialize();
        Ctrl(PhysicalKey.V);
        Assert.Equal("You copied objects. Open Scene to paste them.", Status);
        Assert.Equal(before, Blocks.Current!.Serialize());
    }

    [AvaloniaFact]
    public void TextFields_KeepTheirOwnCopyAndPaste()
    {
        var name = _w.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "Hero");
        name.Focus();
        name.SelectAll();
        Ctrl(PhysicalKey.C);
        var read = _w.Clipboard!.GetTextAsync();
        Wait(read);
        Assert.Equal("Hero", read.Result);
        Ctrl(PhysicalKey.V);
        Assert.Equal(["Hero", "Hat"], Names);
    }

    [AvaloniaFact]
    public void Blocks_CutFromOneScript_BringTheirVariableIntoAnother()
    {
        var hero = OpenScript("hero");
        Blocks.Canvas.Reveal(hero.Scripts[0].Body[1]);
        Ctrl(PhysicalKey.X);
        Assert.Single(Blocks.Current!.Scripts[0].Body); // with the block below it, like copying
        var enemy = OpenScript("enemy");
        Ctrl(PhysicalKey.V);
        Assert.Equal(2, enemy.Scripts.Count);
        Assert.Equal(2, enemy.Scripts[1].Body.Count);
        Assert.Equal("score", Assert.Single(enemy.Variables).Name);
        Assert.Contains("Also added what they use: score.", Status);
        Assert.Same(enemy.Scripts[1].Body[0], Blocks.Canvas.Selected!.Node);
        Ctrl(PhysicalKey.V); // not exactly on top of the first
        Assert.NotEqual(enemy.Scripts[1].Position, enemy.Scripts[2].Position);
        Ctrl(PhysicalKey.Z);
        Ctrl(PhysicalKey.Z);
        Assert.Single(Blocks.Current!.Scripts);
        Assert.Empty(Blocks.Current!.Variables);
        OpenScript("hero");
        Ctrl(PhysicalKey.Z);
        Assert.Equal(3, Blocks.Current!.Scripts[0].Body.Count);
        Assert.Equal(["Hero", "Hat"], Names);
    }

    [AvaloniaFact]
    public void EditMenu_ActsOnTheOpenWorkspaceOnly()
    {
        var hero = OpenScript("hero");
        Blocks.Canvas.Reveal(hero.Scripts[0].Body[2]);
        Click("MenuDuplicate"); // used to duplicate the object in the scene behind it
        Assert.Equal(2, hero.Scripts.Count);
        Assert.Equal(["Hero", "Hat"], Names);
        foreach (var tab in new[] { "TabEffects", "TabAnimation" })
        {
            Tab(tab);
            Assert.All(new[] { "MenuCut", "MenuCopy", "MenuPaste", "MenuDuplicate", "MenuDelete" }, m => Assert.False(_w.FindControl<MenuItem>(m)!.IsEnabled));
            Ctrl(PhysicalKey.X);
            Click("MenuDelete");
            Assert.Equal(["Hero", "Hat"], Names);
        }
        Tab("TabScene");
        Assert.True(_w.FindControl<MenuItem>("MenuCut")!.IsEnabled);
    }
}
