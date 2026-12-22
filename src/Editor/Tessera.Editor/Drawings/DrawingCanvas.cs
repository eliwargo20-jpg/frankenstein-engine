using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Drawings;
using Drawing = Tessera.Drawings.Drawing;
using Tessera.Editor.Drawings.Tools;
using Tessera.Editor.Effects;

namespace Tessera.Editor.Drawings;

/// <summary>The large drawing area. It shows the costume, moves the view, and hands the pointer to the tool.</summary>
public sealed class DrawingCanvas : Control, IOwnsKeys, ICanvasView
{
    public const double MinZoom = 0.05, MaxZoom = 64;
    private readonly DrawingEditor _editor;
    private readonly CostumePictures _pictures;
    private Point _offset;
    private bool _fitted, _panning, _drawing, _space;
    private Point _last;
    private DrawPointer _pointer;

    public double Zoom { get; private set; } = 1;
    public bool ShowGrid { get; set; }
    public bool ShowPixels { get; set; } = true;
    /// <summary>Distance of the grid lines, in pixels of the drawing.</summary>
    public int GridSize { get; set; } = 16;
    /// <summary>Shows the costumes before and after this one, faint.</summary>
    public bool ShowNeighbours { get; set; }
    /// <summary>Where the pointer is, in pixels of the drawing, or null when it is outside.</summary>
    public Vector2? PointerAt { get; private set; }

    public event Action? ViewChanged;
    public event Action? PointerChanged;

    public DrawingCanvas(DrawingEditor editor, CostumePictures pictures)
    {
        (_editor, _pictures) = (editor, pictures);
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Drawing canvas");
        editor.Changed += InvalidateVisual;
        editor.StateChanged += () => { ShowCursor(); InvalidateVisual(); };
    }

    // ------------------------------------------------------------------------------------------------ view

    public Point ToScreen(Vector2 p) => new(_offset.X + p.X * Zoom, _offset.Y + p.Y * Zoom);
    public Vector2 ToDrawing(Point p) => new((float)((p.X - _offset.X) / Zoom), (float)((p.Y - _offset.Y) / Zoom));

    public void Pan(Avalonia.Vector by) { _offset += by; _fitted = false; Keep(); }

    public void ZoomAt(Point at, double factor)
    {
        var p = ToDrawing(at);
        Zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        _offset = new(at.X - p.X * Zoom, at.Y - p.Y * Zoom);
        _fitted = false;
        Keep();
    }

    private Point Middle => new(Bounds.Width / 2, Bounds.Height / 2);
    public void ZoomBy(double factor) => ZoomAt(Middle, factor);
    public void ZoomTo(double zoom) => ZoomAt(Middle, zoom / Zoom);

