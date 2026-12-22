using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.SceneEditor;
using Tessera.Editor.UiDesigner;
using Tessera.Editor.VisualScriptEditor;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.UI;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Placing screen elements with the mouse in the real UI Designer.</summary>
public sealed class UiDesignerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-ui-" + Guid.NewGuid().ToString("N"));
    private readonly EditorSession _session;
    private readonly UiWorkspace _view = new();
    private Window _window = new();

    public UiDesignerTests()
    {
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        _session = new EditorSession(project, project.LoadScene(project.Scenes[0].Id, new IssueList())!);
    }

    public void Dispose()
    {
        _window.Close();
        Directory.Delete(_dir, true);
    }

    private UiCanvas Show()
    {
        _view.Attach(_session);
        _view.Canvas.Snap = false;
        _window = new Window { Width = 1300, Height = 800, Content = _view };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return _view.Canvas;
    }

    private Avalonia.Point At(float x, float y) => _view.Canvas.TranslatePoint(_view.Canvas.ToView(new Vector2(x, y)), _window)!.Value;

    private void Drag(Vector2 from, Vector2 to, RawInputModifiers keys = RawInputModifiers.None)
    {
        _window.MouseDown(At(from.X, from.Y), MouseButton.Left, keys);
        for (int i = 1; i <= 4; i++) _window.MouseMove(At(from.X + (to.X - from.X) * i / 4, from.Y + (to.Y - from.Y) * i / 4), keys | RawInputModifiers.LeftMouseButton);
        _window.MouseUp(At(to.X, to.Y), MouseButton.Left, keys);
        Dispatcher.UIThread.RunJobs();
    }

    private static Tessera.Editor.Hierarchy.ObjectTemplate Template(string name) => UiTemplates.All.First(t => t.Label == name);
    private UiRect RectOf(GameObject o) => _view.Canvas.Layout!.Find(_session.Scene.Find(o.Id))!.Rect;
    private T Element<T>(GameObject o) where T : UiElement => _session.Scene.Find(o.Id)!.GetComponent<T>()!;
    private T Named<T>(string name) where T : Control => _window.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetName(c) == name);
    private static void Near(Vector2 expected, Vector2 actual, float by = 0.03f) => Assert.True((expected - actual).Length() < by, $"{actual} is not {expected}");

    [AvaloniaFact]
    public void AButtonOfTheList_AddsItsElement_AsOneUndoStep()
    {
        Show();
        var before = _session.Scene.Objects.Count;
        foreach (var t in UiTemplates.All)
        {
            _session.Select((GameObject?)null);
            Named<Button>($"Add {t.Label}").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(_session.Selected!.GetComponent<UiElement>());
            _session.Undo();
            Assert.Equal(before, _session.Scene.Objects.Count);
        }
    }

    [AvaloniaFact]
    public void TheReadyMadeMenu_WorksWithKeys_AndPassesTheChecks()
    {
        var menu = Show().Add(Template("Menu"))!;
        Assert.True(Element<UiPanel>(menu).Menu);
        var issues = new Tessera.Validation.IssueList();
        UiValidation.Validate(_session.Scene, issues);
        Assert.Empty(issues.Items);
        Assert.Contains(Tessera.EntityComponentSystem.ComponentRegistry.Default.Get("UiPanel")!.Properties, p => p.Name == "menu");
    }

    [AvaloniaFact]
    public void Dropping_PutsItsMiddleThere_AttachedToTheNearestCorner()
    {
        var canvas = Show();
        var o = canvas.Add(Template("Button"), new Vector2(7, -4))!;
        Assert.Equal(UiAnchor.BottomRight, Element<UiButton>(o).Anchor);
        Near(new Vector2(7, -4), RectOf(o).At(new Vector2(0.5f)));
        canvas.PreviewAspect = 4 / 3f; // a narrower screen: the distance to the corner stays
        Assert.InRange(RectOf(o).Max.X, 0, 5 * 4 / 3f);
    }

    [AvaloniaFact]
    public void ADropFromTheList_ArrivesWhereTheMouseIs()
    {
        Show();
        var data = new DataObject();
        data.Set(UiCanvas.DragFormat, Template("Image"));
        foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
            _window.DragDrop(At(-5, 2), step, data, DragDropEffects.Copy);
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<UiImage>(_session.Selected!.GetComponent<UiElement>());
        Near(new Vector2(-5, 2), RectOf(_session.Selected).At(new Vector2(0.5f)));
    }

    [AvaloniaFact]
    public void DroppingOnAPanel_PutsItInside()
    {
        var canvas = Show();
        var panel = canvas.Add(Template("Panel"), new Vector2(-3, 0))!;
        var label = canvas.Add(Template("Label"), new Vector2(-3, 1.5f))!;
        Assert.Equal(panel.Id, label.ParentId);
        Near(new Vector2(-3, 1.5f), RectOf(label).At(new Vector2(0.5f)));
    }

    [AvaloniaFact]
    public void MovingItToAnotherParent_LeavesItInPlace()
    {
        var canvas = Show();
        var panel = canvas.Add(Template("Panel"), new Vector2(-4, 1))!;
        var button = canvas.Add(Template("Button"), new Vector2(6, -3))!;
        var before = RectOf(button);
        _session.SetParent(button, panel.Id);
        Near(before.Min, RectOf(button).Min, 0.005f);
        Near(before.Max, RectOf(button).Max, 0.005f);
        _session.SetParent(_session.Scene.Find(button.Id)!, null);
        Near(before.Min, RectOf(button).Min, 0.005f);
    }

    [AvaloniaFact]
    public void Dragging_MovesIt_AsOneUndoStep_AndEscapeTakesItBack()
    {
        var canvas = Show();
        var o = canvas.Add(Template("Button"), Vector2.Zero)!;
        Drag(Vector2.Zero, new Vector2(3, 2));
        Near(new Vector2(3, 2), RectOf(o).At(new Vector2(0.5f)));
        _session.Undo();
        Near(Vector2.Zero, RectOf(o).At(new Vector2(0.5f)));

        _window.MouseDown(At(0, 0), MouseButton.Left);
        _window.MouseMove(At(2, 0), RawInputModifiers.LeftMouseButton);
        Assert.True(RectOf(o).Min.X > 0);
        _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        _window.MouseUp(At(2, 0), MouseButton.Left);
        Near(Vector2.Zero, RectOf(o).At(new Vector2(0.5f)));
    }

    [AvaloniaFact]
    public void DraggingACorner_ResizesIt_AndTheOtherCornerStays()
    {
        var canvas = Show();
        var o = canvas.Add(Template("Panel"), Vector2.Zero)!; // 6 x 4
        Drag(new Vector2(3, 2), new Vector2(4, 3));
        Near(new Vector2(-3, -2), RectOf(o).Min);
        Near(new Vector2(4, 3), RectOf(o).Max);
        Drag(new Vector2(4, 3), new Vector2(-8, -4.5f)); // past the other side: it stops being smaller
        Assert.True(RectOf(o).Size.X >= UiEdits.Smallest - 0.001f && RectOf(o).Size.Y >= UiEdits.Smallest - 0.001f);
        Near(new Vector2(-3, -2), RectOf(o).Min);
    }

    [AvaloniaFact]
    public void Snap_PutsEdgesOnThoseOfOthers()
    {
        var canvas = Show();
        canvas.Add(Template("Panel"), Vector2.Zero);
        _session.Select((GameObject?)null);
        var o = UiEdits.Create(_session, Template("Image"), null, canvas.Layout!.Screen, new Vector2(6, 0));
        canvas.Snap = true;
        Drag(new Vector2(6, 0), new Vector2(4.07f, 0)); // its left edge comes near the panel's right edge
        Assert.Equal(3, RectOf(o).Min.X, 0.002f);
    }

    [AvaloniaFact]
    public void Clicking_SelectsTheFrontElement_AndEmptySpaceNothing()
    {
        var canvas = Show();
        var panel = canvas.Add(Template("Panel"), Vector2.Zero)!;
        var button = canvas.Add(Template("Button"), Vector2.Zero)!;
        _session.Select(panel);
        Drag(Vector2.Zero, Vector2.Zero);
        Assert.Equal(button.Id, _session.Selected!.Id);
        Drag(new Vector2(2.5f, 1.5f), new Vector2(2.5f, 1.5f));
        Assert.Equal(panel.Id, _session.Selected!.Id);
        Drag(new Vector2(7, 4), new Vector2(7, 4));
        Assert.Null(_session.Selected);
    }

    [AvaloniaFact]
    public void SeeThroughPanels_DontCatchTheMouse()
    {
        var canvas = Show();
        var hud = canvas.Add(Template("Game HUD"))!;
        Drag(new Vector2(4, 0), new Vector2(4, 0));
        Assert.Null(_session.Selected);
        Assert.Null(canvas.Add(Template("Button"), new Vector2(4, 0))!.ParentId);
        _session.Select(_session.Scene.Find(hud.Id));
        Assert.Equal(hud.Id, canvas.Add(Template("Button"), new Vector2(4, 2))!.ParentId); // unless it was chosen
    }

    [AvaloniaFact]
    public void RenamingAVariable_ReachesTheElementsThatUseIt()
    {
        var canvas = Show();
        var label = canvas.Add(Template("Label"))!;
        var bar = canvas.Add(Template("Health Bar"))!;
        Element<UiLabel>(label).Text = "Lives: {lives}";
        Element<UiBar>(bar).Variable = "lives";
        var blocks = new BlockWorkspace();
        blocks.Attach(_session);
        blocks.ShowEventOf(canvas.Add(Template("Button"))!, "ui.whenClicked");
        blocks.Current!.Variables.Add(new BlockVariable { Name = "lives", Scope = VariableScope.Global });
        Assert.Null(blocks.RenameVariable("lives", "health", everywhere: true));
        Assert.Equal("Lives: {health}", Element<UiLabel>(label).Text);
        Assert.Equal("health", Element<UiBar>(bar).Variable);
    }

    [AvaloniaFact]
    public void AttachingElsewhere_AndStretching_LeaveItInPlace()
    {
        var canvas = Show();
        var o = canvas.Add(Template("Button"), new Vector2(2, 1))!;
        var before = RectOf(o);
        Named<Button>("Attach to").Flyout!.ShowAt(Named<Button>("Attach to"));
        Dispatcher.UIThread.RunJobs();
        var corner = (Button)((UniformGrid)((StackPanel)((Flyout)Named<Button>("Attach to").Flyout!).Content!).Children[1]).Children[(int)UiAnchor.BottomLeft];
        corner.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(UiAnchor.BottomLeft, Element<UiButton>(o).Anchor);
        Near(before.Min, RectOf(o).Min, 0.005f);

        var width = _window.GetVisualDescendants().OfType<ToggleButton>().First(b => b.Content as string == "Full Width");
        width.IsChecked = true;
        Assert.Equal(canvas.Layout!.Screen.Size.X, RectOf(o).Size.X, 0.01f);
        Assert.Equal(before.Min.Y, RectOf(o).Min.Y, 0.005f);
        width.IsChecked = false;
        Assert.Equal(canvas.Layout!.Screen.Size.X, RectOf(o).Size.X, 0.01f); // keeps the size it had
        _session.Undo();
        _session.Undo();
        Assert.Equal(UiStretch.None, Element<UiButton>(o).Stretch);
        Near(before.Size, RectOf(o).Size, 0.005f);
    }

    [AvaloniaFact]
    public void ArrowKeys_MoveALittle()
    {
        var canvas = Show();
        var o = canvas.Add(Template("Button"), Vector2.Zero)!;
        canvas.Focus();
        _window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        _window.KeyPress(Key.Up, RawInputModifiers.Shift, PhysicalKey.ArrowUp, null);
        Near(new Vector2(0.05f, 0.5f), RectOf(o).At(new Vector2(0.5f)), 0.005f);
    }

    [AvaloniaFact]
    public void EveryElement_CanBeDrawn_AndMovedInTheSceneViewToo()
    {
        var canvas = Show();
        foreach (var t in UiTemplates.All) { _session.Select((GameObject?)null); canvas.Add(t); }
        Assert.NotNull(_window.CaptureRenderedFrame());
        _window.Close();
        var scene = new SceneViewport();
        scene.Attach(_session);
        _window = new Window { Width = 1000, Height = 700, Content = scene };
        _window.Show();
        foreach (var o in _session.Scene.Objects.ToList()) { _session.Select(o); Assert.NotNull(_window.CaptureRenderedFrame()); }
        var button = _session.Scene.Objects.First(o => o.Name == "Button");
        _session.Select(button);
        var from = RectOf(button).At(new Vector2(0.5f));
        // Its handle is in the middle of the camera frame; the blank project's camera is at the middle of the view.
        _window.CaptureRenderedFrame();
        _window.MouseDown(new Avalonia.Point(500, 350), MouseButton.Left);
        _window.MouseMove(new Avalonia.Point(560, 350), RawInputModifiers.LeftMouseButton);
        _window.MouseUp(new Avalonia.Point(560, 350), MouseButton.Left);
        Assert.True(RectOf(button).At(new Vector2(0.5f)).X > from.X + 0.3f);
    }

    [AvaloniaFact]
    public void WhenClicked_MakesAScriptForTheButton_Once()
    {
        var canvas = Show();
        var button = canvas.Add(Template("Button"), Vector2.Zero)!;
        var blocks = new BlockWorkspace();
        blocks.Attach(_session);
        _view.EventRequested += blocks.ShowEventOf;
        var when = _window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "When Clicked…");
        Assert.True(when.IsEnabled);
        when.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        when.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var script = _session.Scene.Find(button.Id)!.GetComponent<VisualScript>()!;
        Assert.Equal(blocks.Current!.Id, script.Script.Id);
        Assert.Equal("ui.whenClicked", Assert.Single(blocks.Current.Scripts).Event!.Block);
        Assert.False(BlockCompiler.Compile(blocks.Current, new IssueList()).HasErrors);

        blocks.ShowEventOf(_session.Scene.Find(button.Id)!, "ui.whenChanged");
        Assert.Equal(2, blocks.Current.Scripts.Count);
        blocks.Undo();
        Assert.Single(blocks.Current.Scripts);

        canvas.Add(Template("Health Bar"));
        Assert.False(when.IsEnabled); // nobody can click a bar
    }
}
