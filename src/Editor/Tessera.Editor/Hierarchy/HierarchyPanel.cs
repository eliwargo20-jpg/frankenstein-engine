using System.Numerics;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Tessera.Editor.MainWindow;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;

namespace Tessera.Editor.Hierarchy;

/// <summary>
/// Scene hierarchy: a tree of game objects with search, creation menu, context actions (rename, duplicate, delete,
/// create child, unparent, reorder) and drag-and-drop re-parenting. Only the rows that can be seen have controls, so thousands of objects
/// open as quickly as a few.
/// </summary>
public sealed class HierarchyPanel : UserControl
{
    private readonly AvaloniaList<HierarchyRow> _shown = []; // the rows of the list, from top to bottom
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, AutoScrollToSelectedItem = false, Background = Brushes.Transparent };
    private readonly TextBox _search = new() { Watermark = "Search objects", Classes = { "field" } };
    private readonly TextBlock _sceneName = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sceneCount = new() { Classes = { "muted" }, FontSize = 12, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _sceneButton;
    private readonly HashSet<string> _collapsed = [];
    private readonly Dictionary<string, HierarchyRow> _rows = [];
    private readonly MenuFlyout _rowMenu; // one for all rows
    private GameObject? _menuFor;
    private EditorSession? _session;
    private bool _syncingSelection;
    private bool _adding; // Ctrl or Shift is held, so what is selected stays selected
    private IReadOnlyList<GameObject> _dragged = [];

    /// <summary>The "+" button.</summary>
    public Control AddButton { get; }

    /// <summary>Fills the menu of the scene name with the project's scenes and what can be done with them.</summary>
    public Action<ItemCollection>? FillSceneMenu { get; set; }
    /// <summary>Shows the scene's name and opens its menu.</summary>
    public Button SceneButton => _sceneButton;

    /// <summary>The row of an object, or null when it isn't listed or is scrolled away.</summary>
    public Control? RowOf(string objectId) =>
        _rows.TryGetValue(objectId, out var row) && row.Index >= 0 && _list.ContainerFromIndex(row.Index) is not null ? row.View : null;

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
        Avalonia.Automation.AutomationProperties.SetName(_search, "Search objects");
        _search.InnerLeftContent = new PathIcon { Data = StreamGeometry.Parse(Icons.Search), Width = 12, Height = 12, Margin = new Thickness(6, 0, 0, 0), Opacity = 0.6 };
        _search.TextChanged += (_, _) => Rebuild();

        _list.ItemsSource = _shown;
        _list.ItemTemplate = new FuncDataTemplate<HierarchyRow>((row, _) => row is null ? null : ViewOf(row));
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(PaddingProperty, default(Thickness)), new Setter(MinHeightProperty, 24d) } });
        // The theme's list marks the row under the mouse more faintly than its tree.
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":pointerover").Not(y => y.Class(":selected")).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters = { new Setter(BackgroundProperty, new DynamicResourceExtension("TreeViewItemBackgroundPointerOver")) },
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
        Avalonia.Automation.AutomationProperties.SetName(_list, "Objects");
        _list.ContainerPrepared += (_, e) => NameRow(e.Container);
        _list.SelectionChanged += OnListSelectionChanged;
        _list.AddHandler(PointerPressedEvent, OnListPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, OnListPointerReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerMovedEvent, OnListPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(KeyDownEvent, OnListKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.DoubleTapped += OnListDoubleTapped;
        _list.AddHandler(ContextRequestedEvent, OnListContextRequested);
        _rowMenu = LateMenu.Create(FillRowMenu);
        DragDrop.SetAllowDrop(_list, true);
        _list.AddHandler(DragDrop.DropEvent, OnDrop);
        _list.AddHandler(DragDrop.DragOverEvent, OnDragOver);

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
        dock.Children.Add(_list);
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
        _rows.Clear();
        _syncingSelection = true;
        try { _shown.Clear(); }
        finally { _syncingSelection = false; }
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
        RefreshVisibleRows();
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
        _sceneButton.IsVisible = _session is not null;
        if (_session is null) return;
        var scene = _session.Scene;
        _sceneName.Text = scene.Name;
        _sceneCount.Text = $"{scene.Objects.Count} object{(scene.Objects.Count == 1 ? "" : "s")}";
        Avalonia.Automation.AutomationProperties.SetName(_sceneButton, $"Scene: {scene.Name}");
        OpenParentsOfSelection();
        ShowRows();
        ShowSelection();
        ScrollTo(_session.Selected);
    }

    /// <summary>Lists the objects of the scene, without what is inside closed ones, or what the search finds.</summary>
    private void ShowRows()
    {
        if (_session is null) return;
        var scene = _session.Scene;
        foreach (var row in _rows.Values) row.Index = -1;
        var wanted = new List<HierarchyRow>(scene.Objects.Count);
        void Add(GameObject o, int depth, bool hasChildren)
        {
            if (!_rows.TryGetValue(o.Id, out var row)) _rows[o.Id] = row = new HierarchyRow(o);
            (row.Object, row.Depth, row.HasChildren, row.IsOpen, row.Index) = (o, depth, hasChildren, !_collapsed.Contains(o.Id), wanted.Count);
            wanted.Add(row);
        }

        if (Filter is { } filter)
        {
            foreach (var o in scene.Objects)
                if (o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || o.Components.Any(c => c.TypeName.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                    Add(o, 0, false);
        }
        else
        {
            var children = scene.Objects.ToLookup(o => o.ParentId);
            var next = new Stack<(GameObject Object, int Depth)>(scene.Roots.Reverse().Select(o => (o, 0)));
            while (next.TryPop(out var at))
            {
                var inside = children[at.Object.Id];
                Add(at.Object, at.Depth, inside.Any());
                if (!_collapsed.Contains(at.Object.Id))
                    foreach (var child in inside.Reverse()) next.Push((child, at.Depth + 1));
            }
        }
        foreach (var id in _rows.Keys.Where(id => scene.Find(id) is null).ToList()) _rows.Remove(id);

        // Removing selected rows changes the selection of the list; that must not change the selection of the session.
        _syncingSelection = true;
        try { RowList.Arrange(_shown, wanted); }
        finally { _syncingSelection = false; }
        RefreshVisibleRows();
    }

    private string? Filter => _search.Text?.Trim() is { Length: > 0 } text ? text : null;

    private void RefreshVisibleRows()
    {
        foreach (var container in _list.GetRealizedContainers())
        {
            if (container is not ListBoxItem { Content: HierarchyRow row }) continue;
            if (row.View is { } view) Fill(view, row);
            NameRow(container);
        }
    }

    /// <summary>What a screen reader says for a row.</summary>
    private static void NameRow(Control container)
    {
        if (container is ListBoxItem { Content: HierarchyRow row }) Avalonia.Automation.AutomationProperties.SetName(container, row.Object.Name);
    }

    /// <summary>Opens or closes an object in the list.</summary>
    private void SetOpen(HierarchyRow row, bool open)
    {
        if (!(open ? _collapsed.Remove(row.Object.Id) : _collapsed.Add(row.Object.Id))) return;
        ShowRows();
        ShowSelection();
    }

    /// <summary>Opens what the selected objects are in. True when something was closed.</summary>
    private bool OpenParentsOfSelection()
    {
        if (_session is null || Filter is not null || _collapsed.Count == 0) return false;
        bool opened = false;
        foreach (var o in _session.Selection)
        {
            int guard = _session.Scene.Objects.Count;
            for (var p = _session.Scene.Find(o.ParentId); p is not null && guard-- > 0; p = _session.Scene.Find(p.ParentId)) opened |= _collapsed.Remove(p.Id);
        }
        return opened;
    }

    private (GameObject Obj, Point Pos)? _dragStart;

    /// <summary>The object to select alone when the button is released without dragging.</summary>
    private GameObject? _selectOnRelease;

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragStart = null;
        _selectOnRelease = null;
        _adding = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != 0;
        if (_session is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source) return;
        if (source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null) return; // the arrow that opens a branch
        if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { Content: HierarchyRow { Object: var obj } } item) return;
        _dragStart = (obj, e.GetPosition(this));
        if (e.KeyModifiers != KeyModifiers.None || _session.Selection.Count < 2 || !_session.IsSelected(obj)) return;
        // The list would select only this object right away, and several could never be dragged together.
        _selectOnRelease = obj;
        item.Focus();
        e.Handled = true;
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragStart = null;
        if (_selectOnRelease is { } obj) _session?.Select(obj);
        _selectOnRelease = null;
    }

    /// <summary>What an action on <paramref name="obj"/> applies to: the whole selection if the object is part of it.</summary>
    private IReadOnlyList<GameObject> Targets(GameObject obj) => _session?.IsSelected(obj) == true ? _session.SelectionRoots() : [obj];

    private async void OnListPointerMoved(object? sender, PointerEventArgs e)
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
        var target = RowAt(e.Source)?.Object;
        if (target is not null && _dragged.Contains(target)) return;
        if (target is not null && _dragged.FirstOrDefault(o => _session.Scene.IsSelfOrAncestor(o.Id, target.Id)) is { } parent)
        {
            Debugging.Log.Warn("editor", $"Cannot move '{parent.Name}' into its own child.");
            return;
        }
        if (target is not null) _collapsed.Remove(target.Id);
        _session.SetParent(_dragged, target?.Id);
    }

    private static HierarchyRow? RowAt(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.Content as HierarchyRow;

    private HierarchyRowView ViewOf(HierarchyRow row)
    {
        var view = new HierarchyRowView(() => SetOpen(row, !row.IsOpen));
        Fill(view, row);
        return row.View = view;
    }

    private void Fill(HierarchyRowView view, HierarchyRow row)
    {
        var obj = row.Object;
        var icon = obj.GetComponent<Camera>() is not null ? "◉"
            : obj.GetComponent<Tilemaps.Tilemap>() is not null ? "▦"
            : obj.GetComponent<Particles.ParticleSystem2D>() is not null || obj.GetComponent<Particles.ParticleEmitter2D>() is not null ? "✦"
            : obj.GetComponent<SpriteRenderer>() is not null ? "▣" : "○";
        var copyOf = obj.Prefab is not null && _session?.PrefabOf(obj) is var (prefab, _) ? prefab : null;
        var about = $"{obj.Name}\nid: {obj.Id}\n{string.Join(", ", obj.Components.Select(c => c.TypeName))}"
            + (copyOf is not null ? $"\nCopy of prefab '{copyOf.Name}': it changes when the prefab changes." : obj.Prefab is not null ? "\nIts prefab is missing: it keeps its data." : "");
        view.Show(row, copyOf is not null ? "◆" : icon, copyOf is not null ? Tokens.Accent : Tokens.Muted, about);
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null) return; // it has done it already
        if (RowAt(e.Source) is not { HasChildren: true } row) return;
        SetOpen(row, !row.IsOpen);
        e.Handled = true;
    }

    private void OnListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { Content: HierarchyRow { Object: var obj } } row) return;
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
        items.Add(new Separator());
        Item("Cut", () => CopyRequested?.Invoke(Targets(obj), true), "Ctrl+X");
        Item("Copy", () => CopyRequested?.Invoke(Targets(obj), false), "Ctrl+C");
        Item("Paste Inside", () => { _collapsed.Remove(obj.Id); PasteInsideRequested?.Invoke(obj); });
        Item("Duplicate", () => _session?.Duplicate(Targets(obj)), "Ctrl+D");
        items.Add(new Separator());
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

    /// <summary>Raised by "Cut" (true) and "Copy" (false).</summary>
    public event Action<IReadOnlyList<GameObject>, bool>? CopyRequested;

    /// <summary>Raised by "Paste Inside" with the object that gets the copies.</summary>
    public event Action<GameObject>? PasteInsideRequested;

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

    private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _session is null) return;
        var chosen = _list.Selection.SelectedItems.OfType<HierarchyRow>().Select(r => r.Object).ToHashSet();
        // Selected objects inside closed ones have no row, so the list doesn't know about them.
        if (_adding) chosen.UnionWith(_session.Selection.Where(o => _rows.TryGetValue(o.Id, out var row) && row.Index < 0));
        // Keep the order in which they were selected; new ones come last.
        _session.Select(_session.Selection.Where(chosen.Contains).Concat(chosen.Where(o => !_session.IsSelected(o))).ToList());
    }

    private void SyncSelection(GameObject? obj)
    {
        if (OpenParentsOfSelection()) ShowRows();
        ShowSelection();
        ScrollTo(obj);
    }

    /// <summary>Marks the rows of the selected objects.</summary>
    private void ShowSelection()
    {
        var wanted = (_session?.Selection ?? []).Select(o => _rows.GetValueOrDefault(o.Id)?.Index ?? -1).Where(i => i >= 0).Order().ToList();
        if (wanted.SequenceEqual(_list.Selection.SelectedIndexes)) return;
        _syncingSelection = true;
        try
        {
            _list.Selection.BeginBatchUpdate();
            _list.Selection.Clear();
            for (int i = 0; i < wanted.Count;)
            {
                int last = i;
                while (last + 1 < wanted.Count && wanted[last + 1] == wanted[last] + 1) last++;
                _list.Selection.SelectRange(wanted[i], wanted[last]);
                i = last + 1;
            }
            if (_session?.Selected is { } newest && _rows.GetValueOrDefault(newest.Id) is { Index: >= 0 } from) _list.Selection.AnchorIndex = from.Index; // where Shift+click starts
            _list.Selection.EndBatchUpdate();
        }
        finally { _syncingSelection = false; }
    }

    private void ScrollTo(GameObject? obj)
    {
        if (obj is null || !_rows.TryGetValue(obj.Id, out var row) || row.Index < 0) return;
        if (_list.ItemsPanelRoot is not { IsMeasureValid: true, IsArrangeValid: true }) _list.UpdateLayout(); // it can't scroll to a row before it has caught up with changes
        _list.ScrollIntoView(row.Index);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        _adding = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != 0;
        if (_session is null) return;
        if (e.KeyModifiers == KeyModifiers.None && RowAt(e.Source) is { } row)
        {
            switch (e.Key)
            {
                case Key.Right or Key.Add when row is { HasChildren: true, IsOpen: false }: SetOpen(row, true); e.Handled = true; return;
                case Key.Left or Key.Subtract when row is { HasChildren: true, IsOpen: true }: SetOpen(row, false); e.Handled = true; return;
                case Key.Right when row.HasChildren: GoTo(_shown[row.Index + 1]); e.Handled = true; return;
                case Key.Left when Filter is null && _session.Scene.Find(row.Object.ParentId) is { } parent: GoTo(_rows[parent.Id]); e.Handled = true; return;
                case Key.Left or Key.Right: e.Handled = true; return;
            }
        }
        if (e is { Key: Key.A, KeyModifiers: KeyModifiers.Control } && Filter is null) { _session.SelectAll(); e.Handled = true; } // also those inside closed ones
        if (_session.Selected is not { } sel) return;
        if (e.Key == Key.Delete) { _session.Delete(_session.Selection); e.Handled = true; }
        else if (e.Key == Key.F2) { RenameRequested?.Invoke(sel); e.Handled = true; }
    }

    private void GoTo(HierarchyRow row)
    {
        _session?.Select(row.Object);
        _list.ContainerFromIndex(row.Index)?.Focus(NavigationMethod.Directional);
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
