using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tessera.AssetManagement;
using Tessera.Editor.Effects;
using Tessera.Rendering2D;

namespace Tessera.Editor.Animations;

/// <summary>Loads the pictures the animation views draw, each one once.</summary>
public sealed class SheetPictures
{
    private readonly Dictionary<string, Bitmap?> _loaded = new(StringComparer.OrdinalIgnoreCase);

    public Bitmap? Get(AssetEntry? picture)
    {
        if (picture is null) return null;
        if (_loaded.TryGetValue(picture.FullPath, out var bitmap)) return bitmap;
        try { bitmap = new Bitmap(picture.FullPath); }
        catch (Exception) { bitmap = null; } // missing or not a picture: the views say so
        return _loaded[picture.FullPath] = bitmap;
    }

    /// <summary>Forgets the pictures, because their files may have changed.</summary>
    public void Clear()
    {
        var old = _loaded.Values.OfType<Bitmap>().ToList();
        _loaded.Clear();
        if (old.Count > 0) Dispatcher.UIThread.Post(() => { foreach (var b in old) b.Dispose(); }, DispatcherPriority.Background); // after the next drawing
    }

    /// <summary>Draws one cell of a cut picture as large as fits into <paramref name="to"/>. Returns false when there is no such cell.</summary>
    public static bool DrawCell(DrawingContext ctx, Bitmap? bitmap, AssetMeta? meta, int cell, Rect to, double opacity = 1)
    {
        if (bitmap is null || meta is null || cell < 0 || cell >= SpriteSheet.FrameCount(meta, bitmap.PixelSize.Width, bitmap.PixelSize.Height)) return false;
        var r = SpriteSheet.GetFrameRect(meta, bitmap.PixelSize.Width, bitmap.PixelSize.Height, cell);
        double scale = Math.Min(to.Width / r.Width, to.Height / r.Height);
        var size = new Size(r.Width * scale, r.Height * scale);
        // Pictures are drawn by their pixels, whatever resolution their file names.
        var unit = new Size(bitmap.Size.Width / bitmap.PixelSize.Width, bitmap.Size.Height / bitmap.PixelSize.Height);
        using (Smoothing(ctx, meta))
        using (ctx.PushOpacity(opacity))
            ctx.DrawImage(bitmap, new Rect(r.X * unit.Width, r.Y * unit.Height, r.Width * unit.Width, r.Height * unit.Height), to.CenterRect(new Rect(size)));
        return true;
    }

    public static DrawingContext.PushedState Smoothing(DrawingContext ctx, AssetMeta? meta) => ctx.PushRenderOptions(new RenderOptions
    {
        BitmapInterpolationMode = meta?.Filter == TextureFilter.Point ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality,
    });

    internal static FormattedText Label(string text, double size, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);
}

/// <summary>
/// The whole picture with the lines where it is cut. Click a frame, or drag over several, to add them to the animation. The
/// wheel zooms and the right mouse button moves the view. With the keyboard: arrows choose a frame, Enter adds it.
/// </summary>
public sealed class SheetCanvas : Control, IOwnsKeys
{
    private static readonly IPen Dark = new Pen(Tokens.Tint("#000000", 0.7), 3), Light = new Pen(Tokens.Tint("#FFFFFF", 0.75), 1), Strong = new Pen(Tokens.Accent, 3);
    private static readonly IBrush Picked = Tokens.Tint("#FFFFFF", 0.35), Badge = Tokens.Tint("#000000", 0.75);

    private Bitmap? _bitmap;
    private AssetMeta? _cut;
    private IReadOnlyList<int> _used = [];
    private double _zoom = 1;
    private Vector _pan;
    private int _hover = -1, _from = -1;
    private bool _panning, _keys;
    private Point _last;

    /// <summary>The user chose these cells, in reading order.</summary>
    public event Action<IReadOnlyList<int>>? CellsChosen;

    public SheetCanvas()
    {
        ClipToBounds = Focusable = true;
        AutomationProperties.SetName(this, "Frames of the picture");
    }

    /// <summary>Shows a picture cut as <paramref name="cut"/> says. <paramref name="used"/> are the cells of the animation in their order.</summary>
    public void Show(Bitmap? bitmap, AssetMeta? cut, IReadOnlyList<int> used)
    {
        if (bitmap != _bitmap) (_zoom, _pan) = (1, default);
        (_bitmap, _cut, _used) = (bitmap, cut, used);
        if (_hover >= Count) _hover = -1;
        InvalidateVisual();
    }

    private int PictureWidth => _bitmap?.PixelSize.Width ?? 0;
    private int PictureHeight => _bitmap?.PixelSize.Height ?? 0;
    private (int Columns, int Rows) Grid => _cut is { IsSpriteSheet: true } m && _bitmap is not null ? SpriteSheet.GridSize(m, PictureWidth, PictureHeight) : (0, 0);
    public int Count => Grid.Columns * Grid.Rows;

