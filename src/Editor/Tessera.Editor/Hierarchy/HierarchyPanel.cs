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
    private readonly TreeView _tree = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBox _search = new() { Watermark = "Search objects", Classes = { "field" } };
    private readonly TextBlock _sceneName = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sceneCount = new() { Classes = { "muted" }, FontSize = 12, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _sceneButton;
    private readonly HashSet<string> _collapsed = [];
    private readonly Dictionary<string, TreeViewItem> _items = new();
    private readonly Dictionary<string, (string Icon, bool Active, string About)> _shown = []; // what each row says now
    private readonly MenuFlyout _rowMenu; // one for all rows
    private GameObject? _menuFor;
    private EditorSession? _session;
    private bool _syncingSelection;
    private IReadOnlyList<GameObject> _dragged = [];

    /// <summary>The "+" button.</summary>
    public Control AddButton { get; }

    /// <summary>Fills the menu of the scene name with the project's scenes and what can be done with them.</summary>
    public Action<ItemCollection>? FillSceneMenu { get; set; }
    /// <summary>Shows the scene's name and opens its menu.</summary>
    public Button SceneButton => _sceneButton;

    /// <summary>The row of an object, or null when it isn't listed.</summary>
    public Control? RowOf(string objectId) => _items.TryGetValue(objectId, out var item) ? item.Header as Control : null;

    public HierarchyPanel()
    {
        var addButton = new Button { Classes = { "tool" }, Content = Icons.Make(Icons.Add), HorizontalAlignment = HorizontalAlignment.Right };
        ToolTip.SetTip(addButton, "Create a game object");
        Avalonia.Automation.AutomationProperties.SetName(addButton, "Add an object");
        addButton.Flyout = BuildCreateMenu(() => null);
        AddButton = addButton;

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new TextBlock { Text = "HIERARCHY", Classes = { "panelTitle" } });
        Grid.SetColumn(addButton, 1);
        header.Children.Add(addButton);

        _search.Margin = new Thickness(8, 0, 8, 6);
        _search.InnerLeftContent = new PathIcon { Data = StreamGeometry.Parse(Icons.Search), Width = 12, Height = 12, Margin = new Thickness(6, 0, 0, 0), Opacity = 0.6 };
        _search.TextChanged += (_, _) => Rebuild();

        _tree.SelectionChanged += OnTreeSelectionChanged;
        _tree.AddHandler(PointerPressedEvent, OnTreePointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _tree.AddHandler(PointerReleasedEvent, OnTreePointerReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _tree.AddHandler(PointerMovedEvent, OnTreePointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _tree.KeyDown += OnTreeKeyDown;
        _tree.AddHandler(ContextRequestedEvent, OnTreeContextRequested);
        _rowMenu = LateMenu.Create(FillRowMenu);
        DragDrop.SetAllowDrop(_tree, true);
        _tree.AddHandler(DragDrop.DropEvent, OnDrop);
        _tree.AddHandler(DragDrop.DragOverEvent, OnDragOver);

        var arrow = Icons.Make(Icons.Down);
        var scene = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { _sceneName, _sceneCount, arrow } };
        Grid.SetColumn(_sceneCount, 1);
        Grid.SetColumn(arrow, 2);
        var scenes = LateMenu.Create(items => FillSceneMenu?.Invoke(items));
        scenes.Placement = PlacementMode.BottomEdgeAlignedLeft;
        _sceneButton = new Button { Content = scene, Flyout = scenes, Margin = new Thickness(8, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(_sceneButton, "The open scene. Click to open another one, or to add, rename, copy or delete scenes");

        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(_sceneButton, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_sceneButton);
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
        _items.Clear();
        _shown.Clear();
        _tree.Items.Clear();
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
        if (_session is null) return;
        foreach (var o in _session.Selection)
            if (_items.TryGetValue(o.Id, out var item)) ShowHeader(item, o);
    }

    /// <summary>Menu of object types to create, as children of the object returned by <paramref name="parent"/>.</summary>
    private MenuFlyout BuildCreateMenu(Func<GameObject?> parent)
    {
        var menu = new MenuFlyout();
        ObjectTemplates.AddTo(menu.Items, template => { if (_session is not null) template.Create(_session, parent()?.Id); });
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
        _sceneButton.IsVisible = _session is not null;
        if (_session is null) return;
        var scene = _session.Scene;
        _sceneName.Text = scene.Name;
        _sceneCount.Text = $"{scene.Objects.Count} object{(scene.Objects.Count == 1 ? "" : "s")}";
        Avalonia.Automation.AutomationProperties.SetName(_sceneButton, $"Scene: {scene.Name}");
        var filter = _search.Text?.Trim();
        if (!string.IsNullOrEmpty(filter))
        {
            Arrange(_tree.Items, scene.Objects.Where(o => o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                                       || o.Components.Any(c => c.TypeName.Contains(filter, StringComparison.OrdinalIgnoreCase))), null);
        }
        else Arrange(_tree.Items, scene.Roots, scene.Objects.ToLookup(o => o.ParentId));
        foreach (var id in _items.Keys.Where(id => scene.Find(id) is null).ToList())
        {
            _items.Remove(id);
            _shown.Remove(id);
        }
        SyncSelection(_session.Selected);
    }

    /// <summary>
    /// Makes a branch show these objects in this order. Rows that exist already are kept and only change where they have to: making a row is
    /// slow, and most edits touch one of perhaps thousands.
    /// </summary>
    /// <param name="children">The objects under each object, or null to show no children (search results).</param>
    private void Arrange(ItemCollection rows, IEnumerable<GameObject> objects, ILookup<string?, GameObject>? children, int depth = 0)
    {
        var wanted = objects.Select(o => (Object: o, Row: RowFor(o))).ToList();
        var keep = wanted.Select(w => w.Row).ToHashSet();
        for (int i = rows.Count - 1; i >= 0; i--)
            if (rows[i] is not TreeViewItem row || !keep.Contains(row)) rows.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            var row = wanted[i].Row;
            if (i < rows.Count && rows[i] == row) continue;
            if (i + 1 < rows.Count && rows[i + 1] == row) { rows.RemoveAt(i); continue; } // the one in between comes later or goes
            (row.Parent as ItemsControl)?.Items.Remove(row);
            rows.Insert(i, row);
        }
        foreach (var (o, row) in wanted)
            if (children is not null && depth < 64) Arrange(row.Items, children[o.Id], children, depth + 1);
            else row.Items.Clear();
    }

    private TreeViewItem RowFor(GameObject obj)
    {
        if (!_items.TryGetValue(obj.Id, out var row))
        {
            var id = obj.Id;
            var made = _items[id] = row = new TreeViewItem();
            row.IsExpanded = !_collapsed.Contains(id);
            row.PropertyChanged += (_, e) =>
            {
                if (e.Property != TreeViewItem.IsExpandedProperty) return;
                if (made.IsExpanded) _collapsed.Remove(id); else _collapsed.Add(id);
            };
        }
        row.Tag = obj;
        row.IsExpanded = !_collapsed.Contains(obj.Id);
        ShowHeader(row, obj);
        return row;
    }

    private (GameObject Obj, Point Pos)? _dragStart;

    /// <summary>The object to select alone when the button is released without dragging.</summary>
    private GameObject? _selectOnRelease;

    private void OnTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragStart = null;
        _selectOnRelease = null;
        if (_session is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source) return;
        if (source.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>(includeSelf: true) is not null) return; // the arrow that opens a branch
        if (source.FindAncestorOfType<TreeViewItem>(includeSelf: true) is not { Tag: GameObject obj } item) return;
        _dragStart = (obj, e.GetPosition(this));
        if (e.KeyModifiers != KeyModifiers.None || _session.Selection.Count < 2 || !_session.IsSelected(obj)) return;
        // The tree would select only this object right away, and several could never be dragged together.
        _selectOnRelease = obj;
        item.Focus();
        e.Handled = true;
    }

    private void OnTreePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragStart = null;
        if (_selectOnRelease is { } obj) _session?.Select(obj);
        _selectOnRelease = null;
    }

    /// <summary>What an action on <paramref name="obj"/> applies to: the whole selection if the object is part of it.</summary>
    private IReadOnlyList<GameObject> Targets(GameObject obj) => _session?.IsSelected(obj) == true ? _session.SelectionRoots() : [obj];

    private async void OnTreePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Point.Distance(start.Pos, e.GetPosition(this)) < 6) return;
        _dragStart = null;
        _selectOnRelease = null;
        _dragged = Targets(start.Obj);
        var data = new DataObject();
        data.Set("tessera/object", start.Obj.Id);
        await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
        _dragged = [];
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = _dragged.Count > 0 ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (_session is null || _dragged.Count == 0) return;
        var target = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.Tag as GameObject;
        if (target is not null && _dragged.Contains(target)) return;
        if (target is not null && _dragged.FirstOrDefault(o => _session.Scene.IsSelfOrAncestor(o.Id, target.Id)) is { } parent)
        {
            Debugging.Log.Warn("editor", $"Cannot move '{parent.Name}' into its own child.");
            return;
        }
        _session.SetParent(_dragged, target?.Id);
        if (target is not null) _collapsed.Remove(target.Id);
    }

    private void ShowHeader(TreeViewItem row, GameObject obj)
    {
        var icon = obj.GetComponent<Camera>() is not null ? "◉"
            : obj.GetComponent<Tilemaps.Tilemap>() is not null ? "▦"
            : obj.GetComponent<Particles.ParticleSystem2D>() is not null || obj.GetComponent<Particles.ParticleEmitter2D>() is not null ? "✦"
            : obj.GetComponent<SpriteRenderer>() is not null ? "▣" : "○";
        var copyOf = obj.Prefab is not null && _session?.PrefabOf(obj) is var (prefab, _) ? prefab : null;
        var about = $"{obj.Name}\nid: {obj.Id}\n{string.Join(", ", obj.Components.Select(c => c.TypeName))}"
            + (copyOf is not null ? $"\nCopy of prefab '{copyOf.Name}': it changes when the prefab changes." : obj.Prefab is not null ? "\nIts prefab is missing: it keeps its data." : "");
        var shown = (icon, obj.Active, about);
        if (_shown.TryGetValue(obj.Id, out var before) && before == shown) return;
        _shown[obj.Id] = shown;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = copyOf is not null ? "◆" : icon, Foreground = copyOf is not null ? Tokens.Accent : Tokens.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = obj.Name, Opacity = obj.Active ? 1 : 0.45, VerticalAlignment = VerticalAlignment.Center });
        ToolTip.SetTip(panel, about);
        row.Header = panel;
    }

    private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true) is not { Tag: GameObject obj } row) return;
        _menuFor = obj;
        _rowMenu.ShowAt(row, showAtPointer: e.TryGetPosition(row, out _));
        e.Handled = true;
    }

    private void FillRowMenu(ItemCollection items)
    {
        if (_menuFor is not { } obj) return;
        MenuItem Item(string header, Action action, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
            mi.Click += (_, _) => action();
            items.Add(mi);
            return mi;
        }
        var create = new MenuItem { Header = "Create Child" };
        ObjectTemplates.AddTo(create.Items, template => { _collapsed.Remove(obj.Id); if (_session is not null) template.Create(_session, obj.Id); });
        items.Add(create);
        Item("Rename", () => { _session?.Select(obj); RenameRequested?.Invoke(obj); }, "F2");
        Item("Duplicate", () => _session?.Duplicate(Targets(obj)), "Ctrl+D");
        Item("Unparent", () => _session?.SetParent(Targets(obj), null)).IsEnabled = obj.ParentId is not null;
        items.Add(new Separator());
        if (_session?.PrefabOf(obj) is var (prefab, _))
        {
            Item($"Apply Changes to Prefab '{prefab.Name}'", () => _session?.ApplyToPrefab(obj));
            Item("Revert to Prefab", () => _session?.RevertToPrefab(obj));
            Item("Unlink from Prefab", () => _session?.UnlinkFromPrefab(obj));
            Item("Show Prefab in Assets", () => ShowPrefabRequested?.Invoke(prefab.Id));
        }
        else if (obj.Prefab is not null) Item("Unlink from Missing Prefab", () => _session?.UnlinkFromPrefab(obj));
        else Item("Make Prefab", () => _session?.MakePrefab(obj));
        items.Add(new Separator());
        Item("Move Up", () => Reorder(obj, -1));
        Item("Move Down", () => Reorder(obj, +1));
        items.Add(new Separator());
        Item("Delete", () => _session?.Delete(Targets(obj)), "Delete");
    }

    /// <summary>Raised by "Show Prefab in Assets" with the prefab's id.</summary>
    public event Action<string>? ShowPrefabRequested;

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
        var objects = _tree.SelectedItems.OfType<TreeViewItem>().Select(i => i.Tag).OfType<GameObject>().ToList();
        // Keep the order in which they were selected; new ones come last.
        _session.Select(_session.Selection.Where(objects.Contains).Concat(objects.Where(o => !_session.IsSelected(o))).ToList());
    }

    private void SyncSelection(GameObject? obj)
    {
        _syncingSelection = true;
        try
        {
            var items = (_session?.Selection ?? []).Select(o => _items.GetValueOrDefault(o.Id)).OfType<TreeViewItem>().ToList();
            foreach (var item in items)
                for (var p = item.Parent as TreeViewItem; p is not null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
            if (items.Count < 2 && _tree.SelectedItems.Count > 1) _tree.SelectedItems.Clear();
            if (items.Count < 2) _tree.SelectedItem = items.FirstOrDefault();
            else if (!_tree.SelectedItems.OfType<TreeViewItem>().ToHashSet().SetEquals(items))
            {
                _tree.SelectedItems.Clear();
                foreach (var item in items) _tree.SelectedItems.Add(item);
            }
            if (obj is not null && _items.TryGetValue(obj.Id, out var last)) last.BringIntoView();
        }
        finally { _syncingSelection = false; }
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (_session?.Selected is not { } sel) return;
        if (e.Key == Key.Delete) { _session.Delete(_session.Selection); e.Handled = true; }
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
