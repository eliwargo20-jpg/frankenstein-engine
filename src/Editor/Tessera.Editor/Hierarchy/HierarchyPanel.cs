using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.MainWindow;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;

namespace Tessera.Editor.Hierarchy;

/// <summary>
/// Scene hierarchy: a tree of game objects with search, creation menu, context actions (rename, duplicate, delete,
/// create child, unparent, reorder) and drag-and-drop re-parenting.
/// </summary>
public sealed class HierarchyPanel : UserControl
{
    private readonly TreeView _tree = new();
    private readonly TextBox _search = new() { Watermark = "Search objects", Classes = { "field" } };
    private readonly TextBlock _sceneLabel = new() { Classes = { "muted" }, Margin = new Thickness(10, 0, 10, 4), FontSize = 12 };
    private readonly HashSet<string> _collapsed = [];
    private readonly Dictionary<string, TreeViewItem> _items = new();
    private EditorSession? _session;
    private bool _syncingSelection;
    private GameObject? _dragObject;

    public HierarchyPanel()
    {
        var addButton = new Button { Classes = { "tool" }, Content = Icons.Make(Icons.Add), HorizontalAlignment = HorizontalAlignment.Right };
        ToolTip.SetTip(addButton, "Create a game object");
        addButton.Flyout = BuildCreateMenu(() => null);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new TextBlock { Text = "HIERARCHY", Classes = { "panelTitle" } });
        Grid.SetColumn(addButton, 1);
        header.Children.Add(addButton);

        _search.Margin = new Thickness(8, 0, 8, 6);
        _search.InnerLeftContent = new PathIcon { Data = StreamGeometry.Parse(Icons.Search), Width = 12, Height = 12, Margin = new Thickness(6, 0, 0, 0), Opacity = 0.6 };
        _search.TextChanged += (_, _) => Rebuild();

