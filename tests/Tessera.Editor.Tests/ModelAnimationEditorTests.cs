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
        Assert.Equal(["Idle", "Walk", "Jump", "Fall", "Cheer"], names);
    }
}
