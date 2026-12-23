using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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

    private static TreeView Tree(HierarchyPanel p) => (TreeView)typeof(HierarchyPanel).GetField("_tree", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(p)!;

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
        Assert.Equal(session.Scene.Roots.Select(r => r.Id), Tree(_panel!).Items.OfType<TreeViewItem>().Select(i => ((GameObject)i.Tag!).Id));
        AssertShown(session);
        // It took 2,500 ms when every row was made again. The limit leaves room for a slow computer.
        Assert.InRange(undo, 0, 1500);
    }

    /// <summary>The rows are exactly the objects of the scene, in the same tree and order, each with its own name.</summary>
    private void AssertShown(EditorSession session)
    {
        Dispatcher.UIThread.RunJobs();
        Check(Tree(_panel!).Items, session.Scene.Roots);

        void Check(ItemCollection rows, IEnumerable<GameObject> objects)
        {
            var expected = objects.ToList();
            var shown = rows.OfType<TreeViewItem>().ToList();
            Assert.Equal(expected, shown.Select(r => (GameObject)r.Tag!));
            for (int i = 0; i < shown.Count; i++)
            {
                Assert.Equal(expected[i].Name, ((StackPanel)shown[i].Header!).Children.OfType<TextBlock>().Last().Text);
                Assert.Equal(session.IsSelected(expected[i]), shown[i].IsSelected);
                Check(shown[i].Items, session.Scene.GetChildren(expected[i].Id));
            }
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
                    Assert.Equal(all.Where(o => o.Name.Contains('1')), Tree(_panel!).Items.OfType<TreeViewItem>().Select(r => (GameObject)r.Tag!));
                    search.Text = "";
                    break;
            }
            if (session.Scene.Objects.Count < 10) session.Undo();
            AssertShown(session);
        }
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
            var row = _panel.GetVisualDescendants().OfType<TreeViewItem>().First(r => r.Tag == o);
            var text = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == o.Name);
            var point = text.TranslatePoint(new Avalonia.Point(4, 4), _window)!.Value;
            _window.MouseDown(point, MouseButton.Right);
            _window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            var menu = (MenuFlyout)typeof(HierarchyPanel).GetField("_rowMenu", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_panel)!;
            Assert.True(menu.IsOpen);
            var items = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Create Child", "Rename", "Duplicate", "Unparent", "Make Prefab", "Move Up", "Move Down", "Delete"], items.Select(i => (string)i.Header!));
            Assert.True(((MenuItem)items[0]).Items.Count > 5);
            Assert.Equal(at == 1, items[3].IsEnabled);
            items[^1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            Assert.Null(session.Scene.Find(o.Id));
            AssertShown(session);
        }
    }
}
