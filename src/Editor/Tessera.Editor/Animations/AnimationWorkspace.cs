using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Animations;

/// <summary>
/// The Animation workspace: the project's animations on the left; the preview, the picture with its frames and the timeline in the
/// middle. The settings (<see cref="Settings"/>) are shown in the window's right panel.
/// </summary>
public sealed class AnimationWorkspace : UserControl
{
    private readonly AnimationStore _store;
    private readonly SheetPictures _pictures = new();
    private readonly AnimationPreview _preview = new();
    private readonly SheetCanvas _sheet = new();
    private readonly TimelineCanvas _timeline = new();
    private readonly AnimationSettingsView _settings;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBox _search = new() { Classes = { "field" }, Watermark = "Search animations", Margin = new Thickness(8, 4) };
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _hint = new() { Classes = { "muted" }, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sheetHint = new() { FontSize = 11, Foreground = Tokens.Muted, Margin = new Thickness(10, 5), TextWrapping = TextWrapping.Wrap };
    private readonly Button _use, _toScene, _duplicate, _rename, _delete, _create;
    private readonly Button _remove, _copy, _reverse, _left, _right;
    private readonly Grid _editor;
    private string? _id;

    /// <summary>The right panel of this workspace.</summary>
    public Control SettingsPanel { get; }
    public AnimationSettingsView Settings => _settings;
    public AnimationPreview Preview => _preview;
    public SheetCanvas Sheet => _sheet;
    public TimelineCanvas Timeline => _timeline;
    /// <summary>The id of the selected animation, or null.</summary>
    public string? Selected => _id;

    /// <summary>Another animation was selected.</summary>
    public event Action? StateChanged;
    public event Action<AnimationClip>? AddToSceneRequested;
    public event Action<AnimationClip>? UseOnObjectRequested;
    public event Action? ImportRequested;
    /// <summary>Asks for a new name; returns null when it was cancelled.</summary>
    public Func<string, Task<string?>>? AskName { get; set; }
    public Func<AnimationClip, Task<bool>>? AskDelete { get; set; }

    public AnimationWorkspace(AnimationStore store)
    {
        _store = store;
        _settings = new AnimationSettingsView(store);
        AutomationProperties.SetName(_search, "Search animations");
        _search.TextChanged += (_, _) => BuildList();

        _create = Tool(Icons.Add, "New animation");
        _create.Click += (_, _) => ShowCreateMenu(_create);
        _use = Text("Use on Object", "");
        _use.MaxWidth = 200;
        ToolTip.SetShowOnDisabled(_use, true);
        _toScene = Text("Add to Scene", "Put a new object that plays this animation into the open scene");
        _duplicate = Text("Duplicate", "Make a copy of this animation");
        _rename = Text("Rename", "Give this animation another name. Objects that use it keep it.");
        _delete = Tool(Icons.Delete, "Delete this animation");
        _use.Click += (_, _) => { if (_store.Get(_id) is { } c) UseOnObjectRequested?.Invoke(c); };
        _toScene.Click += (_, _) => { if (_store.Get(_id) is { } c) AddToSceneRequested?.Invoke(c); };
        _duplicate.Click += (_, _) => { if (_id is not null && _store.Duplicate(_id) is { } c) Select(c.Id); };
        _rename.Click += async (_, _) => await RenameAsync();
        _delete.Click += async (_, _) => await DeleteAsync();

        _left = Text("◀ Move", "Move the selected frames one place to the front");
        _right = Text("Move ▶", "Move the selected frames one place to the back");
        _copy = Text("Copy Frame", "Put a copy of the selected frames after them");
        _reverse = Text("Reverse", "Turn the order of the selected frames around, or of all frames when only one is selected");
        _remove = Text("Remove Frame", "Take the selected frames out of the animation. They stay in the picture.");
        _left.Click += (_, _) => { if (_timeline.Selection.Count > 0) Move(_timeline.Selection.Min() - 1); };
        _right.Click += (_, _) => { if (_timeline.Selection.Count > 0) Move(_timeline.Selection.Max() + 2); };
        _copy.Click += (_, _) => CopyFrames();
        _reverse.Click += (_, _) =>
        {
            var which = _timeline.Selection.Count > 1 ? _timeline.Selection.ToList() : AllFrames();
            Edit("Reverse frames", c => ClipSteps.Reverse(c, which));
        };
        _remove.Click += (_, _) => RemoveFrames();

        _sheet.CellsChosen += AddCells;
        _timeline.SelectionChanged += OnTimelineSelection;
        _timeline.MoveRequested += Move;
        _timeline.SecondsRequested += (i, s) => { if (_id is not null) _store.Edit(_id, "Frame time", c => ClipSteps.SetSeconds(c, [i], s), $"time:{i}"); };
        _timeline.DeleteRequested += RemoveFrames;
        _timeline.PlayRequested += _preview.TogglePlay;
        _preview.Moved += () => _timeline.SetTime(_preview.Time);
        _settings.CutEdited += ShowSheet;

        // ---- layout
        var heading = new DockPanel { Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(_create, Dock.Right);
        heading.Children.Add(_create);
        heading.Children.Add(new TextBlock { Text = "ANIMATIONS", Classes = { "panelTitle" } });
        var left = new DockPanel();
        foreach (var c in new Control[] { heading, _search }) { DockPanel.SetDock(c, Dock.Top); left.Children.Add(c); }
        left.Children.Add(new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        var actions = new WrapPanel { Children = { _use, _toScene, _duplicate, _rename, _delete } };
        foreach (var c in actions.Children) c.Margin = new Thickness(4, 0, 0, 0);
        DockPanel.SetDock(actions, Dock.Right);
        var bar = Bar(new DockPanel { Children = { actions, _title } }, new Thickness(0, 0, 0, 1));
        DockPanel.SetDock(bar, Dock.Top);

        DockPanel.SetDock(_sheetHint, Dock.Bottom);
        var sheet = new DockPanel { Children = { _sheetHint, _sheet } };
        var frames = new WrapPanel { Children = { _left, _right, _copy, _reverse, _remove } };
        foreach (var c in frames.Children) c.Margin = new Thickness(0, 0, 4, 0);
        var framesBar = Bar(frames, new Thickness(0, 1, 0, 1));
        var strip = new ScrollViewer { Content = _timeline, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = false, Height = TimelineCanvas.TimelineHeight + 16 };
        _editor = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,*"), RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto") };
        _editor.RowDefinitions[0].MinHeight = 200; // in a small window the middle scrolls, so that the preview stays usable
        Place(_preview, 0, 0, 1);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Place(splitter, 0, 1, 1);
        Place(sheet, 0, 2, 1);
        Place(framesBar, 2, 0, 3);
        Place(strip, 3, 0, 3);
        _editor.SizeChanged += (_, e) =>
        {
            // Without enough room side by side, the picture goes below the preview.
            bool narrow = e.NewSize.Width < 440;
            if (narrow != splitter.IsVisible) return;
            splitter.IsVisible = !narrow;
            Grid.SetColumnSpan(_preview, narrow ? 3 : 1);
            Grid.SetRow(sheet, narrow ? 1 : 0);
            Grid.SetColumn(sheet, narrow ? 0 : 2);
            Grid.SetColumnSpan(sheet, narrow ? 3 : 1);
            sheet.Height = narrow ? 200 : double.NaN;
        };
        var center = new DockPanel { Children = { bar, new Panel { Children = { _hint, new ScrollViewer { Content = _editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } } } };

        var leftBorder = new Border { Classes = { "panel" }, BorderThickness = new Thickness(0, 0, 1, 0), Child = left };
        Grid.SetColumn(center, 1);
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*"), Children = { leftBorder, center } };

        var title = new TextBlock { Text = "ANIMATION SETTINGS", Classes = { "panelTitle" } };
        DockPanel.SetDock(title, Dock.Top);
        SettingsPanel = new DockPanel { Children = { title, new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _settings } } };

        store.Changed += id => { if (id == _id) ShowClip(); };
        store.ListChanged += OnListChanged;
        SetTarget(null);
        ShowSelection();

        void Place(Control c, int row, int column, int span)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            Grid.SetColumnSpan(c, span);
            _editor.Children.Add(c);
        }
    }