    /// <summary>Never loses the drawing: some of it always stays in view.</summary>
    private void Keep()
    {
        if (_editor.Drawing is { } d && Bounds.Width > 0)
        {
            const double some = 40;
            _offset = new(Math.Clamp(_offset.X, some - d.Width * Zoom, Math.Max(some - d.Width * Zoom, Bounds.Width - some)),
                Math.Clamp(_offset.Y, some - d.Height * Zoom, Math.Max(some - d.Height * Zoom, Bounds.Height - some)));
        }
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Shows the whole drawing.</summary>
    public void Fit()
    {
        if (_editor.Drawing is { } d) Show(new(default, new(d.Width, d.Height)));
        _fitted = true;
    }

    /// <summary>Shows what is selected, or everything.</summary>
    public void FitSelection()
    {
        if (_editor.SelectionBounds is { } b) Show(b);
        else if (_editor.Mask?.Bounds() is { } m) Show(new(new(m.X, m.Y), new(m.Right, m.Bottom)));
        else Fit();
    }

    private void Show(DrawBox b)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        const double margin = 48;
        double room(double v) => Math.Max(20, v - margin * 2);
        Zoom = Math.Clamp(Math.Min(room(Bounds.Width) / Math.Max(1, b.Size.X), room(Bounds.Height) / Math.Max(1, b.Size.Y)), MinZoom, MaxZoom);
        _offset = new(Bounds.Width / 2 - b.Center.X * Zoom, Bounds.Height / 2 - b.Center.Y * Zoom);
        _fitted = false;
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitted || e.PreviousSize.Width < 1) Fit(); else Keep();
    }

    // ------------------------------------------------------------------------------------------------ pointer

    private DrawPointer At(PointerEventArgs e, int clicks = 1)
    {
        var p = e.GetPosition(this);
        return new(ToDrawing(p), p, (float)(1 / Zoom), e.KeyModifiers, clicks, this);
    }

    private void ShowCursor() => Cursor = new Cursor(_space || _panning ? StandardCursorType.SizeAll : _editor.Tool.Cursor);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_editor.Drawing is null || _drawing || _panning) return;
        var button = e.GetCurrentPoint(this).Properties;
        _last = e.GetPosition(this);
        if (button.IsMiddleButtonPressed || button.IsLeftButtonPressed && _space) _panning = true;
        else if (button.IsLeftButtonPressed)
        {
            _drawing = true;
            _editor.Tool.Down(_pointer = At(e, e.ClickCount));
        }
        else return;
        ShowCursor();
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_editor.Drawing is not { } d) return;
        var p = e.GetPosition(this);
        if (_panning) { Pan(p - _last); _last = p; return; }
        // A fast hand moves far between two frames; the points between keep the line round.
        if (_drawing) foreach (var between in e.GetIntermediatePoints(this)) _editor.Tool.Move(_pointer = new(ToDrawing(between.Position), between.Position, (float)(1 / Zoom), e.KeyModifiers, 1, this));
        else _editor.Tool.Hover(_pointer = At(e));
        PointerAt = _pointer.At is { X: >= 0, Y: >= 0 } at && at.X < d.Width && at.Y < d.Height ? at : null;
        PointerChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drawing && e.InitialPressMouseButton == MouseButton.Left) { _drawing = false; _editor.Tool.Up(_pointer = At(e)); }
        _panning = false;
        e.Pointer.Capture(null);
        ShowCursor();
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drawing) { _drawing = false; _editor.Tool.Up(_pointer); } // such as when another window came to the front
        _panning = false;
        ShowCursor();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); PointerAt = null; PointerChanged?.Invoke(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_editor.Drawing is null) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Pan(new Avalonia.Vector(e.Delta.Y + e.Delta.X, 0) * 50);
        else ZoomAt(e.GetPosition(this), Math.Pow(1.2, e.Delta.Y));
        e.Handled = true;
    }

    /// <summary>Whether a button is held, so commands wait.</summary>
    public bool IsBusy => _drawing || _panning;

    public void HoldSpace(bool held)
    {
        if (_space == held) return;
        _space = held;
        ShowCursor();
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e) { base.OnLostFocus(e); HoldSpace(false); }

    // ------------------------------------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        var all = new Rect(Bounds.Size);
        ctx.FillRectangle(Tokens.Background, all);
        if (_editor.Drawing is not { } d || _editor.Costume is not { } c) return;
        bool smooth = Zoom < 1 && !d.Crisp;
        var view = Matrix3x2.CreateScale((float)Zoom) * Matrix3x2.CreateTranslation((float)_offset.X, (float)_offset.Y);
        var pictures = new List<(SharedPicture, float)>();
        int at = _editor.CostumeIndex;
        if (ShowNeighbours)
            foreach (int i in new[] { at - 1, at + 1 })
                if (i >= 0 && i < d.Costumes.Count && _pictures.Get(d, d.Costumes[i], smooth) is { } near) pictures.Add((near, 0.25f));
        if (_pictures.Get(d, c, smooth) is { } now) pictures.Add((now, 1));
        ctx.Custom(new CostumeDrawing(all, view, d.Width, d.Height, pictures, Backdrop.Checkers, default));

        var page = new Rect(ToScreen(default), ToScreen(new(d.Width, d.Height)));
        ctx.DrawRectangle(null, new Pen(Tokens.Border), page.Inflate(0.5));
        if (ShowPixels && Zoom >= 8 && (c.Kind == CostumeKind.Bitmap || d.Crisp)) Lines(ctx, d, 1, 0.25);
        if (ShowGrid && GridSize * Zoom >= 4) Lines(ctx, d, GridSize, 0.6);
        DrawMask(ctx, d);
        _editor.Tool.Draw(ctx, this);
    }

    private void Lines(DrawingContext ctx, Drawing d, int step, double opacity)
    {
        var pen = new Pen(Tokens.Tint(Tokens.SubtleHex, opacity));
        Vector2 from = Vector2.Max(ToDrawing(default), default), to = Vector2.Min(ToDrawing(new(Bounds.Width, Bounds.Height)), new(d.Width, d.Height));
        for (int x = (int)MathF.Ceiling(from.X / step) * step; x <= to.X; x += step) ctx.DrawLine(pen, ToScreen(new(x, from.Y)), ToScreen(new(x, to.Y)));
        for (int y = (int)MathF.Ceiling(from.Y / step) * step; y <= to.Y; y += step) ctx.DrawLine(pen, ToScreen(new(from.X, y)), ToScreen(new(to.X, y)));
    }

    private PixelMask? _outlined;
    private readonly List<(Vector2 A, Vector2 B)> _edges = [];

    /// <summary>The edge of the selected pixels.</summary>
    private void DrawMask(DrawingContext ctx, Drawing d)
    {
        if (_editor.Mask is not { } m) return;
        if (_outlined != m) { _outlined = m; Edges(m); }
        var g = new StreamGeometry();
        using (var o = g.Open())
            foreach (var (a, b) in _edges) { o.BeginFigure(ToScreen(a), false); o.LineTo(ToScreen(b)); o.EndFigure(false); }
        ctx.DrawGeometry(null, new Pen(Tokens.Background, 2), g);
        ctx.DrawGeometry(null, new Pen(Tokens.Accent, 1, new DashStyle([4, 4], 0)), g);
    }

    private void Edges(PixelMask m)
    {
        _edges.Clear();
        if (m.Bounds() is not { } b) return;
        // Joined into runs, so a large area has few lines.
        for (int y = b.Y; y <= b.Bottom; y++)
            for (int x = b.X, from = -1; x <= b.Right; x++)
            {
                bool edge = x < b.Right && In(x, y) != In(x, y - 1);
                if (edge && from < 0) from = x;
                if (!edge && from >= 0) { _edges.Add((new(from, y), new(x, y))); from = -1; }
            }
        for (int x = b.X; x <= b.Right; x++)
            for (int y = b.Y, from = -1; y <= b.Bottom; y++)
            {
                bool edge = y < b.Bottom && In(x, y) != In(x - 1, y);
                if (edge && from < 0) from = y;
                if (!edge && from >= 0) { _edges.Add((new(x, from), new(x, y))); from = -1; }
            }
        bool In(int x, int y) => x >= 0 && y >= 0 && x < m.Width && y < m.Height && m[x, y];
    }
}
