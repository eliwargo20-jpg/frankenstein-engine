using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Tessera.Editor.Hierarchy;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Xunit.Abstractions;

namespace Tessera.Editor.Tests;

/// <summary>The editor with a scene of 1,000 objects: how long the usual steps take, and that the list of objects stays right.</summary>
public sealed class LargeSceneEditorTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-large-" + Guid.NewGuid().ToString("N"));
    private HierarchyPanel? _panel;
    private Window? _window;

    public void Dispose()
    {
        _window?.Close();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static T Field<T>(HierarchyPanel p, string name) => (T)typeof(HierarchyPanel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(p)!;
    private ListBox List => Field<ListBox>(_panel!, "_list");
    private AvaloniaList<HierarchyRow> Rows => Field<AvaloniaList<HierarchyRow>>(_panel!, "_shown");

    private EditorSession Open(int objects)
    {
        Directory.CreateDirectory(_dir);
        var project = ProjectCreator.Create(_dir, "Large", "blank");
        var scene = new Scene("Large", "large");
        GameObject? last = null;
        for (int i = 0; i < objects; i++)
        {
            var o = new GameObject($"Object {i}");
            o.AddComponent(new Transform { Position = new Vector3(i % 40, i / 40, 0) });
            o.AddComponent(new SpriteRenderer());
            scene.Add(o, i % 10 == 1 ? last!.Id : null);
            last = o;
        }
        project.SaveScene(scene);
        var session = new EditorSession(project, scene);
        _panel = new HierarchyPanel();
        _window = new Window { Width = 400, Height = 700, Content = _panel };
        _window.Show();
        return session;
    }

    private double Time(string what, Action action)
    {
        var clock = Stopwatch.StartNew();
        action();
        Dispatcher.UIThread.RunJobs();
        _window!.CaptureRenderedFrame()?.Dispose();
        Dispatcher.UIThread.RunJobs();
        output.WriteLine($"{what}: {clock.Elapsed.TotalMilliseconds:F0} ms");
        return clock.Elapsed.TotalMilliseconds;
    }

    [AvaloniaFact]
    public void AThousandObjects_CanBeOpenedChangedAndUndone()
    {
        var session = Open(1000);
        Time("show the objects", () => _panel!.Attach(session));
        var o = session.Scene.Objects[500];
        session.Select(o);
        Time("move", () => session.Execute("Move", () => o.Transform!.Position += Vector3.One));
        var undo = Time("undo", session.Undo);
        Time("redo", session.Redo);
        Time("delete", () => session.Delete(session.Scene.Objects[500]));
        Time("undo delete", session.Undo);
        Time("undo again", session.Undo);
        Assert.Equal(1000, session.Scene.Objects.Count);
        AssertShown(session);
        // It took 2,500 ms when every row was made again. The limit leaves room for a slow computer.
        Assert.InRange(undo, 0, 1500);
    }

    /// <summary>The rows are exactly the objects of the scene, in the same tree and order, and those that can be seen say the right thing.</summary>
    private void AssertShown(EditorSession session)
    {
        Dispatcher.UIThread.RunJobs();
        var expected = new List<(GameObject Object, int Depth)>();
        void Add(GameObject o, int depth)
        {
            expected.Add((o, depth));
            foreach (var child in session.Scene.GetChildren(o.Id)) Add(child, depth + 1);
        }
        foreach (var root in session.Scene.Roots) Add(root, 0);
        Assert.Equal(expected, Rows.Select(r => (r.Object, r.Depth)));
        Assert.Equal(expected.Select((e, i) => (e.Object, i)).Where(e => session.IsSelected(e.Object)).Select(e => e.i), List.Selection.SelectedIndexes);
        AssertVisibleRows(session);
    }

    private void AssertVisibleRows(EditorSession session)
    {
        _window!.UpdateLayout();
        var visible = List.GetRealizedContainers().OfType<ListBoxItem>().Where(c => c.IsVisible).ToList();
        Assert.NotEmpty(visible);
        foreach (var item in visible)
        {
            var row = Rows[List.IndexFromContainer(item)];
            Assert.Same(row, item.Content);
            var view = item.GetVisualDescendants().OfType<HierarchyRowView>().Single();
            Assert.Equal(row.Object.Name, view.GetVisualDescendants().OfType<TextBlock>().Last().Text);
            Assert.Equal(session.Scene.GetChildren(row.Object.Id).Any(), view.GetVisualDescendants().OfType<ToggleButton>().Single().IsVisible);
            Assert.Equal(session.IsSelected(row.Object), item.IsSelected);
        }
    }

    [AvaloniaFact]
    public void TheList_StaysRight_WhateverIsChangedUndoneAndSearched()
    {
        var session = Open(60);
        _panel!.Attach(session);
        var random = new Random(7);
        var search = (TextBox)typeof(HierarchyPanel).GetField("_search", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_panel)!;
        for (int step = 0; step < 250; step++)
        {
            var all = session.Scene.Objects;
            GameObject Any() => all[random.Next(all.Count)];
            switch (random.Next(9))
            {
                case 0: session.Delete(Any()); break;
                case 1: session.Duplicate(Any()); break;
                case 2: session.SetParent(Any(), random.Next(3) == 0 ? null : Any().Id); break; // a parent inside itself is refused
                case 3: { var o = Any(); int to = random.Next(all.Count); session.Execute("Order", () => session.Scene.MoveInOrder(o.Id, to), structural: true); break; }
                case 4: { var o = Any(); session.Select(o); session.Execute("Rename", () => o.Name = $"New {step}"); break; }
                case 5: session.Select([Any(), Any(), Any()]); break;
                case 6: session.Undo(); break;
                case 7: session.Redo(); break;
                case 8:
                    search.Text = "1";
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(all.Where(o => o.Name.Contains('1')), Rows.Select(r => r.Object));
                    search.Text = "";
                    break;
            }
            if (session.Scene.Objects.Count < 10) session.Undo();
            AssertShown(session);
        }
    }

    [AvaloniaFact]
    public void FiveThousandObjects_OnlyHaveControlsForTheRowsThatCanBeSeen()
    {
        var session = Open(5000);
        Time("show 5,000 objects", () => _panel!.Attach(session));
        AssertShown(session);
        Assert.InRange(_panel!.GetVisualDescendants().OfType<HierarchyRowView>().Count(), 10, 100);
        foreach (int at in new[] { 4999, 2500, 0 }) // selecting an object scrolls to it
        {
            var o = session.Scene.Objects[at];
            Assert.Null(at == 0 ? null : _panel.RowOf(o.Id));
            session.Select(o);
            Dispatcher.UIThread.RunJobs();
            var row = _panel.RowOf(o.Id)!;
            Assert.InRange(row.TranslatePoint(default, List)!.Value.Y, 0, List.Bounds.Height - row.Bounds.Height);
            AssertVisibleRows(session);
        }
        Assert.InRange(_panel.GetVisualDescendants().OfType<HierarchyRowView>().Count(), 10, 100);
        Time("select all", session.SelectAll);
        Assert.Equal(5000, List.Selection.Count);
        Time("delete all", () => session.Delete(session.Selection));
        Assert.Empty(Rows);
        Time("undo", session.Undo);
        AssertShown(session);
    }

    private string[] Names => Rows.Select(r => r.Object.Name).ToArray();

    private void Click(Control c, RawInputModifiers keys = RawInputModifiers.None, int times = 1)
    {
        var at = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), _window!)!.Value;
        for (int i = 0; i < times; i++) { _window!.MouseDown(at, MouseButton.Left, keys); _window.MouseUp(at, MouseButton.Left, keys); }
        Dispatcher.UIThread.RunJobs();
        _window!.UpdateLayout();
    }

    /// <summary>Four objects: A with B in it, B with C in it, and D.</summary>
    private EditorSession OpenFamily()
    {
        var session = Open(0);
        GameObject Add(string name, GameObject? parent = null) { var o = new GameObject(name); o.AddComponent(new Transform()); session.Scene.Add(o, parent?.Id); return o; }
        Add("C", Add("B", Add("A")));
        Add("D");
        _panel!.Attach(session);
        Dispatcher.UIThread.RunJobs();
        _window!.UpdateLayout();
        return session;
    }

    private Control Name(EditorSession s, string name) => _panel!.RowOf(s.Scene.FindByName(name)!.Id)!.GetVisualDescendants().OfType<TextBlock>().Last();

    [AvaloniaFact]
    public void ClosedObjects_HideWhatIsInThem_AndOpenForTheSelection()
    {
        var s = OpenFamily();
        GameObject O(string name) => s.Scene.FindByName(name)!;
        ToggleButton Arrow(string name) => _panel!.RowOf(O(name).Id)!.GetVisualDescendants().OfType<ToggleButton>().Single();
        Assert.Equal(["A", "B", "C", "D"], Names);
        Assert.InRange(Arrow("A").Bounds.Width, 6, 30); // the small arrow of the theme's tree, not a button
        Assert.False(Arrow("D").IsVisible);

        Click(Arrow("B"));
        Assert.Equal(["A", "B", "D"], Names);
        Assert.Empty(s.Selection); // the arrow doesn't select
        Click(Arrow("A"));
        Assert.Equal(["A", "D"], Names);
        s.Execute("Rename", () => O("D").Name = "E", structural: true);
        Assert.Equal(["A", "E"], Names); // an edit elsewhere keeps them closed

        s.Select(O("C"));
        Assert.Equal(["A", "B", "C", "E"], Names);
        Click(Arrow("A"));
        Assert.Equal(["A", "E"], Names);
        Assert.Equal([O("C")], s.Selection); // still selected, although its row is hidden
        Click(Name(s, "E"), RawInputModifiers.Control);
        Assert.Equal([O("C"), O("E")], s.Selection);
        Assert.Equal(["A", "B", "C", "E"], Names);
        Click(Arrow("A"));
        Click(Name(s, "E"));
        Assert.Equal([O("E")], s.Selection);
        Click(Name(s, "A"), times: 2);
        Assert.Equal(["A", "B", "C", "E"], Names);
    }

    [AvaloniaFact]
    public void DroppingRows_PutsThemInTheObjectUnderTheMouse()
    {
        var s = OpenFamily();
        GameObject O(string name) => s.Scene.FindByName(name)!;
        void Drop(string what, Point at)
        {
            typeof(HierarchyPanel).GetField("_dragged", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(_panel, new[] { O(what) });
            foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
                _window!.DragDrop(at, step, new DataObject(), DragDropEffects.Move);
            Dispatcher.UIThread.RunJobs();
            _window!.UpdateLayout();
        }
        Point On(string name) => Name(s, name).TranslatePoint(new Point(3, 3), _window!)!.Value;
        Click(_panel!.RowOf(O("A").Id)!.GetVisualDescendants().OfType<ToggleButton>().Single());
        Drop("D", On("A"));
        Assert.Equal(["A", "B", "C", "D"], Names); // A opens, so what was dropped can be seen
        Assert.Equal(O("A").Id, O("D").ParentId);
        Drop("A", On("B")); // not into its own child
        Assert.Null(O("A").ParentId);
        Drop("B", new Point(100, 600)); // the empty part of the list
        Assert.Null(O("B").ParentId);
        AssertShown(s);
    }

    [AvaloniaFact]
    public void TheKeyboard_MovesOpensAndCloses()
    {
        var s = OpenFamily();
        void Press(PhysicalKey key, RawInputModifiers keys = RawInputModifiers.None) { _window!.KeyPressQwerty(key, keys); Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        Click(Name(s, "A"));
        Press(PhysicalKey.ArrowDown);
        Assert.Equal("B", s.Selected!.Name);
        Press(PhysicalKey.ArrowLeft); // closes B
        Assert.Equal(["A", "B", "D"], Names);
        Press(PhysicalKey.ArrowLeft); // goes to its parent
        Assert.Equal("A", s.Selected!.Name);
        Press(PhysicalKey.ArrowRight); // goes into A
        Assert.Equal("B", s.Selected!.Name);
        Press(PhysicalKey.ArrowRight);
        Assert.Equal(["A", "B", "C", "D"], Names);
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.ArrowDown);
        Assert.Equal("D", s.Selected!.Name);
        Press(PhysicalKey.ArrowUp, RawInputModifiers.Shift);
        Assert.Equal(["C", "D"], s.Selection.Select(o => o.Name).Order());
        Click(Name(s, "A"));
        Press(PhysicalKey.ArrowLeft);
        Assert.Equal(["A", "D"], Names);
        Press(PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(4, s.Selection.Count); // also those that were hidden
        Press(PhysicalKey.Delete);
        Assert.Empty(Names);
    }

    [AvaloniaFact]
    public void RightClickOnARow_OpensItsOwnMenu()
    {
        var session = Open(12);
        _panel!.Attach(session);
        _window!.CaptureRenderedFrame()?.Dispose();
        foreach (int at in new[] { 3, 1 }) // the second is inside another object
        {
            var o = session.Scene.Objects[at];
            var row = _panel.GetVisualDescendants().OfType<HierarchyRowView>().First(r => Rows.Any(x => x.View == r && x.Object == o));
            var text = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == o.Name);
            var point = text.TranslatePoint(new Avalonia.Point(4, 4), _window)!.Value;
            _window.MouseDown(point, MouseButton.Right);
            _window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            var menu = (MenuFlyout)typeof(HierarchyPanel).GetField("_rowMenu", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_panel)!;
            Assert.True(menu.IsOpen);
            var items = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Create Child", "Rename", "Cut", "Copy", "Paste Inside", "Duplicate", "Unparent", "Make Prefab", "Move Up", "Move Down", "Delete"], items.Select(i => (string)i.Header!));
            Assert.True(((MenuItem)items[0]).Items.Count > 5);
            Assert.Equal(at == 1, items.Single(i => (string)i.Header! == "Unparent").IsEnabled);
            items[^1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            Assert.Null(session.Scene.Find(o.Id));
            AssertShown(session);
        }
    }
}
