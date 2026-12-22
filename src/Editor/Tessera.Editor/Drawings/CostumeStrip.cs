using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings;

/// <summary>The costumes of the drawing in a row, with small live pictures. Click to open one, drag to change the order.</summary>
public sealed class CostumeStrip : UserControl
{
    private const int Size = 64;
    private sealed class Card
    {
        public required Border Root;
        public required Image Image;
        public required TextBlock Name;
        public long Version;
    }

    private readonly DrawingEditor _e;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 6) };
    private readonly Dictionary<string, Card> _cards = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly ScrollViewer _scroll;
    private readonly Button _delete, _animate;
    private string _order = "";
    private string? _dragged;
    private Point _from;
    private bool _dragging;

    public Func<string, Task<string?>>? AskName { get; set; }
    public event Action? ImportRequested;
    public event Action? ExportRequested;
    /// <summary>The costumes shall become an animation.</summary>
    public event Action? AnimateRequested;

    public CostumeStrip(DrawingEditor editor)
    {
        _e = editor;
        _later.Tick += (_, _) => { _later.Stop(); Pictures(int.MaxValue); };
        _delete = Ui.Tool(Icons.Delete, "Delete costume", editor.DeleteCostume);
        _animate = Ui.Text("Animate", "Play these costumes one after another as an animation", () => AnimateRequested?.Invoke());
        var title = new TextBlock { Text = "COSTUMES", Classes = { "panelTitle" }, Margin = new Thickness(2, 6, 10, 4) };
        var rename = Ui.Text("Rename", "Give this costume another name", () => _ = RenameAsync());
        SizeChanged += (_, e) => title.IsVisible = rename.IsVisible = e.NewSize.Width > 600; // small windows have no room; Rename is also in the menu of the costume
        var buttons = new WrapPanel
        {
            Margin = new Thickness(8, 4),
            Children =
            {
                title,
                Ui.Text("+ Shapes", "Add an empty costume made of shapes that stay sharp and can always be changed (vector)", () => editor.AddCostume(CostumeKind.Vector)),
                Ui.Text("+ Pixels", "Add an empty costume to paint on (bitmap)", () => editor.AddCostume(CostumeKind.Bitmap)),
                Ui.Text("Import…", "Add pictures from your computer as costumes: PNG, JPEG, WebP, GIF or SVG", () => ImportRequested?.Invoke()),
                Ui.Text("Export…", "Save this costume or all of them as a picture file", () => ExportRequested?.Invoke()),
                _animate,
                Ui.Tool(Icons.Copy, "Duplicate costume", editor.DuplicateCostume),
                rename,
                _delete,
            },
        };
        foreach (var b in buttons.Children.OfType<Button>()) b.Margin = new Thickness(0, 0, 4, 2);
        _scroll = new ScrollViewer { Content = _row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AllowAutoHide = false };
        DockPanel.SetDock(buttons, Dock.Top);
        Content = new DockPanel { Children = { buttons, _scroll } };
        editor.StateChanged += Show;
        editor.Changed += Show;
        Show();
    }

    private async Task RenameAsync()
    {
        if (_e.Costume is { } c && AskName is not null && await AskName(c.Name) is { } name) _e.RenameCostume(c.Id, name);
    }

    private void Show()
    {
        IsEnabled = _e.Drawing is not null;
        if (_e.Drawing is not { } d) { _row.Children.Clear(); _cards.Clear(); _order = ""; return; }
        _delete.IsEnabled = _animate.IsEnabled = d.Costumes.Count > 1;
        var order = d.Id + string.Join(",", d.Costumes.Select(c => c.Id));
        if (order != _order)
        {
            _order = order;
            foreach (var gone in _cards.Keys.Except(d.Costumes.Select(c => c.Id)).ToList()) _cards.Remove(gone);
            _row.Children.Clear();
            foreach (var c in d.Costumes)
            {
                if (!_cards.TryGetValue(c.Id, out var card)) _cards[c.Id] = card = Make(c);
                _row.Children.Add(card.Root);
            }
        }
        foreach (var c in d.Costumes)
        {
            var card = _cards[c.Id];
            bool now = c.Id == _e.CostumeId;
            card.Root.BorderBrush = now ? Tokens.Accent : Tokens.Border;
            card.Root.BorderThickness = new Thickness(now ? 2 : 1);
            card.Root.Padding = new Thickness(now ? 3 : 4);
            card.Name.Text = c.Name;
            AutomationProperties.SetName(card.Root, $"Costume {c.Name}{(now ? " (open)" : "")}");
        }
        // The first few at once, the rest and all changes while drawing a moment later, so drawing stays quick.
        if (_cards.Values.Any(c => c.Version == 0)) Pictures(8);
        if (!_later.IsEnabled) _later.Start();
    }

    private void Pictures(int most)
    {
        if (_e.Drawing is not { } d) return;
        foreach (var c in d.Costumes)
        {
            if (!_cards.TryGetValue(c.Id, out var card)) continue;
            long version = _e.Store.VersionOf(d.Id, c.Id);
            if (card.Version == version) continue;
            if (most-- <= 0) return;
            card.Version = version;
            card.Image.Source = CostumePictures.Thumbnail(c, d.Width, d.Height, d.Crisp, Size);
        }
    }

    private Card Make(Costume c)
    {
        var id = c.Id;
        var image = new Image { Width = Size, Height = Size, Stretch = Stretch.Uniform };
        if (_e.Drawing!.Crisp) RenderOptions.SetBitmapInterpolationMode(image, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        var name = new TextBlock { FontSize = 11, MaxWidth = 76, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var root = new Border
        {
            Background = Tokens.Elevated, CornerRadius = new CornerRadius(3), Width = 84, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Spacing = 1, Children = { image, name, new TextBlock { Text = c.Kind == CostumeKind.Vector ? "shapes" : "pixels", FontSize = 10, Foreground = Tokens.Muted, HorizontalAlignment = HorizontalAlignment.Center } } },
        };
        ToolTip.SetTip(root, "Click to open, drag to move, right-click for more");
        root.PointerPressed += (_, e) =>
        {
            _e.SelectCostume(id);
            if (e.GetCurrentPoint(root).Properties.IsRightButtonPressed) { Menu(root); return; }
            if (e.ClickCount == 2) { _ = RenameAsync(); return; }
            (_dragged, _from, _dragging) = (id, e.GetPosition(_row), false);
        };
        root.PointerMoved += (_, e) =>
        {
            if (_dragged != id || !e.GetCurrentPoint(root).Properties.IsLeftButtonPressed) return;
            if (!_dragging && Math.Abs(e.GetPosition(_row).X - _from.X) > 8) { _dragging = true; root.Opacity = 0.6; }
        };
        root.PointerReleased += (_, e) =>
        {
            root.Opacity = 1;
            if (_dragging && _dragged == id && _e.Drawing is { } d)
            {
                double x = e.GetPosition(_row).X;
                int at = d.Costumes.FindIndex(o => o.Id == id);
                int before = _row.Children.Where((o, i) => i != at && o.Bounds.Center.X < x).Count();
                _e.MoveCostume(id, before);
            }
            (_dragged, _dragging) = (null, false);
        };
        root.PointerCaptureLost += (_, _) => { root.Opacity = 1; _dragging = false; };
        return new Card { Root = root, Image = image, Name = name };
    }

    private void Menu(Control at)
    {
        MenuItem Item(string text, Action act, bool on = true) { var i = new MenuItem { Header = text, IsEnabled = on }; i.Click += (_, _) => act(); return i; }
        bool shapes = _e.Kind == CostumeKind.Vector;
        int index = _e.CostumeIndex, count = _e.Drawing!.Costumes.Count;
        var copy = shapes
            ? new MenuItem { Header = "Copy as Pixels", ItemsSource = new[] { Item("See-through background", () => _e.ToPixels(default)), Item("White background", () => _e.ToPixels(Rgba.White)) } }
            : new MenuItem { Header = "Copy as Shapes", ItemsSource = new[] { Item("Smooth edges", () => Trace(true)), Item("Square pixels", () => Trace(false)) } };
        new MenuFlyout
        {
            Items =
            {
                Item("Rename…", () => _ = RenameAsync()), Item("Duplicate", _e.DuplicateCostume), copy, new Separator(),
                Item("Move Left", () => _e.MoveCostume(_e.CostumeId!, index - 1), index > 0), Item("Move Right", () => _e.MoveCostume(_e.CostumeId!, index + 1), index < count - 1), new Separator(),
                Item("Export…", () => ExportRequested?.Invoke()), Item("Delete", _e.DeleteCostume, count > 1),
            },
        }.ShowAt(at);
    }

    private void Trace(bool smooth)
    {
        int before = _e.Drawing!.Costumes.Count;
        _e.ToShapes(12, smooth);
        if (_e.Drawing!.Costumes.Count > before) _e.Say("Traced into a new costume. Colors and edges are simplified, so it may need some cleaning up. The original is still there.");
    }
}
