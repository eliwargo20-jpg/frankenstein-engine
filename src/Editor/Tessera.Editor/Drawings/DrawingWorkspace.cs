using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;
using Drawing = Tessera.Drawings.Drawing;

namespace Tessera.Editor.Drawings;

/// <summary>
/// The Draw page: tools on the left, the canvas in the middle, the live preview in the upper right with the settings below it, and the
/// costumes at the bottom. It only arranges these parts; <see cref="DrawingEditor"/> does the work.
/// </summary>
public sealed class DrawingWorkspace : UserControl
{
    private readonly DrawingStore _store;
    private readonly CostumePictures _pictures;
    private readonly ComboBox _picker = new() { FontSize = 12, Width = 180, PlaceholderText = "No drawing" };
    private readonly TextBlock _zoom = new() { FontSize = 12, Width = 46, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 11, Foreground = Tokens.Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _where = new() { FontSize = 11, Foreground = Tokens.Muted, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _saidTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Control _hint;
    private readonly Button _drawingMenu, _toScene, _use;
    private readonly List<Control> _needDrawing = [];
    private readonly Grid _grid = new() { ColumnDefinitions = new("Auto,*,4,290") };
    private readonly Grid _middle = new() { RowDefinitions = new("*,4,158") };
    private readonly Grid _side = new() { RowDefinitions = new("210,4,*") };
    private readonly Border _tools, _strip, _right;
    private readonly Control _previewPanel, _settingsPanel;
    private readonly GridSplitter _sideSplitter, _stripSplitter, _previewSplitter;
    private DrawLayout _layout;
    private bool _filling;

    public DrawingEditor Editor { get; }
    public DrawingCanvas Canvas { get; }
    public DrawingPreview Preview { get; }
    public CostumeStrip Costumes { get; }
    public DrawLayout Arrangement { get => _layout; set { _layout = value; Arrange(); } }

    /// <summary>Another drawing was opened, or what can be undone changed.</summary>
    public event Action? StateChanged;
    /// <summary>The panels or the grid changed and should be remembered.</summary>
    public event Action? ArrangementChanged;
    public event Action<Drawing, int>? AddToSceneRequested;
    public event Action<Drawing, int>? UseOnObjectRequested;
    public event Action<Drawing>? AnimateRequested;
    /// <summary>Asks for a name. Title, label and what is there now; returns null when it was cancelled.</summary>
    public Func<string, string, string, Task<string?>>? AskName { get; set; }
    public Func<Drawing, Task<bool>>? AskDelete { get; set; }

    public DrawingWorkspace(DrawingStore store, DrawLayout? layout = null)
    {
        _store = store;
        _layout = layout ?? new();
        _pictures = new CostumePictures(store);
        Editor = new DrawingEditor(store) { AskText = async () => AskName is null ? null : await AskName("Add text", "Text", "") };
        Canvas = new DrawingCanvas(Editor, _pictures);
        Preview = new DrawingPreview(Editor, _pictures);
        Costumes = new CostumeStrip(Editor) { AskName = name => Ask("Rename costume", name) };
        var layers = new LayersPanel(Editor) { AskName = name => Ask("Rename layer", name) };

        // ---- top
        AutomationProperties.SetName(_picker, "Drawing");
        ToolTip.SetTip(_picker, "The drawing that is open");
        _picker.SelectionChanged += (_, _) => { if (!_filling && _picker.SelectedItem is ComboBoxItem { Tag: string id }) Open(id); };
        var add = Ui.Text("+ New", "Make a new drawing", () => { });
        add.Click += (_, _) => NewMenu().ShowAt(add);
        _drawingMenu = Ui.Text("Drawing ▾", "Name, size and copies of this drawing", () => { });
        _drawingMenu.Click += (_, _) => DrawingMenu().ShowAt(_drawingMenu);
        _toScene = Ui.Text("Add to Scene", "Put a new object that shows this costume into the open scene", () => { if (Editor.Drawing is { } d) AddToSceneRequested?.Invoke(d, Editor.CostumeIndex); });
        _use = Ui.Text("Use on Object", "", () => { if (Editor.Drawing is { } d) UseOnObjectRequested?.Invoke(d, Editor.CostumeIndex); });
        _use.MaxWidth = 200;
        ToolTip.SetShowOnDisabled(_use, true);
        AutomationProperties.SetName(_zoom, "Zoom");
        var view = Ui.Text("View ▾", "Grid, see-through costumes and panels", () => { });
        view.Click += (_, _) => ViewMenu().ShowAt(view);
        var smaller = Ui.Text("−", "Zoom out (Ctrl+-)", () => Canvas.ZoomBy(1 / 1.25));
        var larger = Ui.Text("+", "Zoom in (Ctrl++)", () => Canvas.ZoomBy(1.25));
        AutomationProperties.SetName(smaller, "Zoom out");
        AutomationProperties.SetName(larger, "Zoom in");
        var fit = Ui.Text("Fit", "Show the whole drawing (Ctrl+0)", Canvas.Fit);
        var bar = new WrapPanel { Children = { _picker, add, _drawingMenu, _toScene, _use, smaller, _zoom, larger, fit, view } };
        foreach (var c in bar.Children) c.Margin = new Thickness(0, 2, 4, 2);
        _needDrawing.AddRange([_drawingMenu, _toScene, smaller, _zoom, larger, fit]);
        var top = new Border { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 3), Child = bar };

        // ---- middle
        _hint = Hint();
        DockPanel.SetDock(_where, Dock.Right);
        var status = new Border { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(8, 3), MinHeight = 22, Child = new DockPanel { Children = { _where, _status } } };
        DockPanel.SetDock(status, Dock.Bottom);
        var center = new DockPanel { Children = { status, new Panel { Children = { Canvas, _hint } } } };
        _strip = new Border { Background = Tokens.Panel, Child = Costumes };
        _stripSplitter = Splitter(GridResizeDirection.Rows);
        Put(_middle, center, 0, 0);
        Put(_middle, _stripSplitter, 1, 0);
        Put(_middle, _strip, 2, 0);

        // ---- right: the preview is always on top, in the upper right corner
        _previewPanel = Titled("LIVE PREVIEW", Preview);
        _settingsPanel = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Children = { Section("PROPERTIES", new PropertiesPanel(Editor)), Section("COLORS", new ColorPanel(Editor)), Section("LAYERS", layers) } },
        };
        _previewSplitter = Splitter(GridResizeDirection.Rows);
        Put(_side, _previewPanel, 0, 0);
        Put(_side, _previewSplitter, 1, 0);
        Put(_side, _settingsPanel, 2, 0);
        _right = new Border { Background = Tokens.Panel, Child = _side };
        _tools = new Border { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 0, 1, 0), Width = 96, Child = new ToolPanel(Editor) };
        _sideSplitter = Splitter(GridResizeDirection.Columns);
        Put(_grid, _tools, 0, 0);
        Put(_grid, _middle, 0, 1);
        Put(_grid, _sideSplitter, 0, 2);
        Put(_grid, _right, 0, 3);
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Children = { top, _grid } };

        // ---- behavior
        foreach (var s in new[] { _sideSplitter, _stripSplitter, _previewSplitter }) s.DragCompleted += (_, _) => Remember();
        _grid.SizeChanged += (_, _) => Arrange();
        Costumes.ImportRequested += () => _ = ImportAsync(false);
        Costumes.ExportRequested += () => _ = ExportAsync();
        Costumes.AnimateRequested += () => { if (Editor.Drawing is { } d) AnimateRequested?.Invoke(d); };
        Editor.Said += Say;
        _saidTimer.Tick += (_, _) => { _saidTimer.Stop(); _status.Text = ""; };
        Editor.StateChanged += () => StateChanged?.Invoke();
        Canvas.ViewChanged += () => _zoom.Text = $"{Canvas.Zoom * 100:0}%";
        Canvas.PointerChanged += () => _where.Text = Canvas.PointerAt is { } p ? $"{(int)p.X}, {(int)p.Y}" : "";
        store.ListChanged += Fill;
        AddHandler(KeyDownEvent, OnKey);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Space) Canvas.HoldSpace(false); });
        SetTarget(null);
        Arrange();
        Fill();
    }

    private async Task<string?> Ask(string title, string name) => AskName is null ? null : await AskName(title, "Name", name);

    private static void Put(Grid grid, Control c, int row, int column) { Grid.SetRow(c, row); Grid.SetColumn(c, column); grid.Children.Add(c); }
    private static GridSplitter Splitter(GridResizeDirection d) => new() { ResizeDirection = d };

    private static DockPanel Titled(string title, Control content)
    {
        var t = new TextBlock { Text = title, Classes = { "panelTitle" } };
        DockPanel.SetDock(t, Dock.Top);
        return new DockPanel { Children = { t, content } };
    }

    /// <summary>A part of the settings that can be folded away.</summary>
    private static StackPanel Section(string title, Control content)
    {
        var text = new TextBlock { Text = "▾ " + title, Classes = { "panelTitle" } };
        var head = new Button { Content = text, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, Focusable = false };
        AutomationProperties.SetName(head, title);
        ToolTip.SetTip(head, "Show or hide this part");
        head.Click += (_, _) => { content.IsVisible = !content.IsVisible; text.Text = (content.IsVisible ? "▾ " : "▸ ") + title; };
        return new StackPanel { Children = { head, content } };
    }

    private Control Hint()
    {
        var shapes = Ui.Text("Draw with Shapes", "", () => Create(false));
        var pixels = Ui.Text("Draw with Pixels", "", () => Create(true));
        var import = Ui.Text("Open a Picture…", "", () => _ = ImportAsync(true));
        return new StackPanel
        {
            Spacing = 10, MaxWidth = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = "Draw the pictures for your game", FontSize = 16, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center },
                new TextBlock { Text = "Shapes stay sharp in every size and can always be changed. Pixels are for painting and pixel art. A drawing can have both.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Children = { Spaced(shapes), Spaced(pixels), Spaced(import) } },
            },
        };
        static Control Spaced(Control c) { c.Margin = new Thickness(4); return c; }
    }

    /// <summary>Shows a sentence below the canvas for a while.</summary>
    public void Say(string text)
    {
        _status.Text = text;
        ToolTip.SetTip(_status, text);
        _saidTimer.Stop();
        _saidTimer.Start();
    }

    // ------------------------------------------------------------------------------------------------ panels

    private void Arrange()
    {
        var l = _layout;
        // In a small window the canvas keeps at least half of the room.
        double wide = _grid.Bounds.Width > 0 ? _grid.Bounds.Width : 1200, high = _grid.Bounds.Height > 0 ? _grid.Bounds.Height : 800;
        double Within(double v, double min, double max) => double.IsFinite(v) ? Math.Clamp(v, min, Math.Max(min, max)) : min;
        bool side = l.ShowPreview || l.ShowSettings;
        _tools.IsVisible = l.ShowTools;
        _right.IsVisible = _sideSplitter.IsVisible = side;
        Column(2, side ? 4 : 0);
        Column(3, side ? Within(l.SideWidth, DrawLayout.MinSide, Math.Min(DrawLayout.MaxSide, wide * 0.42)) : 0);
        _strip.IsVisible = _stripSplitter.IsVisible = l.ShowCostumes;
        Row(_middle, 1, l.ShowCostumes ? 4 : 0);
        Row(_middle, 2, l.ShowCostumes ? Within(l.CostumesHeight, DrawLayout.MinStrip, Math.Min(DrawLayout.MaxStrip, high * 0.4)) : 0);
        _previewPanel.IsVisible = l.ShowPreview;
        _settingsPanel.IsVisible = l.ShowSettings;
        _previewSplitter.IsVisible = l.ShowPreview && l.ShowSettings;
        _side.RowDefinitions[0].Height = !l.ShowPreview ? new(0) : !l.ShowSettings ? new(1, GridUnitType.Star) : new(Within(l.PreviewHeight, DrawLayout.MinPreview, Math.Min(DrawLayout.MaxPreview, high * 0.5)));
        Row(_side, 1, l.ShowPreview && l.ShowSettings ? 4 : 0);
        _side.RowDefinitions[2].Height = l.ShowSettings ? new(1, GridUnitType.Star) : new(0);
        (Canvas.ShowGrid, Canvas.GridSize, Canvas.ShowPixels, Canvas.ShowNeighbours) = (l.Grid, Math.Clamp(l.GridSize, 1, 512), l.PixelLines, l.Neighbours);
        Canvas.InvalidateVisual();

        void Column(int i, double w) => _grid.ColumnDefinitions[i].Width = new(w);
        static void Row(Grid g, int i, double h) => g.RowDefinitions[i].Height = new(h);
    }

    /// <summary>After a line between two panels was dragged.</summary>
    private void Remember()
    {
        if (_right.IsVisible) _layout.SideWidth = _grid.ColumnDefinitions[3].ActualWidth;
        if (_strip.IsVisible) _layout.CostumesHeight = _middle.RowDefinitions[2].ActualHeight;
        if (_previewSplitter.IsVisible) _layout.PreviewHeight = _side.RowDefinitions[0].ActualHeight;
        Arrange();
        ArrangementChanged?.Invoke();
    }

    private void Change(Action<DrawLayout> change)
    {
        change(_layout);
        Arrange();
        ArrangementChanged?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------ menus

    private static MenuItem Item(string text, Action act, bool on = true, string? keys = null)
    {
        var i = new MenuItem { Header = text, IsEnabled = on };
        if (keys is not null) i.InputGesture = KeyGesture.Parse(keys);
        i.Click += (_, _) => act();
        return i;
    }

    private static MenuItem Check(string text, bool on, Action act, bool radio = false)
    {
        var i = new MenuItem { Header = text, ToggleType = radio ? MenuItemToggleType.Radio : MenuItemToggleType.CheckBox, IsChecked = on };
        i.Click += (_, _) => act();
        return i;
    }

    private MenuFlyout NewMenu() => new()
    {
        Items =
        {
            Item("Shapes (256 x 256)", () => Create(false)),
            Item("Pixel Art (32 x 32)", () => Create(true)),
            Item("Pixel Art (64 x 64)", () => Create(true, 64)),
            Item("Paint with Brushes (512 x 512)", () => Create(new Drawing { Name = "Painting", Width = 512, Height = 512, Costumes = { Costume.Empty(CostumeKind.Bitmap, "costume1", 512, 512) } })),
            new Separator(),
            Item("From a Picture…", () => _ = ImportAsync(true)),
            Item("From a Sprite Sheet…", () => _ = ImportSheetAsync()),
        },
    };

    private MenuFlyout DrawingMenu()
    {
        var d = Editor.Drawing!;
        MenuItem Origin(string text, float x, float y) => Check(text, d.Origin == new Vector2(x, y), () => Editor.EditDrawing("Middle point", o => o.Origin = new(x, y)), radio: true);
        return new MenuFlyout
        {
            Items =
            {
                Item("Rename…", () => _ = RenameAsync()),
                Item("Duplicate", () => { if (_store.Duplicate(d.Id) is { } c) Open(c.Id); }),
                new Separator(),
                Item("Canvas Size…", () => _ = ResizeAsync()),
                Item("Cut Canvas to the Selection", CropToSelection, Editor.HasSelection),
                Item("Cut Away Empty Edges", Trim),
                Check("Hard Pixels (for pixel art)", d.Crisp, () => Editor.EditDrawing("Hard pixels", o => o.Crisp = !o.Crisp)),
                new MenuItem { Header = "Middle Point (turns around it)", ItemsSource = new[] { Origin("Center", 0.5f, 0.5f), Origin("Bottom (feet)", 0.5f, 1), Origin("Top", 0.5f, 0), Origin("Left", 0, 0.5f), Origin("Right", 1, 0.5f) } },
                new Separator(),
                Item("Delete…", () => _ = DeleteAsync()),
            },
        };
    }

    private MenuFlyout ViewMenu()
    {
        var l = _layout;
        return new MenuFlyout
        {
            Items =
            {
                Item("Zoom to the Selection", Canvas.FitSelection, Editor.HasSelection),
                Item("Real Size (100%)", () => Canvas.ZoomTo(1), Editor.Drawing is not null, "Ctrl+D1"),
                Check("Grid", l.Grid, () => Change(o => o.Grid = !o.Grid)),
                new MenuItem { Header = "Grid Size", ItemsSource = new[] { 4, 8, 16, 32, 64 }.Select(s => Check($"{s} pixels", l.GridSize == s, () => Change(o => (o.GridSize, o.Grid) = (s, true)), radio: true)).ToList() },
                Check("Lines Between Pixels When Close", l.PixelLines, () => Change(o => o.PixelLines = !o.PixelLines)),
                Check("Show Costumes Before and After (onion skin)", l.Neighbours, () => Change(o => o.Neighbours = !o.Neighbours)),
                new Separator(),
                Check("Tools", l.ShowTools, () => Change(o => o.ShowTools = !o.ShowTools)),
                Check("Live Preview", l.ShowPreview, () => Change(o => o.ShowPreview = !o.ShowPreview)),
                Check("Properties, Colors and Layers", l.ShowSettings, () => Change(o => o.ShowSettings = !o.ShowSettings)),
                Check("Costumes", l.ShowCostumes, () => Change(o => o.ShowCostumes = !o.ShowCostumes)),
                Item("Reset Panels", () => Change(o => o.Reset())),
            },
        };
    }

    // ------------------------------------------------------------------------------------------------ drawings

    public void Open(string? id)
    {
        Canvas.HoldSpace(false);
        Editor.Open(id);
        Fill();
        Canvas.Fit();
        StateChanged?.Invoke();
    }

    /// <summary>Called when another project was opened, or when files changed.</summary>
    public void Reload()
    {
        _pictures.Clear();
        Open(_store.Get(Editor.Id)?.Id ?? _store.All.Select(e => e.Id).FirstOrDefault(i => _store.Get(i) is not null));
    }

    private void Create(bool pixels, int size = 32) => Create(new Drawing
    {
        Name = pixels ? "Pixel Art" : "Drawing", Width = pixels ? size : 256, Height = pixels ? size : 256, Crisp = pixels,
        Costumes = { Costume.Empty(pixels ? CostumeKind.Bitmap : CostumeKind.Vector, "costume1", pixels ? size : 256, pixels ? size : 256) },
    });

    private void Create(Drawing d)
    {
        if (_store.Add(d) is not { } made) { Say("Open a project first."); return; }
        Open(made.Id);
        Canvas.Focus();
    }

    /// <summary>Tells the page which scene object "Use on" would change, or null when not exactly one is selected.</summary>
    public void SetTarget(string? objectName)
    {
        _use.IsEnabled = objectName is not null && Editor.Drawing is not null;
        _use.Content = new TextBlock { Text = objectName is null ? "Use on Object" : $"Use on {objectName}", TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetName(_use, "Use on Object");
        ToolTip.SetTip(_use, objectName is null ? "Select one object in the scene first" : $"'{objectName}' shows this costume");
    }

    private void Fill()
    {
        _filling = true;
        _picker.Items.Clear();
        foreach (var e in _store.All)
        {
            var item = new ComboBoxItem { Content = e.Name + (_store.IsChanged(e.Id) ? " *" : ""), Tag = e.Id };
            _picker.Items.Add(item);
            if (e.Id == Editor.Id) _picker.SelectedItem = item;
        }
        _filling = false;
        bool any = Editor.Drawing is not null;
        _hint.IsVisible = !any;
        foreach (var c in _needDrawing) c.IsEnabled = any;
        _strip.IsEnabled = _side.IsEnabled = any;
        if (!any && _store.All.Count > 0 && _store.Project is not null && Editor.Id is not null) Dispatcher.UIThread.Post(Reload); // the open one was deleted
    }

    private async Task RenameAsync()
    {
        if (Editor.Drawing is { } d && await Ask("Rename drawing", d.Name) is { } name && name.Trim().Length > 0 && name.Trim() != d.Name)
            Editor.EditDrawing("Rename drawing", o => o.Name = name.Trim());
    }

    private async Task DeleteAsync()
    {
        if (Editor.Drawing is not { } d || AskDelete is null || !await AskDelete(d)) return;
        if (_store.Delete(d.Id)) Reload();
    }

    // ------------------------------------------------------------------------------------------------ canvas

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    private async Task ResizeAsync()
    {
        if (Editor.Drawing is not { } d || Owner is not { } owner) return;
        var size = await DrawingDialogs.Numbers(owner, "Canvas size", "All costumes get this size. The pictures stay as large as they are, in the middle; what doesn't fit any more is cut off.", "Change Size",
            ("Width", d.Width, 1, Drawing.MaxSize), ("Height", d.Height, 1, Drawing.MaxSize));
        if (size is not null) Resize(size[0], size[1], (size[0] - d.Width) / 2, (size[1] - d.Height) / 2);
    }

    /// <summary>Changes the canvas of all costumes, unless they wouldn't fit in one picture.</summary>
    public void Resize(int width, int height, int dx, int dy)
    {
        if (Editor.Drawing is not { } d || (width, height, dx, dy) == (d.Width, d.Height, 0, 0)) return;
        if (SheetLayout.For(d.Costumes.Count, width, height) is null) { Say($"{d.Costumes.Count} costumes of that size don't fit in one picture. Use a smaller size or fewer costumes."); return; }
        Editor.SelectNone();
        Editor.EditDrawing("Canvas size", o => o.ResizeCanvas(width, height, dx, dy));
        Canvas.Fit();
    }

    private void CutTo(PixelBox b) => Resize(b.Width, b.Height, -b.X, -b.Y);

    public void CropToSelection()
    {
        if (Editor.Drawing is not { } d) return;
        var box = Editor.Mask?.Bounds() ?? (Editor.SelectionBounds is { } b
            ? new PixelBox((int)MathF.Floor(b.Min.X), (int)MathF.Floor(b.Min.Y), (int)(MathF.Ceiling(b.Max.X) - MathF.Floor(b.Min.X)), (int)(MathF.Ceiling(b.Max.Y) - MathF.Floor(b.Min.Y))).Inside(d.Width, d.Height) : default);
        if (box is { Width: > 0, Height: > 0 }) CutTo(box);
    }

    /// <summary>Makes the canvas as small as all costumes allow.</summary>
    public void Trim()
    {
        if (Editor.Drawing is not { } d) return;
        int l = int.MaxValue, t = int.MaxValue, r = 0, b = 0;
        foreach (var c in d.Costumes)
            if (DrawingRenderer.Render(c, d.Width, d.Height, d.Crisp).Bounds() is { } box) (l, t, r, b) = (Math.Min(l, box.X), Math.Min(t, box.Y), Math.Max(r, box.Right), Math.Max(b, box.Bottom));
        if (r == 0) Say("The drawing is still empty.");
        else if ((l, t, r, b) == (0, 0, d.Width, d.Height)) Say("There are no empty edges.");
        else CutTo(new(l, t, r - l, b - t));
    }

    // ------------------------------------------------------------------------------------------------ files

    private async Task<List<(string Name, byte[] Bytes)>> PickAsync(string title, bool several)
    {
        var made = new List<(string, byte[])>();
        if (Owner is not { } owner) return made;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = several, FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = DrawingFiles.Extensions.Select(e => "*" + e).ToList() }],
        });
        foreach (var f in files)
        {
            if (f.TryGetLocalPath() is not { } path) continue;
            try
            {
                if (new FileInfo(path).Length > 200L * 1024 * 1024) throw new IOException("the file is larger than 200 MB");
                made.Add((Path.GetFileName(path), await File.ReadAllBytesAsync(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say($"Could not read {Path.GetFileName(path)}: {ex.Message}"); }
        }
        return made;
    }

    private async Task ImportAsync(bool newDrawing) => await ImportAsync(await PickAsync("Import pictures", true), newDrawing);

    /// <summary>Adds pictures as costumes to the open drawing, or as a new drawing that is as large as the first picture.</summary>
    public async Task ImportAsync(IReadOnlyList<(string Name, byte[] Bytes)> files, bool newDrawing)
    {
        var open = newDrawing ? null : Editor.Drawing;
        (int, int)? canvas = open is null ? null : (open.Width, open.Height);
        var costumes = new List<Costume>();
        var said = new List<string>();
        foreach (var (name, bytes) in files)
            try
            {
                bool crisp = open?.Crisp == true;
                var read = await Task.Run(() => DrawingFiles.Read(name, bytes, canvas, crisp));
                canvas ??= (read.Width, read.Height);
                costumes.AddRange(read.Costumes);
                said.AddRange(read.Notes);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or System.Xml.XmlException) { said.Add($"{name}: {ex.Message}"); }
        if (costumes.Count > 0 && canvas is { } size)
        {
            if (open is not null && Editor.Id == open.Id) Editor.Insert(costumes, "Import");
            else CreateFrom(Path.GetFileNameWithoutExtension(files[0].Name), costumes, size, size.Item1 <= 64 && size.Item2 <= 64 && costumes[0].Kind == CostumeKind.Bitmap);
        }
        if (said.Count > 0) Say(string.Join(" ", said));
        foreach (var s in said) Debugging.Log.Info("drawing", s);
    }

    /// <summary>Makes a drawing from costumes, and opens it.</summary>
    public Drawing? CreateFrom(string name, IReadOnlyList<Costume> costumes, (int Width, int Height) size, bool crisp, string? texture = null)
    {
        if (costumes.Count > Drawing.MaxCostumes || SheetLayout.For(costumes.Count, size.Width, size.Height) is null) { Say("That many pictures of this size don't fit in one drawing."); return null; }
        var d = new Drawing { Name = name, Width = size.Width, Height = size.Height, Crisp = crisp };
        if (texture is not null) d.Texture = texture;
        foreach (var c in costumes) { c.Name = d.FreeCostumeName(c.Name); d.Costumes.Add(c); }
        Create(d);
        return Editor.Drawing;
    }

    private async Task ImportSheetAsync()
    {
        if (await PickAsync("Open a sprite sheet", false) is not [var (name, bytes)] || Owner is not { } owner) return;
        try
        {
            var sheet = DrawingRenderer.Decode(bytes, 1)[0];
            var n = await DrawingDialogs.Numbers(owner, "Cut the sprite sheet", $"{name} is {sheet.Width} x {sheet.Height} pixels. How many pictures are in it?", "Cut", ("Columns", 4, 1, 256), ("Rows", 1, 1, 256));
            if (n is null) return;
            int w = sheet.Width / n[0], h = sheet.Height / n[1];
            if (w < 1 || h < 1) { Say("The picture is too small for that many columns and rows."); return; }
            var stem = Path.GetFileNameWithoutExtension(name);
            var made = DrawingFiles.Place(stem, DrawingFiles.CutSheet(sheet, w, h), null, w <= 64 && h <= 64);
            CreateFrom(stem, made.Costumes, (made.Width, made.Height), w <= 64 && h <= 64);
            if (sheet.Width % n[0] != 0 || sheet.Height % n[1] != 0) Say("The picture can't be divided evenly, so a few pixels at the right or bottom were left out.");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { Say($"{name}: {ex.Message}"); }
    }

    private async Task ExportAsync()
    {
        if (Editor.Drawing is not { } d || Editor.Costume is not { } c || Owner is not { } owner) return;
        if (await DrawingDialogs.Export(owner, d, c, Editor.HasSelection) is not { } options) return;
        try
        {
            // A copy, so drawing can go on meanwhile.
            var (copy, id, selection, mask) = (d.Clone(), c.Id, Editor.Selection.ToList(), Editor.Mask);
            var files = await Task.Run(() => DrawingFiles.Write(copy, id, selection, mask, options));
            if (options.What == ExportWhat.EachCostume) await SaveInFolder(owner, files);
            else if (files is [var one]) await SaveOne(owner, one, options);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { await Dialogs.Ask(owner, "Cannot export", ex.Message, "OK"); }
    }

    private async Task SaveOne(Window owner, (string Name, byte[] Bytes) file, ExportOptions o)
    {
        var to = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export picture", SuggestedFileName = file.Name, DefaultExtension = o.Extension.TrimStart('.'), FileTypeChoices = [new FilePickerFileType(o.Format.ToString().ToUpperInvariant()) { Patterns = ["*" + o.Extension] }],
        });
        if (to?.TryGetLocalPath() is not { } path) return;
        await File.WriteAllBytesAsync(path, file.Bytes);
        Say($"Exported {path}");
    }

    private async Task SaveInFolder(Window owner, List<(string Name, byte[] Bytes)> files)
    {
        var to = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder for the pictures" });
        if (to.Count == 0 || to[0].TryGetLocalPath() is not { } folder) return;
        var there = files.Where(f => File.Exists(Path.Combine(folder, f.Name))).Select(f => f.Name).ToList();
        if (there.Count > 0 && await Dialogs.Ask(owner, "Replace files?", $"The folder already has {string.Join(", ", there.Take(6))}{(there.Count > 6 ? " and others" : "")}.", "Replace", "Cancel") != "Replace") return;
        foreach (var (name, bytes) in files) await File.WriteAllBytesAsync(Path.Combine(folder, name), bytes);
        Say($"Exported {files.Count} pictures to {folder}");
    }

    // ------------------------------------------------------------------------------------------------ keys

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || Editor.Drawing is null || e.Source is TextBox) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (!ctrl && e.Source is Slider or ComboBox or ComboBoxItem) return; // these use letters and arrows themselves
        if (Canvas.IsBusy) return;
        e.Handled = ctrl ? Command(e.Key, shift) : !e.KeyModifiers.HasFlag(KeyModifiers.Alt) && Plain(e.Key, shift, e.KeyModifiers);
    }

    private static bool Do(Action act) { act(); return true; }

    private bool Command(Key key, bool shift) => (key, shift) switch
    {
        (Key.C, false) => Do(Editor.Copy),
        (Key.X, false) => Do(Editor.Cut),
        (Key.V, false) => Do(Editor.Paste),
        (Key.D, false) => Do(Editor.Duplicate),
        (Key.A, false) => Do(Editor.SelectAll),
        (Key.G, false) => Do(Editor.Group),
        (Key.G, true) => Do(Editor.Ungroup),
        (Key.OemCloseBrackets, _) => Do(() => Editor.Order(true, shift)),
        (Key.OemOpenBrackets, _) => Do(() => Editor.Order(false, shift)),
        (Key.OemPlus or Key.Add, _) => Do(() => Canvas.ZoomBy(1.25)),
        (Key.OemMinus or Key.Subtract, _) => Do(() => Canvas.ZoomBy(1 / 1.25)),
        (Key.D0 or Key.NumPad0, false) => Do(Canvas.Fit),
        (Key.D1 or Key.NumPad1, false) => Do(() => Canvas.ZoomTo(1)),
        _ => false,
    };

    private bool Plain(Key key, bool shift, KeyModifiers keys)
    {
        if (Editor.Tool.KeyDown(key, keys)) { Canvas.InvalidateVisual(); return true; }
        float step = shift ? 10 : 1;
        switch (key)
        {
            case Key.Space: Canvas.Focus(); Canvas.HoldSpace(true); return true;
            case Key.Delete or Key.Back: Editor.Delete(); return true;
            case Key.Escape: Editor.SelectNone(); return true;
            case Key.Left: return Editor.Nudge(new(-step, 0));
            case Key.Right: return Editor.Nudge(new(step, 0));
            case Key.Up: return Editor.Nudge(new(0, -step));
            case Key.Down: return Editor.Nudge(new(0, step));
            case Key.X: Editor.SwapColors(); return true;
            case Key.OemOpenBrackets: Size(-1); return true;
            case Key.OemCloseBrackets: Size(1); return true;
        }
        // The same key can mean one tool for shapes and another for pixels.
        if (shift || Editor.Tools.FirstOrDefault(t => t.Key == key && t.Fits(Editor.Kind)) is not { } tool) return false;
        Editor.Tool = tool;
        return true;
    }

    private void Size(int by) => Editor.Set(o =>
    {
        static float Next(float v, int by, float most) => Math.Clamp(MathF.Round(by > 0 ? Math.Max(v + 1, v * 1.2f) : Math.Min(v - 1, v / 1.2f)), 1, most);
        if (Editor.Tool is Tools.PixelEraserTool or Tools.ShapeEraserTool) o.EraserSize = (int)Next(o.EraserSize, by, 400);
        else if (Editor.Tool is Tools.PixelPencilTool) o.PencilSize = (int)Next(o.PencilSize, by, 64);
        else o.BrushSize = Next(o.BrushSize, by, 400);
    });
}
