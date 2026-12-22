using System.Numerics;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings.Tools;

/// <summary>Everything that paints pixels in strokes.</summary>
public abstract class StrokeTool(DrawingEditor editor) : DrawTool(editor)
{
    private PixelStroke? _stroke;
    private string _gesture = "";
    private Vector2 _smooth;
    private Vector2? _last, _hover;
    private string? _lastLayer;

    public override bool Vector => false;
    protected abstract PixelBrush Brush();
    protected virtual float Steady => 0;

    public override void Down(DrawPointer p)
    {
        _stroke = null;
        if (Editor.Writable() is not { Pixels: { } pixels } layer) return;
        _gesture = NewGesture();
        // Shift draws a straight line from the end of the last stroke.
        var from = p.Shift && _lastLayer == layer.Id ? _last : null;
        Editor.Edit(Name, _ =>
        {
            _stroke = new PixelStroke(pixels, Brush(), Editor.Mask);
            if (from is { } f) _stroke.To(f);
            _stroke.To(p.At);
        }, _gesture);
        (_smooth, _hover, _last, _lastLayer) = (p.At, p.At, p.At, layer.Id);
    }

    public override void Move(DrawPointer p)
    {
        _hover = p.At;
        if (_stroke is not { } stroke) return;
        _smooth = Vector2.Lerp(p.At, _smooth, Math.Clamp(Steady, 0, 0.95f));
        _last = _smooth;
        Editor.Edit(Name, _ => stroke.To(_smooth), _gesture);
    }

    public override void Up(DrawPointer p)
    {
        if (_stroke is { } stroke && _smooth != p.At) { Editor.Edit(Name, _ => stroke.To(p.At), _gesture); _last = p.At; }
        _stroke = null;
    }

    public override void Hover(DrawPointer p) => _hover = p.At;
    public override void Leave() => (_stroke, _last) = (null, null);

    public override void Draw(DrawingContext ctx, ICanvasView view)
    {
        if (_hover is not { } h) return;
        var b = Brush();
        if (!b.Crisp) { Circle(ctx, view, h, b.Size); return; }
        int size = Math.Max(1, (int)MathF.Round(b.Size));
        var at = new Vector2(MathF.Floor(h.X) - (size - 1) / 2, MathF.Floor(h.Y) - (size - 1) / 2);
        Box(ctx, view, new(at, at + new Vector2(size)));
    }
}

public sealed class BrushTool(DrawingEditor editor) : StrokeTool(editor)
{
    public override string Name => "Brush";
    public override string Icon => Icons.Brush;
    public override string Tip => "Paint with the fill color. Hold Shift to draw a straight line from the last stroke.";
    public override Key Key => Key.B;
    public override bool IsFirst => true;
    protected override float Steady => Options.Steady;
    protected override PixelBrush Brush() => new(Options.Fill.Kind == PaintKind.None ? Rgba.Black : Options.Fill.A, Options.BrushSize, Options.Hardness, Options.Opacity, Crisp: Editor.Drawing?.Crisp == true);
}

public sealed class PixelPencilTool(DrawingEditor editor) : StrokeTool(editor)
{
    public override string Name => "Pixel Pencil";
    public override string Icon => Icons.Pencil;
    public override string Tip => "Sets whole pixels without soft edges, for pixel art.";
    public override Key Key => Key.P;
    protected override PixelBrush Brush() => new(Options.Fill.Kind == PaintKind.None ? Rgba.Black : Options.Fill.A, Options.PencilSize, Crisp: true);
}

public sealed class PixelEraserTool(DrawingEditor editor) : StrokeTool(editor)
{
    public override string Name => "Eraser";
    public override string Icon => Icons.Eraser;
    public override string Tip => "Makes pixels see-through again.";
    public override Key Key => Key.E;
    protected override PixelBrush Brush() => new(default, Options.EraserSize, Options.Hardness, 1, Erase: true, Crisp: Editor.Drawing?.Crisp == true);
}

/// <summary>Cuts a line out of shapes.</summary>
public sealed class ShapeEraserTool(DrawingEditor editor) : DrawTool(editor)
{
    private readonly List<Vector2> _line = [];
    private Vector2? _hover;

    public override string Name => "Eraser";
    public override string Icon => Icons.Eraser;
    public override string Tip => "Cuts away the parts of shapes you drag over: in this layer, or only in the selected shapes.";
    public override Key Key => Key.E;
    public override bool Bitmap => false;

    public override void Down(DrawPointer p)
    {
        _line.Clear();
        if (Editor.Writable() is not null) _line.Add(p.At);
    }
    public override void Move(DrawPointer p) { _hover = p.At; if (_line.Count > 0 && Vector2.Distance(_line[^1], p.At) > p.Pixel) _line.Add(p.At); }
    public override void Hover(DrawPointer p) => _hover = p.At;
    public override void Leave() => _line.Clear();

    public override void Up(DrawPointer p)
    {
        if (_line.Count == 0 || Editor.Layer is not { } layer) return;
        var line = DrawMath.Simplify(_line, 0.5f * p.Pixel);
        _line.Clear();
        var changes = new List<(string Id, DrawItem? Now)>();
        foreach (var i in layer.Items)
            if ((Editor.Selection.Count == 0 || Editor.Selection.Contains(i.Id)) && ShapeOps.Erase(i, line, Options.EraserSize) is var now && now != i) changes.Add((i.Id, now));
        if (changes.Count == 0) return;
        Editor.Edit("Erase", c =>
        {
            DrawingEditor.Replace(c, changes.Select(x => x.Now).OfType<DrawItem>());
            foreach (var l in c.Layers) l.Items.RemoveAll(i => changes.Any(x => x.Id == i.Id && x.Now is null));
        });
    }