    private static Border Bar(Control child, Thickness lines) =>
        new() { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = lines, Padding = new Thickness(10, 5), Child = child };

    private static Button Tool(string icon, string name)
    {
        var b = new Button { Classes = { "tool" }, Content = Icons.Make(icon) };
        ToolTip.SetTip(b, name);
        AutomationProperties.SetName(b, name);
        return b;
    }

    private static Button Text(string label, string tip)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(b, tip);
        return b;
    }

    // ------------------------------------------------------------------------------------------------ selection

    public void Select(string? id)
    {
        _id = _store.Get(id)?.Id;
        ShowSelection();
    }

    /// <summary>Tells the workspace which scene object "Use on" would change, or null when not exactly one is selected.</summary>
    public void SetTarget(string? objectName)
    {
        _use.IsEnabled = objectName is not null;
        _use.Content = new TextBlock { Text = objectName is null ? "Use on Object" : $"Use on {objectName}", TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetName(_use, "Use on Object");
        ToolTip.SetTip(_use, objectName is null ? "Select one object in the scene first" : $"'{objectName}' plays this animation when the scene starts");
    }

    /// <summary>Called when another project was opened, or when files changed.</summary>
    public void Reload()
    {
        _pictures.Clear();
        Select(_store.Get(_id)?.Id ?? _store.All.FirstOrDefault()?.Id);
    }

    private void OnListChanged()
    {
        if (_id is not null && _store.Get(_id) is null) { Select(_store.All.FirstOrDefault()?.Id); return; }
        BuildList();
        _title.Text = _store.Get(_id)?.Name ?? "No animation selected";
    }

    private void ShowSelection()
    {
        bool any = _id is not null;
        _editor.IsVisible = any;
        _hint.IsVisible = !any;
        _hint.Text = "An animation shows the frames of a picture one after another, such as a walking character.\n\nPress + on the left and choose a picture that has all the frames in it. Then click the frames in the order you want.";
        _use.IsVisible = _toScene.IsVisible = _duplicate.IsVisible = _rename.IsVisible = _delete.IsVisible = any;
        _timeline.Select([]);
        ShowClip();
        BuildList();
        _title.Text = _store.Get(_id)?.Name ?? "No animation selected";
        StateChanged?.Invoke();
    }

    private void ShowClip()
    {
        var clip = _store.Get(_id);
        var picture = _store.Picture(clip?.Texture);
        var bitmap = _pictures.Get(picture);
        _preview.Show(clip, bitmap, picture?.Meta);
        _timeline.Show(clip, bitmap, picture?.Meta);
        _settings.Show(_id, _timeline.Selection, bitmap);
        ShowSheet();
        ShowTools();
    }

    private void ShowSheet()
    {
        var clip = _store.Get(_id);
        var picture = _store.Picture(clip?.Texture);
        bool changed = _settings.CutChanged;
        _sheet.Show(_pictures.Get(picture), changed ? _settings.Candidate : picture?.Meta, changed ? [] : clip?.Frames ?? []);
        _sheetHint.Text = picture is null ? "The picture of this animation is missing. Choose one on the right."
            : _pictures.Get(picture) is null ? $"{picture.RelativePath} can't be opened as a picture."
            : !picture.Meta.IsSpriteSheet ? "Set columns and rows on the right until every frame has its own box, then press Cut Picture."
            : changed ? "These are the new lines. Press Cut Picture on the right to use them."
            : "Click a frame to add it. Drag over several to add them all.";
    }

    private void OnTimelineSelection()
    {
        _settings.Show(_id, _timeline.Selection, _pictures.Get(_store.Picture(_store.Get(_id)?.Texture)));
        ShowTools();
        if (_timeline.Selection.Count == 1) _preview.Go(_timeline.Selection.First());
    }

    private void ShowTools()
    {
        int count = _store.Get(_id)?.FrameCount ?? 0, chosen = _timeline.Selection.Count;
        _copy.IsEnabled = chosen > 0;
        _remove.IsEnabled = chosen > 0 && chosen < count;
        _left.IsEnabled = chosen > 0 && _timeline.Selection.Min() > 0;
        _right.IsEnabled = chosen > 0 && _timeline.Selection.Max() < count - 1;
        _reverse.IsEnabled = count > 1;
    }

    // ------------------------------------------------------------------------------------------------ frames

    private void Edit(string description, Action<AnimationClip> edit)
    {
        if (_id is not null) _store.Edit(_id, description, edit);
    }

    private List<int> AllFrames() => Enumerable.Range(0, _store.Get(_id)?.FrameCount ?? 0).ToList();

    /// <summary>Adds cells of the picture after the selected frames, or at the end.</summary>
    private void AddCells(IReadOnlyList<int> cells)
    {
        if (_store.Get(_id) is not { } clip) return;
        if (_settings.CutChanged || _store.CellCount(clip.Texture) == 0) return; // the picture must be cut first; the hint says so
        if (clip.FrameCount + cells.Count > AnimationClip.MaxFrames)
        {
            _sheetHint.Text = $"An animation can have at most {AnimationClip.MaxFrames} frames.";
            return;
        }
        int at = _timeline.Selection.Count > 0 ? _timeline.Selection.Max() + 1 : clip.FrameCount;
        Edit(cells.Count == 1 ? "Add frame" : "Add frames", c => ClipSteps.Insert(c, at, cells));
        // The next frame goes after these. While it plays it goes on, so the result can be seen.
        bool playing = _preview.Playing;
        _timeline.Select(Enumerable.Range(at, cells.Count));
        if (playing && !_preview.Playing) _preview.TogglePlay();
    }

    private void Move(int to)
    {
        var which = _timeline.Selection.ToList();
        if (which.Count == 0) return;
        int first = -1;
        Edit("Move frames", c => first = ClipSteps.Move(c, which, to));
        if (first >= 0) _timeline.Select(Enumerable.Range(first, which.Count));
    }

    private void CopyFrames()
    {
        var which = _timeline.Selection.ToList();
        if (which.Count == 0) return;
        Edit("Copy frames", c => ClipSteps.Duplicate(c, which));
        _timeline.Select(Enumerable.Range(which.Max() + 1, which.Count));
    }

    private void RemoveFrames()
    {
        var which = _timeline.Selection.ToList();
        bool removed = false;
        Edit("Remove frames", c => removed = ClipSteps.Remove(c, which));
        if (removed) _timeline.Select([Math.Min(which.Min(), _store.Get(_id)!.FrameCount - 1)]);
    }

    // ------------------------------------------------------------------------------------------------ list

    /// <summary>Makes an animation from a picture and selects it.</summary>
    public void Create(AssetEntry picture)
    {
        if (_store.Create(picture) is { } clip) Select(clip.Id);
    }

    private void ShowCreateMenu(Control at)
    {
        var menu = new MenuFlyout();
        foreach (var p in _store.Pictures)
        {
            var item = new MenuItem { Header = Path.GetFileNameWithoutExtension(p.FileName) };
            ToolTip.SetTip(item, p.RelativePath);
            item.Click += (_, _) => Create(p);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var import = new MenuItem { Header = "Import a Picture…" };
        import.Click += (_, _) => ImportRequested?.Invoke();
        menu.Items.Add(import);
        menu.ShowAt(at);
    }

    private void BuildList()
    {
        _list.Children.Clear();
        var search = (_search.Text ?? "").Trim();
        var clips = _store.All.Where(c => c.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var c in clips)
        {
            bool selected = c.Id == _id, changed = _store.IsChanged(c.Id);
            var b = new Button
            {
                Content = new TextBlock { Text = changed ? c.Name + " *" : c.Name, TextTrimming = TextTrimming.CharacterEllipsis }, FontSize = 12, Padding = new Thickness(12, 4), CornerRadius = new CornerRadius(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = selected ? Tokens.Selected : Brushes.Transparent, FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
            };
            AutomationProperties.SetName(b, c.Name);
            ToolTip.SetTip(b, changed ? "Has unsaved changes" : _store.PathOf(c.Id));
            b.Click += (_, _) => Select(c.Id);
            _list.Children.Add(b);
        }
        if (clips.Count == 0) Note(search.Length > 0 ? "Nothing found." : "None yet. Press + to make one from a picture.");
        if (_store.LoadProblems.Count > 0) Note($"⚠ {_store.LoadProblems.Count} problem(s) kept animation files from opening. The files are unchanged; see the console.");

        void Note(string text) => _list.Children.Add(new TextBlock { Text = text, FontSize = 11, Classes = { "muted" }, Margin = new Thickness(10, 4), TextWrapping = TextWrapping.Wrap });
    }

    private async Task RenameAsync()
    {
        if (_store.Get(_id) is not { } c || AskName is null) return;
        if (await AskName(c.Name) is { } name) _store.Rename(c.Id, name);
    }

    private async Task DeleteAsync()
    {
        if (_store.Get(_id) is not { } c || AskDelete is null || !await AskDelete(c)) return;
        _store.Delete(c.Id);
    }
}