    private Rect PictureRect
    {
        get
        {
            double fit = Math.Min((Bounds.Width - 16) / Math.Max(1, PictureWidth), (Bounds.Height - 16) / Math.Max(1, PictureHeight));
            if (fit > 1) fit = Math.Floor(fit); // whole steps keep the pixels of small pictures even
            var size = new Size(PictureWidth, PictureHeight) * Math.Max(0.01, fit * _zoom);
            return new Rect(new Point((Bounds.Width - size.Width) / 2, (Bounds.Height - size.Height) / 2) + _pan, size);
        }
    }

    /// <summary>Where a cell is in this control.</summary>
    public Rect RectOf(int cell)
    {
        var r = SpriteSheet.GetFrameRect(_cut!, PictureWidth, PictureHeight, cell);
        var p = PictureRect;
        double s = p.Width / PictureWidth;
        return new Rect(p.X + r.X * s, p.Y + r.Y * s, r.Width * s, r.Height * s);
    }

    private int CellAt(Point point)
    {
        var (columns, rows) = Grid;
        if (columns * rows == 0) return -1;
        var picture = PictureRect;
        var pixel = (point - picture.TopLeft) * (PictureWidth / picture.Width);
        int x = (int)Math.Floor((pixel.X - _cut!.SliceMargin) / (_cut.SliceWidth + _cut.SliceSpacing)), y = (int)Math.Floor((pixel.Y - _cut.SliceMargin) / (_cut.SliceHeight + _cut.SliceSpacing));
        return x >= 0 && y >= 0 && x < columns && y < rows && RectOf(y * columns + x).Contains(point) ? y * columns + x : -1;
    }

    // Dragging from one cell to another picks the rectangle between them, row by row.
    private List<int> Range(int a, int b)
    {
        int columns = Grid.Columns;
        if (a < 0 || b < 0 || columns == 0) return [];
        var cells = new List<int>();
        for (int y = Math.Min(a / columns, b / columns); y <= Math.Max(a / columns, b / columns); y++)
            for (int x = Math.Min(a % columns, b % columns); x <= Math.Max(a % columns, b % columns); x++) cells.Add(y * columns + x);
        return cells;
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Tokens.BackgroundAlt, new Rect(Bounds.Size));
        if (_bitmap is null) return;
        var picture = PictureRect;
        using (SheetPictures.Smoothing(ctx, _cut)) ctx.DrawImage(_bitmap, picture);
        ctx.DrawRectangle(null, new Pen(Tokens.Border, 1), picture.Inflate(0.5));
        int count = Count;
        if (count == 0) return;
        var first = RectOf(0);
        if (Math.Min(first.Width, first.Height) >= 4 && count <= 20_000) // lines closer together would hide the picture
        {
            foreach (var pen in new[] { Dark, Light })
                for (int i = 0; i < count; i++) ctx.DrawRectangle(null, pen, RectOf(i));
        }
        if (Math.Min(first.Width, first.Height) >= 18)
        {
            foreach (var group in _used.Select((cell, i) => (cell, i)).Where(u => u.cell >= 0 && u.cell < count).GroupBy(u => u.cell))
            {
                var numbers = string.Join(",", group.Take(3).Select(u => u.i + 1)) + (group.Count() > 3 ? "…" : "");
                var text = SheetPictures.Label(numbers, 11, Tokens.Text);
                var at = RectOf(group.Key).TopLeft + new Vector(2, 2);
                ctx.FillRectangle(Badge, new Rect(at, new Size(text.Width + 6, text.Height + 2)));
                ctx.DrawText(text, at + new Vector(3, 1));
            }
        }
        foreach (var i in _from >= 0 ? Range(_from, _hover) : _hover >= 0 ? [_hover] : [])
        {
            if (_from >= 0) ctx.FillRectangle(Picked, RectOf(i));
            ctx.DrawRectangle(null, Strong, RectOf(i));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        _last = e.GetPosition(this);
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsLeftButtonPressed) _from = _hover = CellAt(_last);
        else if (buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed) _panning = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_panning) { _pan += at - _last; _last = at; }
        else if (CellAt(at) is var cell && (cell >= 0 || _from < 0)) (_hover, _keys) = (cell, false); // while dragging, the last frame stays
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var cells = Range(_from, _hover);
        _from = -1;
        _panning = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
        if (cells.Count > 0) CellsChosen?.Invoke(cells);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        (_from, _panning) = (-1, false);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_from >= 0 || _keys) return;
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var before = PictureRect;
        var at = e.GetPosition(this);
        _zoom = Math.Clamp(_zoom * Math.Pow(1.2, e.Delta.Y), 0.25, 40);
        var after = PictureRect;
        // The point under the mouse stays where it is.
        _pan += new Vector(at.X - after.X - (at.X - before.X) / before.Width * after.Width, at.Y - after.Y - (at.Y - before.Y) / before.Height * after.Height);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var (columns, rows) = Grid;
        if (columns * rows == 0 || e.KeyModifiers != KeyModifiers.None) return;
        int step = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -columns, Key.Down => columns, _ => 0 };
        if (step != 0)
        {
            int next = _hover < 0 ? 0 : _hover + step;
            if (next >= 0 && next < columns * rows) _hover = next;
            _keys = true;
        }
        else if (e.Key is Key.Enter or Key.Space && _hover >= 0) CellsChosen?.Invoke([_hover]);
        else return;
        e.Handled = true;
        InvalidateVisual();
    }
}
