using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.AssetBrowser;
using Tessera.Editor.Inspector;
using Tessera.Editor.Materials;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>Making and changing materials in the editor.</summary>
public sealed class MaterialWindowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-mat-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;

    public MaterialWindowTests() { Directory.CreateDirectory(_dir); _project = ProjectLoader.Open(ProjectCreator.Create(_dir, "Game", "3d").RootPath, createMissingMeta: true).Project!; }
    public void Dispose() => Directory.Delete(_dir, true);

    private Material Grass() => MaterialLibrary.Load(_project.RootPath, new IssueList()).Get("mat-grass")!;
    private MaterialWindow Open() { var w = new MaterialWindow(_project, Grass()); w.Show(); Run(); return w; }
    private static void Run() { for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs(); }
    private static Button Find(Visual w, string label) => w.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);
    private static void Click(Visual w, string label) { var b = Find(w, label); Assert.True(b.IsEnabled, label); b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Run(); }
    private static T Named<T>(Visual w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);

    [AvaloniaFact]
    public void ChangesUndoAndSave()
    {
        var path = _project.FullPath("Materials/Grass.material.json");
        var before = File.ReadAllText(path);
        var w = Open();
        Assert.False(Find(w, "Save").IsEnabled);
        Named<Slider>(w, "Roughness").Value = 50;
        Named<Slider>(w, "Roughness").Value = 30; // the same drag
        Run();
        Assert.Equal(0.3f, w.Material.Roughness);
        Click(w, "Metal");
        Assert.Equal((1f, 0.45f), (w.Material.Metallic, w.Material.Roughness));
        Assert.Equal(100, Named<Slider>(w, "Metal").Value);
        Click(w, "Undo");
        Assert.Equal((0f, 0.3f), (w.Material.Metallic, w.Material.Roughness));
        Click(w, "Undo");
        Assert.Equal(1f, w.Material.Roughness);
        Assert.False(w.IsDirty);
        Assert.False(Find(w, "Undo").IsEnabled);
        w.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control);
        Run();
        Assert.Equal(0.3f, w.Material.Roughness);
        Assert.Equal(before, File.ReadAllText(path)); // nothing is written before Save
        Click(w, "Save");
        Assert.True(w.WasSaved);
        Assert.Equal(0.3f, Grass().Roughness);
        Assert.Equal(before, File.ReadAllText(ProjectBackups.Find(_project, out _).Single(b => b.Name == "Grass").Copies[0].File));
        w.Close();
        Assert.False(w.IsVisible);
    }

    [AvaloniaFact]
    public void AMaterialCanBeSeeThrough_AndStaysSoWhenItsColorChanges()
    {
        var w = Open();
        Assert.Equal(100, Named<Slider>(w, "Solid").Value);
        Named<Slider>(w, "Solid").Value = 30;
        Click(w, "Metal");
        Assert.Equal(0.3f, w.Material.BaseColor.A, 0.001);
        Click(w, "Save");
        Assert.Equal(0.3f, Grass().BaseColor.A, 0.01);
        w.Close();
        w = Open();
        Assert.Equal(30, Math.Round(Named<Slider>(w, "Solid").Value));
        w.Close();
    }

    [AvaloniaFact]
    public void PictureRepeatAndUnlit_AreSet_AndWrongNumbersAreRefused()
    {
        File.Copy(MakePng(), _project.FullPath("Assets/tiles.png"), true);
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        var w = Open();
        var choice = Named<ComboBox>(w, "Picture");
        choice.SelectedItem = "Assets/tiles.png";
        Run();
        Assert.Equal(_project.Assets.GetByPath("Assets/tiles.png")!.Id, w.Material.Texture.Id);
        var across = Named<TextBox>(w, "Repeat across");
        across.Focus(); across.Text = "4,5"; w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); Run();
        Assert.Equal(new System.Numerics.Vector2(4.5f, 1), w.Material.Tiling);
        across.Text = "many"; w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); Run();
        Assert.Equal("4.5", across.Text);
        w.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
        Run();
        Assert.True(w.Material.Unlit);
        Assert.False(Named<Slider>(w, "Metal").IsEffectivelyEnabled); // it would do nothing
        choice.SelectedIndex = 0;
        Run();
        Assert.True(w.Material.Texture.IsEmpty);
        Assert.True(w.Save());
        w.Close();
    }

    private string MakePng()
    {
        var file = Path.Combine(_dir, "p.png");
        using var b = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(4, 4), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        b.Save(file);
        return file;
    }

    [AvaloniaFact]
    public void DraggingThePreview_TurnsIt()
    {
        var w = Open();
        var p = w.GetVisualDescendants().OfType<MaterialPreview>().Single();
        var at = p.TranslatePoint(new Point(p.Bounds.Width / 2, p.Bounds.Height / 2), w)!.Value;
        var before = p.Turned;
        w.MouseDown(at, MouseButton.Left); w.MouseMove(at + new Vector(50, 0)); w.MouseUp(at + new Vector(50, 0), MouseButton.Left);
        Run();
        Assert.Equal(before.Yaw + 35, p.Turned.Yaw, 1);
        Assert.NotNull(w.CaptureRenderedFrame());
        w.Close();
    }

    [AvaloniaFact]
    public void TheInspector_MakesAMaterialForAShape_AndOpensTheOneItHas()
    {
        var scene = new Scene("S") { Dimension = SceneDimension.ThreeD };
        var o = scene.CreateObject("Box");
        o.AddComponent(new MeshRenderer());
        var session = new EditorSession(_project, scene);
        var inspector = new InspectorPanel();
        var w = new Window { Width = 400, Height = 800, Content = inspector };
        w.Show();
        inspector.Attach(session);
        session.Select(o);
        Run();
        string? asked = null, opened = null;
        inspector.NewMaterialRequested += (name, use) => { asked = name; use("mat-gem"); };
        inspector.EditMaterialRequested += id => opened = id;
        Click(w, "New…");
        Assert.Equal(("Box", "mat-gem"), (asked, o.GetComponent<MeshRenderer>()!.Material.Id));
        inspector.Rebuild();
        Run();
        Click(w, "Edit…");
        Assert.Equal("mat-gem", opened);
        w.Close();
    }

    [AvaloniaFact]
    public void Assets_ShowMaterialsAsBalls_AndOfferToEditThem()
    {
        var view = new AssetBrowserView();
        var w = new Window { Width = 1000, Height = 500, Content = view };
        w.Show();
        view.Attach(new EditorSession(_project, new Scene("S")));
        string? opened = null;
        bool wanted = false;
        view.EditMaterialRequested += id => opened = id;
        view.NewMaterialRequested += () => wanted = true;
        view.Show("mat-hero");
        for (int i = 0; i < 400 && view.GetVisualDescendants().OfType<Image>().Count(x => x.Source is not null) < 7; i++) { Run(); Thread.Sleep(5); }
        Assert.Equal(7, view.GetVisualDescendants().OfType<Image>().Count(x => x.Source is not null)); // six in the list, one large
        Click(w, "Edit Material…");
        Assert.Equal("mat-hero", opened);
        Click(w, "New Material…");
        Assert.True(wanted);
        w.Close();
    }
}
