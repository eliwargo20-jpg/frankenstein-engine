using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Editor.Hierarchy;
using Tessera.Editor.Inspector;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.SceneEditor;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Point = Avalonia.Point;
using Vector = Avalonia.Vector;

namespace Tessera.Editor.Tests;

/// <summary>Selecting several objects, and the move, rotate and resize handles, driven with mouse and keyboard.</summary>
public sealed class SelectionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-ui-" + Guid.NewGuid().ToString("N"));
    private readonly Scene _first = new("Main");
    private readonly EditorSession _session;
    private Window _window = new();

    private Scene Scene => _session.Scene;
    private GameObject A => Scene.FindByName("A")!;
    private GameObject B => Scene.FindByName("B")!;
    private GameObject Child => Scene.FindByName("Child")!;
    private string[] Selected => _session.Selection.Select(o => o.Name).ToArray();

    public SelectionTests()
    {
        // The view shows 60 pixels per unit with the world's middle at (400, 300).
        Sprite("A", -3, 0);
        Sprite("B", 3, 0);
        Sprite("Child", 0, 2, _first.FindByName("B")!.Id);
        _session = new EditorSession(ProjectCreator.Create(_dir, "Game", "blank"), _first);
    }

    public void Dispose()
    {
        _window.Close();
        Directory.Delete(_dir, true);
    }

    private GameObject Sprite(string name, float x, float y, string? parent = null)
    {
        var o = _first.CreateObject(name, parent);
        o.Transform!.Position = new Vector3(x, y, 0);
        o.AddComponent(new SpriteRenderer());
        return o;
    }

    private static Point P(double x, double y) => new(400 + x * 60, 300 - y * 60);

    private T Show<T>(T view) where T : Control
    {
        _window = new Window { Width = 800, Height = 600, Content = view };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return view;
    }

    private SceneViewport ShowScene(SceneTool tool = SceneTool.Move)
    {
        var view = Show(new SceneViewport { Tool = tool });
        view.Attach(_session);
        return view;
    }

    private void Press(Point at, RawInputModifiers keys = default)
    {
        _window.MouseMove(at, keys);
        _window.MouseDown(at, MouseButton.Left, keys);
    }

    private void Release(Point at, RawInputModifiers keys = default)
    {
        _window.MouseUp(at, MouseButton.Left, keys);
        Dispatcher.UIThread.RunJobs();
    }

    private void Click(Point at, RawInputModifiers keys = default) { Press(at, keys); Release(at, keys); }

    private void DragFromTo(Point from, Point to, RawInputModifiers keys = default)
    {
        Press(from, keys);
        for (int i = 1; i <= 10; i++) _window.MouseMove(from + (to - from) * (i / 10.0), keys | RawInputModifiers.LeftMouseButton);
        Release(to, keys);
    }

    private static void Near(double x, double y, GameObject o, double tolerance = 0.02)
    {
        Assert.Equal(x, o.Transform!.Position.X, tolerance);
        Assert.Equal(y, o.Transform!.Position.Y, tolerance);
    }

    // ---------------------------------------------------------------------------------------------- selecting in the view

    [AvaloniaFact]
    public void Clicking_SelectsOne_AndWithCtrlOrShift_AddsAndRemoves()
    {
        ShowScene();
        Click(P(-3, 0.3));
        Assert.Equal(["A"], Selected);
        Click(P(3.3, 0.3), RawInputModifiers.Shift);
        Assert.Equal(["A", "B"], Selected);
        Click(P(-3.3, 0.3), RawInputModifiers.Control);
        Assert.Equal(["B"], Selected);
        Click(P(-3.3, 0.3), RawInputModifiers.Control);
        Click(P(3.3, 0.3)); // a plain click on one of several leaves only that one
        Assert.Equal(["B"], Selected);
        Click(P(0, -3));
        Assert.Empty(Selected);
        Assert.False(_session.CanUndo);
    }

    [AvaloniaFact]
    public void DraggingABox_SelectsWhatItTouches()
    {
        ShowScene();
        DragFromTo(P(-5, -2), P(-2.8, 1));
        Assert.Equal(["A"], Selected);
        DragFromTo(P(2, 3), P(5, -1), RawInputModifiers.Shift);
        Assert.Equal(["A", "B", "Child"], Selected);

        Press(P(0, -3));
        _window.MouseMove(P(-4, 1), RawInputModifiers.LeftMouseButton);
        Assert.Equal(["A"], Selected);
        _window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Release(P(-4, 1));
        Assert.Empty(Selected);
        Assert.False(_session.CanUndo);
    }

    [AvaloniaFact]
    public void Box_TouchesTurnedShapes_OnlyWhereTheyAre()
    {
        Vector2[] diamond = [new(0, -1), new(1, 0), new(0, 1), new(-1, 0)];
        Assert.True(SceneViewport.Touches(diamond, new(0.4f, 0.4f), new(2, 2)));
        Assert.False(SceneViewport.Touches(diamond, new(0.6f, 0.6f), new(2, 2))); // inside its outer box, but not the diamond
        Assert.True(SceneViewport.Touches(diamond, new(-5, -5), new(5, 5)));
        Assert.True(SceneViewport.Touches(diamond, new(-0.1f, -0.1f), new(0.1f, 0.1f)));
    }

    // ---------------------------------------------------------------------------------------------- moving

    [AvaloniaFact]
    public void DraggingOneOfSeveral_MovesAll_AsOneUndoStep()
    {
        ShowScene();
        _session.SelectAll();
        DragFromTo(P(-3.3, 0.3), P(-2.3, 1.3));
        Near(-2, 1, A);
        Near(4, 1, B);
        Near(0, 2, Child); // follows its parent, so it must not be moved again
        Assert.Equal("Move 2 objects", _session.UndoDescription);
        _session.Undo();
        Near(-3, 0, A);
        Near(3, 0, B);
        Assert.False(_session.CanUndo);
        Assert.Equal(["A", "B", "Child"], Selected);
        _session.Redo();
        Near(-2, 1, A);
    }

    [AvaloniaFact]
    public void Escape_TakesADragBack()
    {
        ShowScene();
        Press(P(-3, 0.3));
        _window.MouseMove(P(0, 2), RawInputModifiers.LeftMouseButton);
        Assert.NotEqual(-3, A.Transform!.Position.X);
        _window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        _window.MouseMove(P(1, 1), RawInputModifiers.LeftMouseButton);
        Release(P(1, 1));
        Near(-3, 0, A, 0);
        Assert.False(_session.CanUndo);
        Assert.Equal(["A"], Selected);
    }

    [AvaloniaFact]
    public void Moving_WithCtrl_SnapsTheFirst_AndKeepsDistances()
    {
        A.Transform!.Position = new Vector3(-3.1f, 0, 0);
        ShowScene();
        _session.Select([A, B]);
        DragFromTo(P(-3.2, 0.3), P(-2.2, 1.4), RawInputModifiers.Control);
        Near(-2, 1, A, 1e-4);
        Near(4.1, 1, B, 1e-4);
    }

    [AvaloniaFact]
    public void MoveArrow_FollowsTheWorld_EvenInsideATurnedParent()
    {
        B.Transform!.Rotation = new Vector3(0, 0, 90);
        ShowScene();
        _session.Select(Child); // at (0, 2) in B, which is at (1, 0) in the world
        DragFromTo(P(1, 0) + new Vector(40, 0), P(2, 0) + new Vector(40, 0));
        var world = Scene.GetWorldMatrix(Child).Translation;
        Assert.Equal(2, world.X, 0.02);
        Assert.Equal(0, world.Y, 0.02);
    }

    // ---------------------------------------------------------------------------------------------- rotating and resizing

    [AvaloniaFact]
    public void RotateHandle_TurnsAnObject_CounterClockwise()
    {
        ShowScene(SceneTool.Rotate);
        _session.Select(A);
        var middle = P(-3, 0);
        DragFromTo(middle + new Vector(60, 0), middle + new Vector(0, -60));
        Assert.Equal(90, A.Transform!.Rotation.Z, 0.5);
        Near(-3, 0, A, 0);
        Assert.Equal("Rotate A", _session.UndoDescription);

        A.Transform.Rotation = new Vector3(0, 0, 10);
        DragFromTo(middle + new Vector(0, -60), middle + new Vector(-55, -24), RawInputModifiers.Control); // about 66 degrees more
        Assert.Equal(75, A.Transform.Rotation.Z, 1e-3); // lands on a whole step of 15
    }

    [AvaloniaFact]
    public void RotatingSeveral_TurnsThemAroundTheirMiddle()
    {
        ShowScene(SceneTool.Rotate);
        _session.Select([A, B]);
        var middle = P(0, 0);
        DragFromTo(middle + new Vector(60, 0), middle + new Vector(0, 60), RawInputModifiers.Control); // a quarter clockwise
        Near(0, 3, A, 1e-3);
        Near(0, -3, B, 1e-3);
        Assert.Equal(-90, A.Transform!.Rotation.Z, 1e-3);
        Assert.Equal("Rotate 2 objects", _session.UndoDescription);
    }

    [AvaloniaFact]
    public void ScaleHandles_StretchOneSide_OrResizeTheWhole()
    {
        ShowScene(SceneTool.Scale);
        _session.Select(A);
        var middle = P(-3, 0);
        DragFromTo(middle + new Vector(50, 0), middle + new Vector(100, 0));
        Assert.Equal(new Vector3(2, 1, 1), A.Transform!.Scale);
        DragFromTo(middle, middle + new Vector(50, 0));
        Assert.Equal(new Vector3(3, 1.5f, 1), A.Transform.Scale);
        DragFromTo(middle + new Vector(0, -50), middle + new Vector(0, 200)); // past the middle: as small as it gets, never mirrored
        Assert.Equal(0.015f, A.Transform.Scale.Y, 1e-4);
        Near(-3, 0, A, 0);
    }

    [AvaloniaFact]
    public void ScaleHandle_FollowsATurnedObject()
    {
        A.Transform!.Rotation = new Vector3(0, 0, 90);
        ShowScene(SceneTool.Scale);
        _session.Select(A);
        var middle = P(-3, 0);
        DragFromTo(middle + new Vector(0, -50), middle + new Vector(0, -75)); // its own X axis now points up
        Assert.Equal(new Vector3(1.5f, 1, 1), A.Transform!.Scale);
    }

    [AvaloniaFact]
    public void ResizingSeveral_KeepsTheirArrangement()
    {
        ShowScene(SceneTool.Scale);
        _session.Select([A, B]);
        DragFromTo(P(0, 0), P(0, 0) + new Vector(100, 0));
        Near(-6, 0, A);
        Near(6, 0, B);
        Assert.Equal(new Vector3(2, 2, 1), B.Transform!.Scale);
    }

    [AvaloniaFact]
    public void Angles_AreTheSameTurn_AndDontJump()
    {
        var random = new Random(5);
        for (int i = 0; i < 2000; i++)
        {
            Vector3 R() => new(random.Next(-180, 181), i % 5 == 0 ? random.Next(2) * 180 - 90 : random.Next(-180, 181), random.Next(-180, 181));
            var m = new Transform { Rotation = R() }.LocalMatrix;
            var back = new Transform { Rotation = TransformDrag.Angles(m, R()) }.LocalMatrix;
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++) Assert.Equal(m[r, c], back[r, c], 0.005);
        }
        // Turning on around Y past 90 degrees keeps X and Z at 0.
        var last = Vector3.Zero;
        for (int y = 0; y <= 170; y += 10) last = TransformDrag.Angles(new Transform { Rotation = new Vector3(0, y, 0) }.LocalMatrix, last);
        Assert.Equal(170, last.Y, 0.1);
        Assert.Equal(0, last.X, 0.1);
        Assert.Equal(0, last.Z, 0.1);
    }

    [AvaloniaFact]
    public void Turning_InsideTurnedAndMirroredParents_IsRightInTheWorld()
    {
        var parent = B.Transform!;
        foreach (var (rotation, scale) in new[] { (new Vector3(0, 0, 30), Vector3.One), (new Vector3(20, 40, 60), new Vector3(2)), (new Vector3(0, 0, 45), new Vector3(-1, 1, 1)) })
        {
            (parent.Rotation, parent.Scale) = (rotation, scale);
            Child.Transform!.Rotation = new Vector3(0, 0, 10);
            var before = Scene.GetWorldMatrix(Child);
            new TransformDrag(Scene, [Child]).Rotate(Vector3.UnitY, 50, snap: false);
            var wanted = before * Matrix4x4.CreateRotationY(50 * MathF.PI / 180);
            var now = Scene.GetWorldMatrix(Child);
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++) Assert.Equal(wanted[r, c], now[r, c], 0.01);
            Assert.Equal(before.Translation.X, now.Translation.X, 0.001);
        }
    }

    // ---------------------------------------------------------------------------------------------- 3D

    private SceneViewport3D Show3D(SceneTool tool)
    {
        Scene.Dimension = SceneDimension.ThreeD;
        A.AddComponent(new MeshRenderer());
        B.AddComponent(new MeshRenderer());
        var view = Show(new SceneViewport3D { Tool = tool });
        view.Attach(_session);
        view.SetView(Vector3.Zero, 0, 0, 10); // looking straight ahead: X to the right, Y up
        _window.CaptureRenderedFrame()?.Dispose();
        return view;
    }

    /// <summary>Where a point with z = 0 is in the 3D view.</summary>
    private static Point P3(double x, double y) => new(400 + x * Unit3, 300 - y * Unit3);
    private static readonly double Unit3 = 300 / Math.Tan(Math.PI / 6) / 10;

    [AvaloniaFact]
    public void In3D_ClicksAndBoxes_SelectSeveral()
    {
        Show3D(SceneTool.Move);
        Click(P3(-3, 0));
        Assert.Equal(["A"], Selected);
        Click(P3(3, 0), RawInputModifiers.Control);
        Assert.Equal(["A", "B"], Selected);
        Click(P3(0, -3));
        Assert.Empty(Selected);
        DragFromTo(P3(0, -3), P3(4, 1));
        Assert.Equal(["B"], Selected);
    }

    [AvaloniaFact]
    public void In3D_HandlesMoveTurnAndResize()
    {
        var view = Show3D(SceneTool.Move);
        _session.Select([A, B]);
        DragFromTo(P3(1, 0), P3(2, 0));
        Near(-2, 0, A, 0.05);
        Near(4, 0, B, 0.05);
        _session.Undo();

        view.Tool = SceneTool.Rotate;
        _session.Select(A);
        var middle = P3(-3, 0);
        var ring = 1.5 * Unit3; // the Z ring, seen from the front
        var (sin, cos) = Math.SinCos(Math.PI / 4);
        Press(middle + new Vector(ring * cos, -ring * sin));
        for (int i = 1; i <= 9; i++)
        {
            (sin, cos) = Math.SinCos(Math.PI / 4 + i * Math.PI / 18);
            _window.MouseMove(middle + new Vector(ring * cos, -ring * sin), RawInputModifiers.LeftMouseButton);
        }
        Release(middle + new Vector(ring * cos, -ring * sin));
        Assert.Equal(90, A.Transform!.Rotation.Z, 0.5);
        Assert.Equal(0, A.Transform.Rotation.X, 0.1);
        _session.Undo();

        view.Tool = SceneTool.Scale;
        DragFromTo(middle, middle + new Vector(100, 0));
        Assert.Equal(new Vector3(2), A.Transform!.Scale);
        DragFromTo(middle + new Vector(0, -1 * Unit3), middle + new Vector(0, -2.5 * Unit3)); // the Y handle is 1.5 units long
        Assert.Equal(4, A.Transform.Scale.Y, 0.05);
        Assert.Equal(2, A.Transform.Scale.X, 1e-4);
    }

    // ---------------------------------------------------------------------------------------------- edits on several objects

    [AvaloniaFact]
    public void DeletingAndCopyingSeveral_IsOneStep_AndSelectsSensibly()
    {
        var follow = new Gameplay.CameraFollow2D { Target = new Core.EntityRef(B.Id) };
        A.AddComponent(follow);
        _session.Select([Child, A, B]);
        _session.Duplicate(_session.Selection);
        Assert.Equal(["A (1)", "B (1)"], Selected);
        Assert.Equal(6, Scene.Objects.Count);
        var copy = Scene.FindByName("B (1)")!;
        Assert.Equal("Child", Assert.Single(Scene.GetChildren(copy.Id)).Name);
        Assert.Equal(copy.Id, Scene.FindByName("A (1)")!.GetComponent<Gameplay.CameraFollow2D>()!.Target.Id); // the copy follows the copy

        _session.Delete(_session.Selection);
        Assert.Equal(3, Scene.Objects.Count);
        Assert.Empty(Selected);
        _session.Undo();
        Assert.Equal(["A (1)", "B (1)"], Selected); // what was deleted is back and selected
        _session.Undo();
        Assert.Equal(["Child", "A", "B"], Selected);
        Assert.Equal(3, Scene.Objects.Count);
    }

    [AvaloniaFact]
    public void AnEditDuringADrag_IsAStepOfItsOwn()
    {
        ShowScene();
        Press(P(-3, 0.3));
        _window.MouseMove(P(-2, 0.3), RawInputModifiers.LeftMouseButton);
        _session.Delete(B);
        _window.MouseMove(P(0, 0.3), RawInputModifiers.LeftMouseButton);
        Release(P(0, 0.3));
        Near(-2, 0, A);
        _session.Undo();
        Assert.NotNull(B);
        Near(-2, 0, A);
        _session.Undo();
        Near(-3, 0, A);
    }

    // ---------------------------------------------------------------------------------------------- hierarchy

    private Point Row(HierarchyPanel panel, string name)
    {
        var label = panel.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == name);
        return label.TranslatePoint(new Point(5, 5), _window)!.Value;
    }

    [AvaloniaFact]
    public void Hierarchy_SelectsSeveral_InBothDirections()
    {
        var panel = Show(new HierarchyPanel());
        panel.Attach(_session);
        Dispatcher.UIThread.RunJobs();
        Click(Row(panel, "A"));
        Click(Row(panel, "Child"), RawInputModifiers.Control);
        Assert.Equal(["A", "Child"], Selected);
        Click(Row(panel, "A")); // on release, only this one stays
        Assert.Equal(["A"], Selected);
        Click(Row(panel, "Child"), RawInputModifiers.Shift);
        Assert.Equal(["A", "B", "Child"], Selected.Order());

        var tree = panel.GetVisualDescendants().OfType<TreeView>().Single();
        _session.Select([A, B]);
        Assert.Equal(["A", "B"], tree.SelectedItems.Cast<TreeViewItem>().Select(i => ((GameObject)i.Tag!).Name));
        tree.Focus();
        _window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Assert.Empty(Scene.Objects);
        _session.Undo();
        Assert.Equal(["A", "B"], Selected);
        Assert.Equal(2, tree.SelectedItems.Count);
    }

    [AvaloniaFact]
    public void ReparentingSeveral_KeepsChildrenWithTheirParent()
    {
        _session.Select([B, Child]);
        _session.SetParent(_session.SelectionRoots(), A.Id);
        Assert.Equal(A.Id, B.ParentId);
        Assert.Equal(B.Id, Child.ParentId);
    }

    // ---------------------------------------------------------------------------------------------- inspector

    private static TextBox Field(InspectorPanel panel, string label, int part = 0)
    {
        var name = panel.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == label);
        var grid = (Grid)name.Parent!;
        var editor = grid.Children.First(c => c != name && Grid.GetRow(c) == Grid.GetRow(name));
        return editor.GetVisualDescendants().Prepend(editor).OfType<TextBox>().ElementAt(part);
    }

    private void Type(TextBox box, string text)
    {
        box.Focus();
        box.SelectAll();
        _window.KeyTextInput(text);
        _window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Inspector_ChangesOneAxisOfAll_AndLeavesTheOthersAlone()
    {
        B.Transform!.Position = new Vector3(3, 5, 0);
        B.AddComponent(new Physics2D.Rigidbody2D());
        var panel = Show(new InspectorPanel());
        panel.Attach(_session);
        _session.Select([A, B]);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", Field(panel, "Position").Text);
        Assert.Equal("0", Field(panel, "Position", 2).Text);
        Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Only some of these objects have: Rigidbody2D.");

        Type(Field(panel, "Position"), "7");
        Assert.Equal(new Vector3(7, 0, 0), A.Transform!.Position);
        Assert.Equal(new Vector3(7, 5, 0), B.Transform!.Position);
        Type(Field(panel, "Tag"), "Wall");
        Assert.Equal(("Wall", "Wall"), (A.Tag, B.Tag));
        _session.Undo();
        _session.Undo();
        Assert.Equal((-3f, 3f), (A.Transform!.Position.X, B.Transform!.Position.X));
    }

    [AvaloniaFact]
    public void Inspector_LeavingAMixedField_ChangesNothing()
    {
        A.Tag = "One";
        var panel = Show(new InspectorPanel());
        panel.Attach(_session);
        _session.Select([A, B]);
        Dispatcher.UIThread.RunJobs();
        foreach (var box in panel.GetVisualDescendants().OfType<TextBox>().ToList())
        {
            box.Focus();
            _window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        }
        _session.Select((GameObject?)null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(_session.CanUndo);
        Assert.Equal("One", A.Tag);
    }

    // ---------------------------------------------------------------------------------------------- shaping a polygon

    private GameObject Rock()
    {
        var rock = Scene.CreateObject("Rock");
        rock.Transform!.Position = new Vector3(0, -2, 0);
        rock.AddComponent(new Tessera.Physics2D.PolygonCollider2D { Points = [new(-1, 0), new(1, 0), new(0, 1)] });
        _session.Select(rock);
        return rock;
    }

    [AvaloniaFact]
    public void PolygonCorners_DragToMove_EdgeDotsAdd_AltClickRemoves_EachOneUndoStep()
    {
        ShowScene();
        var rock = Rock();
        var poly = rock.GetComponent<Tessera.Physics2D.PolygonCollider2D>()!;

        DragFromTo(P(0, -1), P(0.5, 0), RawInputModifiers.Control); // the top corner, snapped to tenths
        Assert.Equal(new Vector2(0.5f, 2), poly.Points[2]);
        Near(0, -2, rock, 0);                                        // the object itself stayed put
        Assert.Equal("Move polygon corner", _session.UndoDescription);

        DragFromTo(P(0, -2), P(0, -3), RawInputModifiers.Control);   // the dot in the middle of the bottom edge
        Assert.Equal(4, poly.Points.Length);
        Assert.Equal(new Vector2(0, -1), poly.Points[1]);
        Assert.Equal("Add polygon corner", _session.UndoDescription);

        Click(P(0, -3), RawInputModifiers.Alt);
        Assert.Equal(3, poly.Points.Length);
        Assert.Equal("Remove polygon corner", _session.UndoDescription);
        Click(P(-1, -2), RawInputModifiers.Alt);                     // 3 corners is the least: nothing happens
        Assert.Equal(3, poly.Points.Length);

        _session.Undo(); _session.Undo();
        poly = Scene.FindByName("Rock")!.GetComponent<Tessera.Physics2D.PolygonCollider2D>()!;
        Assert.Equal(new Vector2[] { new(-1, 0), new(1, 0), new(0.5f, 2) }, poly.Points);
        Assert.Equal(["Rock"], Selected);
    }

    [AvaloniaFact]
    public void PolygonCorner_EscapeDuringADrag_PutsItBack()
    {
        ShowScene();
        var poly = Rock().GetComponent<Tessera.Physics2D.PolygonCollider2D>()!;
        Press(P(1, -2));
        _window.MouseMove(P(3, 0), RawInputModifiers.LeftMouseButton);
        Assert.NotEqual(new Vector2(1, 0), Scene.FindByName("Rock")!.GetComponent<Tessera.Physics2D.PolygonCollider2D>()!.Points[1]);
        _window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.LeftMouseButton);
        Release(P(3, 0));
        Assert.Equal(new Vector2(1, 0), Scene.FindByName("Rock")!.GetComponent<Tessera.Physics2D.PolygonCollider2D>()!.Points[1]);
        Assert.False(_session.CanUndo);
    }
}
