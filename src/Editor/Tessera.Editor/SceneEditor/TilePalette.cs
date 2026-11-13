using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tessera.AssetManagement;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.Tilemaps;
using AvColor = Avalonia.Media.Color;
using AvPixelRect = Avalonia.PixelRect;

namespace Tessera.Editor.SceneEditor;

/// <summary>
/// Tile palette shown over the scene view while a <see cref="Tilemap"/> object is selected. It lists the frames of the
/// tilemap's tileset (a texture sliced in the Assets tab); clicking a tile selects it and switches the viewport to paint
/// mode. The palette only chooses what to paint: the edits themselves are made by <see cref="SceneViewport"/> through
/// <see cref="EditorSession.Execute"/>, so they are undoable.
/// </summary>
public sealed class TilePalette : UserControl
{
    /// <summary>Most tile buttons built for one tileset (larger sheets show the first ones and say so).</summary>
    public const int MaxTiles = 2048;

    private const double TileSize = 32;

    private readonly WrapPanel _tiles = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _info = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, Margin = new Thickness(0, 4, 0, 4) };
    private readonly ToggleButton _paint = new() { Content = "Paint", FontSize = 12, Padding = new Thickness(8, 2) };
    private readonly ToggleButton _erase = new() { Content = "Eraser", FontSize = 12, Padding = new Thickness(8, 2) };
    private readonly List<Border> _tileBorders = [];
    private EditorSession? _session;
    private SceneViewport? _viewport;
    private Bitmap? _bitmap;
    private string? _builtKey;
    private bool _syncing;

    private static readonly IBrush PanelBrush = new SolidColorBrush(AvColor.Parse("#F01C1F26"));
    private static readonly IBrush BorderLine = new SolidColorBrush(AvColor.Parse("#2C313C"));
    private static readonly IBrush SelectedBrush = new SolidColorBrush(AvColor.Parse("#4FA3F7"));
    private static readonly IBrush TileBack = new SolidColorBrush(AvColor.Parse("#121419"));

    public TilePalette()
    {
        IsVisible = false;
        ToolTip.SetTip(_paint, "Paint mode: left-drag paints the selected tile, right-drag erases. Turn off to select and move objects again (Esc).");
        ToolTip.SetTip(_erase, "Eraser: the left button erases too.");
        _paint.IsCheckedChanged += (_, _) => { if (!_syncing && _viewport is not null) _viewport.PaintMode = _paint.IsChecked == true; };
        _erase.IsCheckedChanged += (_, _) =>
        {
            if (_syncing || _viewport is null) return;
            _viewport.Eraser = _erase.IsChecked == true;
            if (_viewport.Eraser) _viewport.PaintMode = true;
        };

        var title = new TextBlock { Text = "TILE PALETTE", FontSize = 11, FontWeight = FontWeight.SemiBold, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Children = { _paint, _erase } };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(title);
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);

        var scroll = new ScrollViewer { Content = _tiles, MaxHeight = 260, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var stack = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_info, Dock.Top);
        stack.Children.Add(header);
        stack.Children.Add(_info);
        stack.Children.Add(scroll);

        Content = new Border
        {
            Background = PanelBrush, BorderBrush = BorderLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8), Width = 250, Child = stack,
        };
    }

    /// <summary>Connects the palette to a session (or none) and to the viewport it controls.</summary>
    public void Attach(EditorSession? session, SceneViewport viewport)
    {
        if (_session is not null)
        {
            _session.SelectionChanged -= OnSelectionChanged;
            _session.ObjectChanged -= OnObjectChanged;
            _session.SceneStructureChanged -= Refresh;
        }
        if (_viewport is not null) _viewport.PaintStateChanged -= SyncState;
        _session = session;
        _viewport = viewport;
        viewport.PaintStateChanged += SyncState;
        viewport.PaintMode = false;
        if (session is not null)
        {
            session.SelectionChanged += OnSelectionChanged;
            session.ObjectChanged += OnObjectChanged;
            session.SceneStructureChanged += Refresh;
        }
        Reload();
    }

    private void OnSelectionChanged(GameObject? _) => Refresh();

    private void OnObjectChanged(GameObject? _, ChangeSource source)
    {
        if (source != ChangeSource.TilePaint) Refresh(); // painting never changes the tileset
    }

    /// <summary>Forgets the cached tileset image and rebuilds (call after textures or their import settings changed).</summary>
    public void Reload()
    {
        _builtKey = null;
        Refresh();
    }

    /// <summary>Shows/hides the palette for the current selection and rebuilds the tile buttons when the tileset changed.</summary>
    public void Refresh()
    {
        var map = _viewport?.SelectedTilemap;
        IsVisible = map is not null && _session is not null;
        if (map is null || _session is null || _viewport is null) return;

        var entry = map.Tileset.IsEmpty ? null : _session.Project.Assets.Get(map.Tileset.Id);
        var meta = entry?.Meta;
        var key = entry is null
            ? $"none|{map.Tileset.Id}|{map.Color.ToHex()}"
            : $"{entry.FullPath}|{meta!.Filter}|{meta.SliceWidth}|{meta.SliceHeight}|{meta.SliceMargin}|{meta.SliceSpacing}";
        if (key != _builtKey)
        {
            _builtKey = key;
            Rebuild(map, entry);
        }
        SyncState();
    }

    private void Rebuild(Tilemap map, AssetEntry? entry)
    {
        _tiles.Children.Clear();
        _tileBorders.Clear();
        var old = _bitmap;
        _bitmap = null;
        // Dispose the previous image only after the controls that showed it are gone from the visual tree.
        if (old is not null) Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);

        if (entry is null)
        {
            _info.Text = map.Tileset.IsEmpty
                ? "No tileset: tiles are drawn as solid squares in the tilemap's color. Set the Tilemap's tileset to a sliced texture to get a palette."
                : $"The tileset asset '{map.Tileset.Id}' is missing. Pick another texture in the inspector.";
            var c = map.Color;
            AddTile(0, new Border { Background = new SolidColorBrush(AvColor.FromArgb(c.A8, c.R8, c.G8, c.B8)) }, "Tile 0 (solid square)");
            return;
        }

        try { _bitmap = new Bitmap(entry.FullPath); }
        catch (Exception ex)
        {
            _info.Text = $"Cannot load {entry.RelativePath}: {ex.Message}";
            return;
        }
        int w = _bitmap.PixelSize.Width, h = _bitmap.PixelSize.Height;
        var meta = entry.Meta;
        if (!meta.IsSpriteSheet)
        {
            _info.Text = $"{entry.FileName} is not sliced, so it is one tile ({w} x {h} px). Select it in the Assets tab and set the slice width/height to split it into tiles.";
            AddTile(0, MakeImage(new AvPixelRect(0, 0, w, h), meta.Filter), "Tile 0 (whole image)");
            return;
        }
        var (cols, rows) = SpriteSheet.GridSize(meta, w, h);
        int count = cols * rows;
        if (count <= 0)
        {
            _info.Text = $"{entry.FileName} ({w} x {h} px) is smaller than one {meta.SliceWidth} x {meta.SliceHeight} px slice, so it has no tiles. Fix the slice settings in the Assets tab.";
            return;
        }
        int shown = Math.Min(count, MaxTiles);
        for (int i = 0; i < shown; i++)
        {
            var r = SpriteSheet.GetFrameRect(meta, w, h, i);
            AddTile(i, MakeImage(new AvPixelRect(r.X, r.Y, r.Width, r.Height), meta.Filter), $"Tile {i}  (column {i % cols}, row {i / cols})");
        }
        _info.Text = $"{entry.FileName}: {count} tiles ({cols} x {rows}, {meta.SliceWidth} x {meta.SliceHeight} px)"
                     + (shown < count ? $". Showing the first {shown}." : ". Click a tile, then drag in the scene.");
    }

    private Control MakeImage(AvPixelRect source, TextureFilter filter)
    {
        var image = new Image { Source = new CroppedBitmap(_bitmap!, source), Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(image, filter == TextureFilter.Point ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
        return image;
    }

    private void AddTile(int index, Control content, string tip)
    {
        var border = new Border
        {
            Width = TileSize + 4, Height = TileSize + 4, Margin = new Thickness(1), Padding = new Thickness(1),
            BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Background = TileBack, Child = content, Tag = index,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(border, tip);
        border.PointerPressed += (_, e) =>
        {
            if (_viewport is null) return;
            _viewport.Eraser = false;
            _viewport.PaintTile = index;
            _viewport.PaintMode = true; // choosing a tile means "paint with it"
            e.Handled = true;
        };
        _tileBorders.Add(border);
        _tiles.Children.Add(border);
    }

    /// <summary>Mirrors the viewport's paint state in the toggles and the tile highlight.</summary>
    private void SyncState()
    {
        if (_viewport is null) return;
        _syncing = true;
        try
        {
            _paint.IsChecked = _viewport.PaintMode;
            _erase.IsChecked = _viewport.Eraser;
        }
        finally { _syncing = false; }
        foreach (var b in _tileBorders)
            b.BorderBrush = _viewport.PaintMode && !_viewport.Eraser && b.Tag is int i && i == _viewport.PaintTile ? SelectedBrush : Brushes.Transparent;
    }
}
