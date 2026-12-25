using Avalonia.Input;
using Avalonia.Headless;
using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

using Tessera.Serialization;

namespace Tessera.Editor.Tests;

/// <summary>A project with one damaged block and one damaged object, opened, edited and saved in the real window.</summary>
public sealed class DamagedFilesEditorTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string ScriptFile = "VisualScripts/Hero.blocks.json";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-damaged-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly GameProject _project;
    private readonly string _sceneFile;
    private MainWindow.MainWindow _w = null!;

    public DamagedFilesEditorTests()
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
        var scene = _project.LoadScene(_project.Settings.StartupScene!, new IssueList())!;
        scene.CreateObject("Lost Dragon");
        scene.CreateObject("Knight");
        _sceneFile = _project.SaveScene(scene);
        Damage(_sceneFile, root =>
        {
            var dragon = root["objects"]!.AsArray().Single(o => (string?)o!["name"] == "Lost Dragon")!.AsObject();
            dragon["idd"] = "dragon";
            dragon.Remove("id");
        });
        SafeFile.WriteAllText(_project.FullPath(ScriptFile), """
            { "formatVersion": 1, "id": "hero", "name": "Hero", "variables": [ { "name": "score", "default": 0 } ], "functions": [],
              "scripts": [ { "id": "a", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
                { "block": "variables.set", "inputs": { "variable": "score", "value": 111 } },
                { "blok": "variables.set", "inputs": { "variable": "score", "value": 333 } },
                { "block": "variables.set", "inputs": { "variable": "score", "value": [444] } } ] } ] }
            """);
        _w = new MainWindow.MainWindow { Width = 1300, Height = 800 };
        _w.Show();
        var open = _w.OpenProjectAsync(_project.ProjectFilePath);
        for (int i = 0; i < 500 && !open.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(open.IsCompletedSuccessfully, open.Exception?.ToString() ?? "Did not finish.");
        Run();
    }

    public void Dispose()
    {
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private void Damage(string file, Action<JsonNode> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(_project.FullPath(file)))!;
        change(root);
        File.WriteAllText(_project.FullPath(file), root.ToJsonString());
    }

    private T Get<T>(string field) => (T)typeof(MainWindow.MainWindow).GetField(field, Private)!.GetValue(_w)!;
    private EditorSession Session => Get<EditorSession>("_session");
    private BlockWorkspace Blocks => Get<BlockWorkspace>("_blocks");
    private MenuItem RemoveItem => _w.FindControl<MenuItem>("MenuRemoveDamage")!;
    private void Run() { Dispatcher.UIThread.RunJobs(); _w.UpdateLayout(); }
    private void Save() { typeof(MainWindow.MainWindow).GetMethod("Save", Private)!.Invoke(_w, null); Run(); }
    private string Scene => File.ReadAllText(_project.FullPath(_sceneFile));
    private string Script => File.ReadAllText(_project.FullPath(ScriptFile));
    private void ShowBlocks() { _w.FindControl<TabControl>("Workspaces")!.SelectedItem = _w.FindControl<TabItem>("TabBlocks"); Blocks.OpenScriptById("hero"); Run(); }

    [AvaloniaFact]
    public void SavingAfterAnEdit_KeepsTheDamagedObject()
    {
        Assert.True(Session.HasDamage);
        Assert.True(RemoveItem.IsVisible);
        Assert.DoesNotContain(Session.Scene.Objects, o => o.Name == "Lost Dragon");

        Session.CreateObject("New", null);
        Session.Undo();
        Session.Redo();
        Save();
        Assert.Contains("\"New\"", Scene);
        Assert.Contains("\"idd\": \"dragon\"", Scene);
        Assert.Contains("Lost Dragon", Scene);
        Assert.False(Session.IsDirty);

        // Playing from the editor runs what can be read; the file on disk still counts as damaged.
        File.Delete(_project.FullPath(ScriptFile));
        var play = Path.Combine(_dir, "play.scene.json");
        File.WriteAllText(play, Session.SerializeForPlay());
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = _project.RootPath, SceneFile = play }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        Assert.Contains(game!.Scene.Objects, o => o.Name == "Knight");
        Assert.False(ProjectValidator.Validate(_project.RootPath).IsValid);

        RemoveItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Run();
        Assert.False(RemoveItem.IsVisible);
        Session.Undo();
        Run();
        Assert.True(RemoveItem.IsVisible);
        Session.Redo();
        Save();
        Assert.DoesNotContain("Lost Dragon", Scene);
        Assert.Contains("Knight", Scene);
    }

    [AvaloniaFact]
    public void SavingAfterAnEdit_KeepsTheDamagedBlocks()
    {
        ShowBlocks();
        Assert.Contains("damaged parts are kept", Blocks.StatusText);
        Assert.DoesNotContain(" 0 error(s)", Blocks.StatusText);
        Assert.Equal(2, Blocks.Current!.AllNodes().Count(n => n.IsDamaged));

        var edit = typeof(BlockWorkspace).GetMethod("Edit", Private)!;
        edit.Invoke(Blocks, ["Add", (Action)(() => Blocks.Current!.Scripts[0].Body.Insert(0, new BlockNode("graphics.hide")))]);
        Blocks.Undo();
        Blocks.Redo();
        Save();
        Assert.Contains("graphics.hide", Script);
        Assert.Contains("\"blok\": \"variables.set\"", Script);
        Assert.Contains("333", Script);
        Assert.Contains("444", Script);
        Assert.False(Blocks.IsDirty);

        var button = Blocks.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Remove Damaged Parts");
        Assert.True(button.IsVisible);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Run();
        Assert.False(button.IsVisible);
        Assert.DoesNotContain("damaged", Blocks.StatusText);
        Assert.Contains(" 0 error(s)", Blocks.StatusText);
        Save();
        Assert.DoesNotContain("333", Script);
        Assert.Contains("111", Script);
    }

    [AvaloniaFact]
    public void Cutting_NeverLosesDamagedParts()
    {
        void Cut()
        {
            _w.KeyPressQwerty(PhysicalKey.X, RawInputModifiers.Control);
            Run();
            for (int i = 0; i < 500 && !Get<Task>("_copying").IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
            Run();
            Assert.StartsWith("Not cut", _w.FindControl<TextBlock>("StatusText")!.Text);
        }
        var root = JsonNode.Parse(new SceneSerializer().Serialize(Session.Scene))!;
        root["objects"]!.AsArray().Single(o => (string?)o!["name"] == "Knight")!["active"] = "maybe";
        Session.ReplaceScene(new SceneSerializer().Deserialize(root.ToJsonString(), new IssueList())!, "Damage");
        Session.Select(Session.Scene.FindByName("Knight"));
        Cut();
        Assert.Contains("maybe", new SceneSerializer().Serialize(Session.Scene));

        ShowBlocks();
        Blocks.Canvas.Reveal(Blocks.Current!.Scripts[0].Body[0]); // the damaged ones are below it
        Cut();
        Assert.Contains("333", Blocks.Current!.Serialize());
        Assert.Contains("444", Blocks.Current!.Serialize());
    }

    [AvaloniaFact]
    public void ADamagedBlock_CanBeDeletedLikeAnyOther()
    {
        ShowBlocks();
        var damaged = Blocks.Current!.Scripts[0].Body[1];
        Assert.True(damaged.IsDamaged);
        Blocks.Canvas.Reveal(damaged);
        Blocks.DeleteSelected();
        Run();
        Assert.DoesNotContain("333", Blocks.Current!.Serialize());
        Assert.Contains("444", Blocks.Current.Serialize());
        if (Environment.GetEnvironmentVariable("ZZSHOT") is { } file)
        {
            Blocks.Undo();
            Run();
            using var frame = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(_w);
            frame!.Save(file);
        }
    }
}
