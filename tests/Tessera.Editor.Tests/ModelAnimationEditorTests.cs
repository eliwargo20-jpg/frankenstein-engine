using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Animation;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering3D;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>Animated 3D models in the real window: placing them, choosing an animation and looking at it.</summary>
public sealed class ModelAnimationEditorTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-models-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly GameProject _project;
    private readonly MainWindow.MainWindow _w;

    public ModelAnimationEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
        _project = ProjectCreator.Create(_dir, "Game", "character");
        _w = new MainWindow.MainWindow { Width = 1400, Height = 850 };
        _w.Show();
        Wait(_w.OpenProjectAsync(_project.ProjectFilePath));
    }

    public void Dispose()
    {
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private EditorSession Session => (EditorSession)typeof(MainWindow.MainWindow).GetField("_session", Private)!.GetValue(_w)!;
    private static void Run() { for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs(); }
    private static void Wait(Task task)
    {
        for (int i = 0; i < 1000 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "Did not finish.");
        Run();
    }

    private IEnumerable<T> InInspector<T>() where T : Control => _w.Inspector.GetVisualDescendants().OfType<T>();
    private void Press(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Run(); }
    private GameObject Select(string name) { var o = Session.Scene.FindByName(name)!; Session.Select(o); Run(); return o; }
    private float Top(GameObject o)
    {
        var assets = Session.Project.Assets;
        var mesh = MeshLibrary.Shared(assets).Get(assets, o.GetComponent<MeshRenderer>()!.Model.Id)!;
        return o.GetComponent<ModelAnimator>()!.PoseFor(mesh)!.Corners().Points.Max(p => p.Y);
    }

    [AvaloniaFact]
    public void AnAnimation_IsChosenFromTheModelsOwn_AndCanBeUndone()
    {
        var animator = Select("Robot").GetComponent<ModelAnimator>()!;
        var choice = InInspector<ComboBox>().Single(c => c.Items.Contains("(the first one: Idle)"));
        Assert.Equal("Idle", choice.SelectedItem);
        choice.SelectedItem = "Walk";
        Run();
        Assert.Equal("Walk", animator.Animation);
        Session.Undo();
        Run();
        Assert.Equal("Idle", Session.Scene.FindByName("Robot")!.GetComponent<ModelAnimator>()!.Animation);
    }

    [AvaloniaFact]
    public void ThePreview_MovesTheModel_AndLeavesTheSceneAsItWas()
    {
        var robot = Select("Robot");
        var before = Session.Scene.FindByName("Robot")!.GetComponent<ModelAnimator>()!;
        float standing = Top(robot);
        var animations = InInspector<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Animation to look at");
        var play = ((DockPanel)animations.Parent!).Children.OfType<Button>().Single();
        animations.SelectedItem = "Fall";
        Press(play);
        Assert.Equal("Stop", play.Content);
        Assert.Same(before, _w.Viewport3D.Preview.Animator);
        for (int i = 0; i < 30; i++) _w.Viewport3D.Preview.Step(1 / 30f);
        Assert.True(Top(robot) < standing - 0.4f, $"{Top(robot)} {standing}");
        Assert.False(Session.IsDirty);
        Press(play);
        Assert.Equal("Play", play.Content);
        Assert.Equal(standing, Top(robot), 3);

        // Selecting something else ends it.
        Press(play);
        Select("Guard");
        _w.Viewport3D.Preview.Step(0.1f);
        Assert.Null(_w.Viewport3D.Preview.Animator);
        Assert.Equal(standing, Top(robot), 3);
        Assert.False(Session.IsDirty);
    }

    [AvaloniaFact]
    public void AModel_IsPlacedFromTheAssets_AndPlaysWithOneButton()
    {
        _w.Bottom.ShowAssets();
        Run();
        _w.Bottom.Assets.Show("robot-model");
        Run();
        var texts = string.Join("\n", _w.Bottom.Assets.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("Cheer (1.5 s)", texts);
        Press(_w.Bottom.Assets.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Place in Scene"));
        var o = Session.Selected!;
        Assert.StartsWith("Robot", o.Name);
        Assert.Equal(180, o.GetComponent<MeshRenderer>()!.ModelTurn);
        Assert.NotNull(o.GetComponent<ModelAnimator>());

        Session.Execute("Remove", () => o.RemoveComponent(o.GetComponent<ModelAnimator>()!), structural: true);
        Run();
        Press(InInspector<Button>().Single(b => b.Content as string == "Play its Animations"));
        Assert.NotNull(Session.Selected!.GetComponent<ModelAnimator>());
        Session.Undo();
        Run();
        Assert.Null(Session.Selected!.GetComponent<ModelAnimator>());
    }

    [AvaloniaFact]
    public void Blocks_OfferTheAnimationsOfTheModels()
    {
        var blocks = typeof(MainWindow.MainWindow).GetField("_blocks", Private)!.GetValue(_w)!;
        var offer = (Delegate)blocks.GetType().GetProperty("Suggestions")!.GetValue(blocks)!;
        var names = ((System.Collections.IEnumerable)offer.DynamicInvoke(VisualScripting.BlockSuggestion.AnimationClip)!).Cast<(string Label, string Value)>().Select(x => x.Value);
        Assert.Equal(["Idle", "Walk", "Jump", "Fall", "Cheer", "Wave"], names);
    }

    private ComboBox Choice(string name) => InInspector<ComboBox>().Single(c => AutomationProperties.GetName(c) == name);
    private System.Numerics.Vector3 At(string name) => Session.Scene.GetWorldMatrix(Session.Scene.FindByName(name)!).Translation;
    private static void Near(System.Numerics.Vector3 a, System.Numerics.Vector3 b) => Assert.True(System.Numerics.Vector3.Distance(a, b) < 0.01f, $"{a} {b}");

    [AvaloniaFact]
    public void SomethingInsideACharacter_IsAttachedToAHand_AndLetGoAgain()
    {
        Select("Lamp");
        Assert.Equal("Right Hand", Choice("Body part it is attached to").SelectedItem);
        var held = At("Lamp");
        Assert.InRange(held.Y, 0.3f, 0.7f);
        Choice("Body part it is attached to").SelectedItem = "(the whole object)";
        Run();
        Assert.Null(Session.Selected!.GetComponent<AttachToModel>());
        Near(held, At("Lamp"));
        Choice("Body part it is attached to").SelectedItem = "Head";
        Run();
        Assert.Equal("Head", Session.Selected!.GetComponent<AttachToModel>()!.BodyPart);
        Assert.InRange(At("Lamp").Y, 1.1f, 1.4f);
        Assert.Equal(0.2f, Session.Selected.Transform!.Scale.Y, 3);
        // Moving it with the handles means moving it in the scene, whatever way the head is turned.
        var before = At("Lamp");
        var drag = new SceneEditor.TransformDrag(Session.Scene, [Session.Selected]);
        drag.Move(new(1, 2, 3), snap: false);
        Near(before + new System.Numerics.Vector3(1, 2, 3), At("Lamp"));
        for (int i = 0; i < 2; i++) { Session.Undo(); Run(); }
        Near(held, At("Lamp"));
        Assert.Equal("Right Hand", Session.Scene.FindByName("Lamp")!.GetComponent<AttachToModel>()!.BodyPart);
        // Something without a character around it has no such choice.
        Select("Low Box");
        Assert.DoesNotContain(InInspector<ComboBox>(), c => AutomationProperties.GetName(c) == "Body part it is attached to");
    }

    [AvaloniaFact]
    public void ThePreview_CanPlayOnOneBodyPart()
    {
        var robot = Select("Robot");
        var animations = Choice("Animation to look at");
        var play = ((DockPanel)animations.Parent!).Children.OfType<Button>().Single();
        float Hand() => robot.GetComponent<ModelAnimator>()!.PoseFor(robot.GetComponent<ModelAnimator>()!.Mesh!)!.Corners().Points.Max(p => p.X > 0.3f ? p.Y : 0);
        float standing = Hand();
        animations.SelectedItem = "Wave";
        Choice("Body part to look at").SelectedItem = "Left Arm";
        Press(play);
        for (int i = 0; i < 25; i++) _w.Viewport3D.Preview.Step(1 / 30f);
        Assert.Equal("Idle", robot.GetComponent<ModelAnimator>()!.CurrentClipId);
        Assert.True(robot.GetComponent<ModelAnimator>()!.IsPlayingOn("Left Arm"));
        Assert.True(Hand() > standing + 0.2f, $"{Hand()} {standing}");
        Press(play);
        Assert.Equal(standing, Hand(), 3);
        Assert.False(Session.IsDirty);
        Select("Guard");
    }

    /// <summary>A model file with two parts, as big as asked.</summary>
    private string TwoParts(float size)
    {
        var data = new[] { 0f, 0, 0, size, 0, 0, 0, size, 0 }.SelectMany(BitConverter.GetBytes).ToArray();
        var path = Path.Combine(_dir, $"Knight{size}.gltf");
        File.WriteAllText(path, $$"""
            { "asset": { "version": "2.0" }, "buffers": [ { "byteLength": 36, "uri": "data:application/octet-stream;base64,{{Convert.ToBase64String(data)}}" } ], "bufferViews": [ { "buffer": 0, "byteLength": 36 } ],
              "accessors": [ { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3" } ], "meshes": [ { "primitives": [ { "attributes": { "POSITION": 0 } } ] } ],
              "nodes": [ { "name": "Body", "mesh": 0 }, { "name": "Sword", "mesh": 0 } ], "scenes": [ { "nodes": [0, 1] } ] }
            """);
        return path;
    }

    [AvaloniaFact]
    public void AModelWithoutAnimations_CanBePlacedAsALevel()
    {
        Button? Level() => _w.Bottom.Assets.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Content as string == "Place as Level");
        var asset = Session.Project.Assets.Import(TwoParts(4));
        _w.Bottom.ShowAssets();
        _w.Bottom.Assets.Refresh(rescan: false);
        Run();
        _w.Bottom.Assets.Show("robot-model");
        Run();
        Assert.Null(Level()); // a robot is no level
        _w.Bottom.Assets.Show(asset.Id);
        Run();
        Press(Level()!);
        var o = Session.Selected!;
        Assert.Equal("Ground", o.Tag);
        Assert.NotNull(o.GetComponent<Tessera.Physics3D.ModelCollider3D>());
        Assert.Equal(asset.Id, o.GetComponent<MeshRenderer>()!.Model.Id);
        Session.Undo();
        Run();
        Assert.DoesNotContain(Session.Scene.Objects, x => x.Id == o.Id);
    }

    [AvaloniaFact]
    public void AGiantModel_IsPlacedInAUsefulSize_AndItsPartsCanBeTickedOff()
    {
        var asset = Session.Project.Assets.Import(TwoParts(155));
        _w.Bottom.ShowAssets();
        _w.Bottom.Assets.Refresh(rescan: false);
        Run();
        _w.Bottom.Assets.Show(asset.Id);
        Run();
        Press(_w.Bottom.Assets.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Place in Scene"));
        Assert.Equal(0.01f, Session.Selected!.Transform!.Scale.X, 4);
        Assert.Contains("1% of that size", _w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => t?.Contains("of that size") == true) ?? "");

        CheckBox Tick(string name) => InInspector<CheckBox>().Single(c => (c.Content as TextBlock)?.Text == name);
        Assert.True(Tick("Sword").IsChecked);
        Tick("Sword").IsChecked = false;
        Run();
        Assert.Equal("Sword", Session.Selected.GetComponent<MeshRenderer>()!.HiddenParts);
        Assert.True(Tick("Body").IsChecked);
        Session.Undo();
        Run();
        Assert.Equal("", Session.Selected!.GetComponent<MeshRenderer>()!.HiddenParts);
        Assert.True(Tick("Sword").IsChecked);
        // A model in one piece has no such list.
        Select("Robot");
        Assert.DoesNotContain(InInspector<TextBlock>(), t => t.Text == "Hidden Parts");
    }

    [AvaloniaTheory, InlineData(1.6f, 1), InlineData(40, 1), InlineData(155, 0.01f), InlineData(180000, 0.00001f), InlineData(0.002f, 1000)]
    public void ASize_IsOnlyChanged_WhenItCanNotBeMeant(float size, float scale)
    {
        var mesh = ModelImporter.Load(TwoParts(size), new IssueList())!;
        Assert.Equal(scale, ModelSize.ScaleFor(mesh), scale / 1000);
    }

    [AvaloniaFact]
    public void Blocks_OfferBodyParts()
    {
        var blocks = typeof(MainWindow.MainWindow).GetField("_blocks", Private)!.GetValue(_w)!;
        var offer = (Delegate)blocks.GetType().GetProperty("Suggestions")!.GetValue(blocks)!;
        var names = ((System.Collections.IEnumerable)offer.DynamicInvoke(VisualScripting.BlockSuggestion.BodyPart)!).Cast<(string Label, string Value)>().Select(x => x.Value).ToList();
        Assert.Equal(11, names.Count);
        Assert.Contains("Right Hand", names);
    }
}
