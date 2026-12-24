using System.Reflection;
using Avalonia;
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
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>The scene menu above the objects, in the real window: its items are clicked and its dialogs answered.</summary>
public sealed class SceneMenuTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-scenes-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly GameProject _project;
    private readonly string _level;
    private MainWindow.MainWindow _w = null!;

    public SceneMenuTests()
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
        var level = new Scene("Level 2");
        level.CreateObject("Dragon");
        _project.SaveScene(level);
        _level = level.Id;
        var doc = new BlockScriptDocument { Id = "door", Name = "Door" };
        var go = new BlockNode("scene.change");
        go.Inputs["scene"] = new BlockArg(BlockValue.Text("Level 2"));
        var stack = new BlockStack { Event = new BlockNode("events.whenGameStarts") };
        stack.Body.Add(go);
        doc.Scripts.Add(stack);
        SafeFile.WriteAllText(_project.FullPath("VisualScripts/Door" + BlockScriptDocument.FileExtension), doc.Serialize());
    }

    public void Dispose()
    {
        if (_w is not null)
        {
            typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
            _w.Close();
        }
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private T Get<T>(string field) => (T)typeof(MainWindow.MainWindow).GetField(field, Private)!.GetValue(_w)!;
    private EditorSession Session => Get<EditorSession>("_session");
    private HierarchyPanel Panel => _w.GetVisualDescendants().OfType<HierarchyPanel>().Single();

    private void Open()
    {
        _w = new MainWindow.MainWindow { Width = 1300, Height = 800 };
        _w.Show();
        Wait(_w.OpenProjectAsync(_project.ProjectFilePath));
        _w.UpdateLayout();
    }

    private static void Wait(Task task)
    {
        for (int i = 0; i < 500 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "Did not finish.");
    }

    private List<MenuItem> Menu()
    {
        var items = ((MenuFlyout)Panel.SceneButton.Flyout!).Items;
        Panel.FillSceneMenu!(items);
        return items.OfType<MenuItem>().ToList();
    }

    private void Choose(string start)
    {
        var item = Menu().Single(m => ((string)m.Header!).StartsWith(start, StringComparison.Ordinal));
        Assert.True(item.IsEnabled, $"'{item.Header}' is off.");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Answers the open dialog; returns what it said.</summary>
    private string Answer(string button, string? type = null)
    {
        for (int i = 0; i < 200 && _w.OwnedWindows.Count == 0; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        var dialog = Assert.Single(_w.OwnedWindows);
        dialog.UpdateLayout();
        if (type is not null) dialog.GetVisualDescendants().OfType<TextBox>().First().Text = type;
        var text = string.Join("\n", dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        return text;
    }

    private BlockScriptDocument Door() => VisualScriptLibrary.Load(_project.RootPath, new Validation.IssueList()).All.Single(d => d.Id == "door");
    private string DoorGoesTo => SceneNames.Uses(Door()).Single().Name;

    [AvaloniaFact]
    public void ClickingTheSceneName_ShowsTheMenu()
    {
        Open();
        var button = Panel.SceneButton;
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), _w)!.Value;
        _w.MouseMove(at);
        _w.MouseDown(at, MouseButton.Left);
        _w.MouseUp(at, MouseButton.Left);
        for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); _w.UpdateLayout(); }
        var flyout = (MenuFlyout)button.Flyout!;
        Assert.True(flyout.IsOpen);
        Assert.All(flyout.Items.OfType<MenuItem>(), m => Assert.True(m.IsAttachedToVisualTree() && m.Bounds.Height > 0, $"'{m.Header}' is not shown."));
    }

    [AvaloniaFact]
    public void TheMenuListsTheScenes_AndOpensAnother()
    {
        Open();
        var first = Session.Scene.Name;
        Assert.Contains(Menu(), m => (string)m.Header! == $"{first}   (the game starts here)" && m.IsChecked && !m.IsEnabled);
        Choose("Level 2");
        Assert.Equal(_level, Session.Scene.Id);
        Assert.NotNull(Panel.RowOf(Session.Scene.Objects.Single(o => o.Name == "Dragon").Id));
        Choose("Start the Game Here");
        Assert.Equal(_level, ProjectLoader.Open(_project.ProjectFilePath).Project!.Settings.StartupScene);
        Assert.False(Menu().Single(m => (string)m.Header! == "Start the Game Here").IsEnabled);
    }

    [AvaloniaFact]
    public void Rename_RefusesATakenName_AndChangesTheBlocksInTheOpenEditor()
    {
        Open();
        var first = Session.Scene.Name;
        Choose("Level 2");
        Choose("Rename This Scene");
        Answer("OK", first.ToUpperInvariant());
        Assert.Contains("already a scene", Answer("OK"));
        Answer("OK", "Castle");
        Assert.Equal((_level, "Castle"), (Session.Scene.Id, Session.Scene.Name));
        Assert.Equal("Castle", DoorGoesTo);
        var blocks = Get<BlockWorkspace>("_blocks");
        Assert.True(blocks.OpenScriptById("door"));
        Assert.Equal("Castle", SceneNames.Uses(blocks.Current!).Single().Name);
        Assert.False(blocks.IsDirty);
        Assert.Contains(blocks.Suggestions!(BlockSuggestion.Scene), s => s.Item2 == "Castle");
    }

    [AvaloniaFact]
    public void RenamingASound_ChangesTheBlocksInTheOpenEditor()
    {
        SafeFile.WriteAllText(_project.FullPath("Assets/jump.wav"), "x");
        var doc = Door();
        doc.Scripts[0].Body.Add(new BlockNode("sound.play") { Inputs = { ["sound"] = new BlockArg(BlockValue.Text("jump")) } });
        SafeFile.WriteAllText(_project.FullPath(doc.RelativePath!), doc.Serialize());
        Open();
        var blocks = Get<BlockWorkspace>("_blocks");
        Assert.True(blocks.OpenScriptById("door"));
        Assert.Equal([("jump", "jump")], blocks.Suggestions!(BlockSuggestion.Sound));
        var bottom = _w.GetVisualDescendants().OfType<Debugger.BottomPanel>().Single();
        bottom.ShowAssets();
        _w.UpdateLayout();
        var assets = bottom.Assets;
        var rename = (Task)typeof(AssetBrowser.AssetBrowserView).GetMethod("RenameAsync", Private)!.Invoke(assets, [Session.Project.Assets.GetByPath("Assets/jump.wav"), Session])!;
        Answer("OK", "hop");
        Wait(rename);
        Assert.Equal([("hop", "hop")], blocks.Suggestions!(BlockSuggestion.Sound));
        Assert.True(blocks.OpenScriptById("door"));
        Assert.Equal("hop", blocks.Current!.Scripts[0].Body[1].Inputs["sound"].Literal!.Value.AsText());
    }

    [AvaloniaFact]
    public void Rename_AsksAboutUnsavedChangesFirst()
    {
        Open();
        Choose("Level 2");
        Session.CreateObject("Knight", null);
        Choose("Rename This Scene");
        Assert.Contains("Save changes", Answer("Cancel"));
        Assert.Contains(Session.Scene.Objects, o => o.Name == "Knight");
        Assert.Equal("Level 2", Session.Scene.Name);
        Choose("Rename This Scene");
        Answer("Save");
        Answer("OK", "Castle");
        Assert.Contains(Session.Scene.Objects, o => o.Name == "Knight");
        Assert.Equal("Castle", Session.Scene.Name);
    }

    [AvaloniaFact]
    public void NewDuplicateAndDelete()
    {
        Open();
        var start = Session.Scene.Id;
        Choose("New Scene");
        Answer("OK"); // the suggested name is free
        Assert.Equal("Level 3", Session.Scene.Name);
        Choose("Level 2");
        Choose("Duplicate This Scene");
        Assert.Equal("Level 4", Session.Scene.Name);
        Assert.Contains(Session.Scene.Objects, o => o.Name == "Dragon");
        Choose("Delete This Scene");
        Answer("Cancel");
        Assert.Equal(4, Session.Project.Scenes.Count);
        Choose("Delete This Scene");
        Answer("Delete Scene");
        Assert.Equal((start, 3), (Session.Scene.Id, Session.Project.Scenes.Count));
        Choose("Level 2");
        Choose("Delete This Scene");
        Assert.Contains("'Door'", Answer("Delete Scene"));
        Choose("Level 3");
        Choose("Delete This Scene");
        Answer("Delete Scene");
        Assert.False(Menu().Single(m => ((string)m.Header!).StartsWith("Delete", StringComparison.Ordinal)).IsEnabled);
    }
}