    public override void Draw(DrawingContext ctx, ICanvasView view)
    {
        if (_line.Count > 0)
        {
            var pen = new Pen(Tokens.Tint(Tokens.TextHex, 0.6), Options.EraserSize * view.Zoom, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            ctx.DrawGeometry(null, pen, new PolylineGeometry(_line.Append(_line[^1] + new Vector2(0.01f, 0)).Select(view.ToScreen), false));
        }
        if (_hover is { } h) Circle(ctx, view, h, Options.EraserSize);
    }
}

/// <summary>Gives a shape or an area of pixels the fill color.</summary>
public sealed class FillTool(DrawingEditor editor) : DrawTool(editor)
{
    public override string Name => "Fill";
    public override string Icon => Icons.Fill;
    public override string Tip => "Click a shape or an area to give it the fill color or gradient. Click only the line of a shape to color the line.";
    public override Key Key => Key.F;

    public override void Down(DrawPointer p)
    {
        var fill = Options.Fill;
        if (Editor.Kind == CostumeKind.Vector)
        {
            if (SelectTool.At(Editor, p) is not { } item) { Editor.Say("Click on a shape to fill it."); return; }
            Editor.Edit("Fill", c =>
            {
                // In a group, the shape under the pointer.
                var one = item.AndInside().Reverse().FirstOrDefault(i => i is not DrawGroupItem && i.Hit(p.At, 4 * p.Pixel));
                if (one is DrawTextItem t && fill.Kind != PaintKind.None) t.Color = fill.A;
                if (one is not DrawPathItem o) return;
                bool line = o.Stroke.Visible && !DrawMath.Inside(o.Contours, p.At);
                if (line && fill.Kind != PaintKind.None) o.Stroke = o.Stroke with { Color = fill.A };
                else if (!line || !o.Stroke.Visible) o.Fill = fill;
            });
            return;
        }
        if (Editor.Writable() is not { Pixels: { } pixels }) return;
        int x = (int)MathF.Floor(p.At.X), y = (int)MathF.Floor(p.At.Y);
        if (!pixels.Contains(x, y) || Editor.Mask is { } m && !m[x, y]) return;
        var mask = PixelTools.Alike(pixels, x, y, Options.Tolerance, Options.FillEverywhere);
        if (mask.Bounds() is not { } b) return;
        var box = new DrawBox(new(b.X, b.Y), new(b.Right, b.Bottom));
        Editor.Edit("Fill", _ =>
        {
            for (int py = b.Y; py < b.Bottom; py++)
            for (int px = b.X; px < b.Right; px++)
                if (mask[px, py] && Editor.Mask is not { } limit || mask[px, py] && Editor.Mask![px, py]) pixels[px, py] = fill.At(new(px + 0.5f, py + 0.5f), box);
        });
    }
}

public sealed class EyedropperTool(DrawingEditor editor) : DrawTool(editor)
{
    private PixelImage? _seen;

    public override string Name => "Eyedropper";
    public override string Icon => Icons.Eyedropper;
    public override string Tip => "Click to take a color from the drawing. Hold Shift to take it for the outline.";
    public override Key Key => Key.I;

    public override void Down(DrawPointer p)
    {
        if (Editor.Costume is { } c && Editor.Drawing is { } d) _seen = DrawingRenderer.Render(c, d.Width, d.Height, d.Crisp);
        Pick(p);
    }
    public override void Move(DrawPointer p) => Pick(p);
    public override void Up(DrawPointer p) => _seen = null;

    private void Pick(DrawPointer p)
    {
        if (_seen?[(int)MathF.Floor(p.At.X), (int)MathF.Floor(p.At.Y)] is not { A: > 0 } color) return;
        // Only the color of the tools: taking a color must not recolor what happens to be selected.
        Editor.Set(o => { if (p.Shift) o.Stroke = o.Stroke with { Color = color, Width = o.Stroke.Width > 0 ? o.Stroke.Width : 4 }; else o.Fill = DrawPaint.Solid(color); });
        Editor.Picked(color);
    }
}

public sealed class HandTool(DrawingEditor editor) : DrawTool(editor)
{
    private Avalonia.Point _last;
    public override string Name => "Hand";
    public override string Icon => Icons.Hand;
    public override string Tip => "Drag to move the view. With any tool you can also hold Space or the middle mouse button.";
    public override Key Key => Key.H;
    public override StandardCursorType Cursor => StandardCursorType.SizeAll;
    public override void Down(DrawPointer p) => _last = p.Screen;
    public override void Move(DrawPointer p) { p.View.Pan(p.Screen - _last); _last = p.Screen; }
}

public sealed class ZoomTool(DrawingEditor editor) : DrawTool(editor)
{
    public override string Name => "Zoom";
    public override string Icon => Icons.Search;
    public override string Tip => "Click to look closer, Shift-click to look from further away. The mouse wheel does the same with any tool.";
    public override Key Key => Key.Z;
    public override void Down(DrawPointer p) => p.View.ZoomAt(p.Screen, p.Shift || p.Alt ? 0.5 : 2);
}