        _tree.SelectionChanged += OnTreeSelectionChanged;
        _tree.KeyDown += OnTreeKeyDown;
        DragDrop.SetAllowDrop(_tree, true);
        _tree.AddHandler(DragDrop.DropEvent, OnDrop);
        _tree.AddHandler(DragDrop.DragOverEvent, OnDragOver);

        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(_sceneLabel, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_sceneLabel);
        dock.Children.Add(_search);
        dock.Children.Add(_tree);
        Content = dock;
    }

    public void Attach(EditorSession? session)
    {
        if (_session is not null)
        {
            _session.SceneStructureChanged -= Rebuild;
            _session.SelectionChanged -= SyncSelection;
            _session.ObjectChanged -= OnObjectChanged;
        }
        _session = session;
        _collapsed.Clear();
        if (session is not null)
        {
            session.SceneStructureChanged += Rebuild;
            session.SelectionChanged += SyncSelection;
            session.ObjectChanged += OnObjectChanged;
        }
        Rebuild();
    }

    private void OnObjectChanged(GameObject? obj, ChangeSource source)
    {
        // Names/active flags shown in the tree may change from the inspector.
        if (obj is not null && _items.TryGetValue(obj.Id, out var item)) item.Header = MakeHeader(obj);
    }

    /// <summary>Menu of object types to create, as children of the object returned by <paramref name="parent"/>.</summary>
    private MenuFlyout BuildCreateMenu(Func<GameObject?> parent)
    {
        var menu = new MenuFlyout();
        foreach (var template in ObjectTemplates.All)
        {
            if (template.SeparatorBefore) menu.Items.Add(new Separator());
            var mi = new MenuItem { Header = template.Label };
            mi.Click += (_, _) => { if (_session is not null) template.Create(_session, parent()?.Id); };
            menu.Items.Add(mi);
        }
        return menu;
    }

    public void Rebuild()
    {
        // Clearing the tree raises SelectionChanged(null); don't let that clear the session selection.
        _syncingSelection = true;
        try { RebuildItems(); }
        finally { _syncingSelection = false; }
    }

    private void RebuildItems()
    {
        _items.Clear();
        _tree.Items.Clear();
        if (_session is null) { _sceneLabel.Text = ""; return; }
        var scene = _session.Scene;
        _sceneLabel.Text = $"Scene: {scene.Name}  ·  {scene.Objects.Count} objects";
        var filter = _search.Text?.Trim();
        if (!string.IsNullOrEmpty(filter))
        {
            foreach (var o in scene.Objects.Where(o => o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                                       || o.Components.Any(c => c.TypeName.Contains(filter, StringComparison.OrdinalIgnoreCase))))
                _tree.Items.Add(MakeItem(o, recurse: false));
        }
        else
        {
            foreach (var root in scene.Roots) _tree.Items.Add(MakeItem(root, recurse: true));
        }
        SyncSelection(_session.Selected);
    }

    private TreeViewItem MakeItem(GameObject obj, bool recurse, int depth = 0)
    {
        var item = new TreeViewItem { Header = MakeHeader(obj), Tag = obj, IsExpanded = !_collapsed.Contains(obj.Id) };
        item.PropertyChanged += (_, e) =>
        {
            if (e.Property != TreeViewItem.IsExpandedProperty) return;
            if (item.IsExpanded) _collapsed.Remove(obj.Id); else _collapsed.Add(obj.Id);
        };
        item.ContextMenu = BuildContextMenu(obj);
        item.AddHandler(PointerPressedEvent, (_, e) => _dragStart = (obj, e.GetPosition(this)), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        item.AddHandler(PointerMovedEvent, OnItemPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _items[obj.Id] = item;
        if (recurse && depth < 64 && _session is not null)
            foreach (var child in _session.Scene.GetChildren(obj.Id)) item.Items.Add(MakeItem(child, true, depth + 1));
        return item;
    }

    private (GameObject Obj, Point Pos)? _dragStart;

    private async void OnItemPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Point.Distance(start.Pos, e.GetPosition(this)) < 6) return;
        _dragStart = null;
        _dragObject = start.Obj;
        var data = new DataObject();
        data.Set("tessera/object", start.Obj.Id);
        await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
        _dragObject = null;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = _dragObject is not null ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (_session is null || _dragObject is null) return;
        var target = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.Tag as GameObject;
        if (target == _dragObject) return;
        if (target is not null && _session.Scene.IsSelfOrAncestor(_dragObject.Id, target.Id))
        {
            Debugging.Log.Warn("editor", $"Cannot move '{_dragObject.Name}' into its own child.");
            return;
        }
        _session.SetParent(_dragObject, target?.Id);
        if (target is not null) _collapsed.Remove(target.Id);
    }

    private Control MakeHeader(GameObject obj)
    {
        var icon = obj.GetComponent<Camera>() is not null ? "◉"
            : obj.GetComponent<Tilemaps.Tilemap>() is not null ? "▦"
            : obj.GetComponent<Particles.ParticleEmitter2D>() is not null ? "✦"
            : obj.GetComponent<SpriteRenderer>() is not null ? "▣" : "○";
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = icon, Foreground = new SolidColorBrush(Avalonia.Media.Color.Parse("#7F8796")), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = obj.Name, Opacity = obj.Active ? 1 : 0.45, VerticalAlignment = VerticalAlignment.Center });
        ToolTip.SetTip(panel, $"{obj.Name}\nid: {obj.Id}\n{string.Join(", ", obj.Components.Select(c => c.TypeName))}");
        return panel;
    }

    private ContextMenu BuildContextMenu(GameObject obj)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }
        var create = new MenuItem { Header = "Create Child" };
        foreach (var template in ObjectTemplates.All)
        {
            if (template.SeparatorBefore) create.Items.Add(new Separator());
            var mi = new MenuItem { Header = template.Label };
            mi.Click += (_, _) => { _collapsed.Remove(obj.Id); if (_session is not null) template.Create(_session, obj.Id); };
            create.Items.Add(mi);
        }
        menu.Items.Add(create);
        Item("Rename", () => RenameRequested?.Invoke(obj), "F2");
        Item("Duplicate", () => _session?.Duplicate(obj), "Ctrl+D");
        Item("Unparent", () => _session?.SetParent(obj, null)).IsEnabled = obj.ParentId is not null;
        menu.Items.Add(new Separator());
        Item("Move Up", () => Reorder(obj, -1));
        Item("Move Down", () => Reorder(obj, +1));
        menu.Items.Add(new Separator());
        Item("Delete", () => _session?.Delete(obj), "Delete");
        return menu;
    }

    /// <summary>Raised when the user asks to rename (the inspector focuses its name field).</summary>
    public event Action<GameObject>? RenameRequested;

    private void Reorder(GameObject obj, int direction)
    {
        if (_session is null) return;
        var siblings = _session.Scene.GetChildren(obj.ParentId).ToList();
        var i = siblings.IndexOf(obj);
        var j = i + direction;
        if (i < 0 || j < 0 || j >= siblings.Count) return;
        var targetIndex = _session.Scene.IndexOf(siblings[j]);
        _session.Execute($"Reorder {obj.Name}", () => _session.Scene.MoveInOrder(obj.Id, targetIndex), ChangeSource.Hierarchy, structural: true);
    }

    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _session is null) return;
        _session.Select((_tree.SelectedItem as TreeViewItem)?.Tag as GameObject);
    }

    private void SyncSelection(GameObject? obj)
    {
        _syncingSelection = true;
        try
        {
            if (obj is not null && _items.TryGetValue(obj.Id, out var item))
            {
                for (var p = item.Parent as TreeViewItem; p is not null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
                _tree.SelectedItem = item;
                item.BringIntoView();
            }
            else _tree.SelectedItem = null;
        }
        finally { _syncingSelection = false; }
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (_session?.Selected is not { } sel) return;
        if (e.Key == Key.Delete) { _session.Delete(sel); e.Handled = true; }
        else if (e.Key == Key.F2) { RenameRequested?.Invoke(sel); e.Handled = true; }
    }
}

internal static class VisualExtensions
{
    public static T? FindAncestorOfType<T>(this Visual visual, bool includeSelf) where T : Visual
    {
        for (Visual? v = includeSelf ? visual : visual.GetVisualParent(); v is not null; v = v.GetVisualParent())
            if (v is T t) return t;
        return null;
    }

    private static Visual? GetVisualParent(this Visual v) => Avalonia.VisualTree.VisualExtensions.GetVisualParent(v);
}
