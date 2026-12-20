using System.Numerics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.AssetManagement;
using Tessera.Editor.AssetBrowser;
using Tessera.Editor.Inspector;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Prefabs;
using Tessera.Projects;
using Tessera.SceneManagement;
using TsColor = Tessera.Core.Color;

namespace Tessera.Editor.Tests;

/// <summary>Making, placing, applying and undoing prefabs in the editor, and the asset browser's prefab list.</summary>
public sealed class PrefabEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-prefab-" + Guid.NewGuid().ToString("N"));
    private readonly EditorSession _session;
    private Window? _window;

    public PrefabEditorTests()
    {
        var scene = new Scene("Main");
        var enemy = scene.CreateObject("Enemy");
        enemy.Transform!.Position = new Vector3(2, 1, 0);
        enemy.AddComponent(new SpriteRenderer());
        scene.CreateObject("Eye", enemy.Id).AddComponent(new SpriteRenderer());
        _session = new EditorSession(ProjectCreator.Create(_dir, "Game", "blank"), scene);
    }

    public void Dispose()
    {
        _window?.Close();
        Directory.Delete(_dir, true);
    }

    private GameObject Enemy => _session.Scene.FindByName("Enemy")!;
    private string PrefabFile => _session.Project.FullPath("Prefabs/Enemy.prefab.json");

    [AvaloniaFact]
    public void MakePrefab_SavesTheFile_AndUndoTakesItAway()
    {
        int notified = 0;
        _session.PrefabFilesChanged += () => notified++;
        var prefab = _session.MakePrefab(Enemy)!;
        Assert.True(File.Exists(PrefabFile));
        Assert.NotNull(Enemy.Prefab);
        Assert.Equal(prefab.Id, _session.PrefabOf(_session.Scene.FindByName("Eye")!)!.Value.Prefab.Id);
        Assert.Equal(AssetType.Prefab, _session.Project.Assets.Get(prefab.Id)!.Type); // listed as an asset right away
        Assert.Equal(1, notified);

        _session.Undo();
        Assert.False(File.Exists(PrefabFile));
        Assert.Null(Enemy.Prefab);
        Assert.Null(_session.Prefabs.Get(prefab.Id));
        _session.Redo();
        Assert.True(File.Exists(PrefabFile));
        Assert.NotNull(_session.PrefabOf(Enemy));
        Assert.Equal(3, notified);
    }

    [AvaloniaFact]
    public void ChangesOnACopy_AreKept_AndApplyChangesEveryCopy_WithUndo()
    {
        var prefab = _session.MakePrefab(Enemy)!;
        var second = _session.PlacePrefab(prefab, new Vector2(-4, 0))!;
        Assert.Equal(new Vector3(-4, 0, 0), second.Transform!.Position);
        Assert.Equal(2, _session.Scene.Objects.Count(o => o.Name == "Eye"));

        // Change the colour of the second copy: it is recorded as that copy's own change.
        _session.Execute("tint", () => second.GetComponent<SpriteRenderer>()!.Color = new TsColor(1, 0, 0, 1));
        Assert.Equal(1, PrefabSync.CountChanges(_session.Scene, second));
        Assert.Equal(0, PrefabSync.CountChanges(_session.Scene, Enemy));
        var before = File.ReadAllText(PrefabFile);

        _session.ApplyToPrefab(second);
        Assert.Equal(new TsColor(1, 0, 0, 1), Enemy.GetComponent<SpriteRenderer>()!.Color); // the other copy follows
        Assert.Equal(0, PrefabSync.CountChanges(_session.Scene, second));
        Assert.Equal(new Vector3(2, 1, 0), Enemy.Transform!.Position); // each copy keeps its own place
        Assert.NotEqual(before, File.ReadAllText(PrefabFile));

        _session.Undo(); // puts the prefab file and both copies back
        Assert.Equal(before, File.ReadAllText(PrefabFile));
        Assert.NotEqual(new TsColor(1, 0, 0, 1), _session.Scene.FindByName("Enemy")!.GetComponent<SpriteRenderer>()!.Color);

        _session.RevertToPrefab(_session.Scene.Objects.First(o => o.Id == second.Id));
        Assert.All(_session.Scene.Objects.Where(o => o.Name == "Enemy"), o => Assert.NotEqual(new TsColor(1, 0, 0, 1), o.GetComponent<SpriteRenderer>()!.Color));

        _session.UnlinkFromPrefab(Enemy);
        Assert.Null(Enemy.Prefab);
        Assert.Null(_session.Scene.Objects.First(o => o.Name == "Eye" && o.ParentId == Enemy.Id).Prefab);
    }

    [AvaloniaFact]
    public void Inspector_ShowsThePrefabBar_WithWorkingButtons()
    {
        _session.MakePrefab(Enemy);
        var inspector = new InspectorPanel();
        _window = new Window { Width = 400, Height = 700, Content = inspector };
        _window.Show();
        inspector.Attach(_session);
        _session.Execute("tint", () => Enemy.GetComponent<SpriteRenderer>()!.Color = new TsColor(0, 1, 0, 1));
        _session.Select(Enemy);
        Dispatcher.UIThread.RunJobs();

        var texts = inspector.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("◆ Prefab: Enemy", texts);
        Assert.Contains("1 change of its own (kept when the prefab changes).", texts);
        var revert = inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Revert");
        Assert.True(revert.IsEnabled);
        revert.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, PrefabSync.CountChanges(_session.Scene, Enemy));
    }

    [AvaloniaFact]
    public void AssetBrowser_ListsPrefabs_SearchesAndPlaces()
    {
        var prefab = _session.MakePrefab(Enemy)!;
        var browser = new AssetBrowserView();
        _window = new Window { Width = 900, Height = 400, Content = browser };
        _window.Show();
        browser.Attach(_session);
        Prefab? asked = null;
        browser.PlacePrefabRequested += p => asked = p;
        Dispatcher.UIThread.RunJobs();

        var search = browser.GetVisualDescendants().OfType<TextBox>().Single(t => t.Watermark as string == "Search assets");
        search.Text = "nothing like this";
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Nothing matches the search.", browser.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

        search.Text = "enem";
        browser.Show(prefab.Id);
        Dispatcher.UIThread.RunJobs();
        var place = browser.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Place in Scene");
        place.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(prefab.Id, asked?.Id);
    }
}
