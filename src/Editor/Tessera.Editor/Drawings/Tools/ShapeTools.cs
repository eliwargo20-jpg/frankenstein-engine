using System.Numerics;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings.Tools;

/// <summary>Drags a new shape. On a vector costume it stays a shape; on a bitmap costume it becomes pixels.</summary>
public abstract class NewShapeTool(DrawingEditor editor) : DrawTool(editor)
{
    private Vector2 _start;
    private string _gesture = "";
    private string? _made;
    private PixelImage? _before;
    private bool _active;

    /// <summary>Whether the shape has an inside that can be filled.</summary>
    protected virtual bool HasFill => true;
    protected abstract DrawContour Shape(Vector2 from, Vector2 to);
    protected virtual Vector2 Straighten(Vector2 by) => new Vector2(MathF.CopySign(1, by.X), MathF.CopySign(1, by.Y)) * Math.Max(Math.Abs(by.X), Math.Abs(by.Y));

    public override void Down(DrawPointer p)
    {
        _active = Editor.Writable() is not null;
        if (!_active) return;
        Editor.SelectNoShapes();
        (_start, _gesture, _made, _before) = (p.At, NewGesture(), null, null);
    }

    public override void Move(DrawPointer p)
    {
        if (!_active || _made is null && _before is null && Vector2.Distance(p.At, _start) < 3 * p.Pixel) return;
        Vector2 from = _start, to = p.At;
        if (p.Shift) to = from + Straighten(to - from);
        if (p.Alt) from -= to - from;
        bool crisp = Editor.Drawing!.Crisp || Editor.Kind == CostumeKind.Bitmap && p.Ctrl;
        if (crisp) (from, to) = (new(MathF.Round(from.X), MathF.Round(from.Y)), new(MathF.Round(to.X), MathF.Round(to.Y)));
        var item = new DrawPathItem(Shape(from, to)) { Fill = HasFill ? Options.Fill : DrawPaint.None, Stroke = Options.Stroke };
        if (item.Fill.Kind == PaintKind.None && !item.Stroke.Visible) item.Stroke = Options.Stroke with { Width = Math.Max(2, Options.Stroke.Width), Color = Options.Stroke.Color with { A = 255 } };
        if (Editor.Kind == CostumeKind.Vector)
        {
            if (_made is null) { _made = item.Id; Editor.Edit(Name, _ => Editor.Layer!.Items.Add(item), _gesture); }
            else { item.Id = _made; Editor.Edit(Name, c => DrawingEditor.Replace(c, [item]), _gesture); }
            return;
        }
        _before ??= Editor.Layer!.Pixels!.Clone();
        Editor.Edit(Name, _ => Editor.Layer!.Pixels = Editor.Painted(_before, item), _gesture);
    }

    public override void Up(DrawPointer p)
    {
        if (_made is { } id) Editor.Select([id]);
        _active = false;
        (_made, _before) = (null, null);
    }
}

public sealed class LineTool(DrawingEditor editor) : NewShapeTool(editor)
{
    public override string Name => "Line";
    public override string Icon => Icons.Line;
    public override string Tip => "Drag a straight line. Shift keeps it level, upright or diagonal.";
    public override Key Key => Key.L;
    protected override bool HasFill => false;
    protected override DrawContour Shape(Vector2 a, Vector2 b) => DrawShapes.Line(a, b);
    protected override Vector2 Straighten(Vector2 by)
    {
        float angle = MathF.Round(MathF.Atan2(by.Y, by.X) / (MathF.PI / 4)) * (MathF.PI / 4);
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * by.Length();
    }
}

public sealed class RectangleTool(DrawingEditor editor) : NewShapeTool(editor)
{
    public override string Name => "Rectangle";
    public override string Icon => Icons.Rectangle;
    public override string Tip => "Drag a rectangle. Shift makes a square, Alt starts from the middle. Round corners are on the right.";
    public override Key Key => Key.R;
    protected override DrawContour Shape(Vector2 a, Vector2 b) => DrawShapes.Rectangle(DrawBox.Between(a, b), Options.Corner);
}

public sealed class EllipseTool(DrawingEditor editor) : NewShapeTool(editor)
{
    public override string Name => "Circle";
    public override string Icon => Icons.Ellipse;
    public override string Tip => "Drag an ellipse. Shift makes a circle, Alt starts from the middle.";
    public override Key Key => Key.O;
    protected override DrawContour Shape(Vector2 a, Vector2 b) => DrawShapes.Ellipse(DrawBox.Between(a, b));
}

public sealed class PolygonTool(DrawingEditor editor) : NewShapeTool(editor)
{
    public override string Name => "Polygon";
    public override string Icon => Icons.Polygon;
    public override string Tip => "Drag a shape with equal sides: 3 sides make a triangle. The number is on the right.";
    public override Key Key => Key.G;
    protected override DrawContour Shape(Vector2 a, Vector2 b) => DrawShapes.Polygon(DrawBox.Between(a, b), Options.Sides);
}

public sealed class StarTool(DrawingEditor editor) : NewShapeTool(editor)
{
    public override string Name => "Star";
    public override string Icon => Icons.Star;
    public override string Tip => "Drag a star. The number of points and how deep it goes in are on the right.";
    public override Key Key => Key.K;
    protected override DrawContour Shape(Vector2 a, Vector2 b) => DrawShapes.Polygon(DrawBox.Between(a, b), Options.Points, Math.Clamp(Options.StarDepth, 0.05f, 0.95f));
}

/// <summary>Draws a line by hand that becomes a smooth shape line.</summary>
public sealed class FreehandTool(DrawingEditor editor) : DrawTool(editor)
{
    private readonly List<Vector2> _points = [];
    private string _gesture = "";
    private string? _made;

    public override string Name => "Pencil";
    public override string Icon => Icons.Pencil;
    public override string Tip => "Draw a line by hand with the outline color. It becomes smooth when you let go. End where you began to close it.";
    public override Key Key => Key.P;
    public override bool Bitmap => false;

    public override void Down(DrawPointer p)
    {
        _points.Clear();
        _made = null;
        if (Editor.Writable() is null) return;
        Editor.SelectNoShapes();
        _gesture = NewGesture();
        _points.Add(p.At);
        Put(new DrawContour(false, new DrawNode(p.At)), DrawPaint.None);
    }

    private void Put(DrawContour line, DrawPaint fill)
    {
        var s = Options.Stroke;
        var item = new DrawPathItem(line) { Fill = fill, Stroke = s.Visible ? s : s with { Width = 4, Color = s.Color with { A = 255 } } };
        if (_made is null) { _made = item.Id; Editor.Edit(Name, _ => Editor.Layer!.Items.Add(item), _gesture); }
        else { item.Id = _made; Editor.Edit(Name, c => DrawingEditor.Replace(c, [item]), _gesture); }
    }

    public override void Move(DrawPointer p)
    {
        if (_points.Count == 0 || Vector2.Distance(_points[^1], p.At) < p.Pixel) return;
        _points.Add(p.At);
        Put(new DrawContour(false, _points.Select(o => new DrawNode(o))), DrawPaint.None);
    }

    public override void Up(DrawPointer p)
    {
        if (_points.Count == 0) return;
        bool closed = _points.Count > 8 && Vector2.Distance(_points[0], _points[^1]) < 8 * p.Pixel;
        Put(DrawMath.Smooth(_points, (0.5f + 4 * Options.Steady) * Math.Max(p.Pixel, 0.25f), closed), closed ? Options.Fill : DrawPaint.None);
        _points.Clear();
        _made = null;
    }

    public override void Leave() => _points.Clear();
}

/// <summary>Sets the points of a line one by one.</summary>
public sealed class PenTool(DrawingEditor editor) : DrawTool(editor)
{
    private string? _id;
    private Vector2 _pressed, _hover;
    private string _gesture = "";
    private bool _down;

    public override string Name => "Pen";
    public override string Icon => Icons.Pen;
    public override string Tip => "Click to set points; drag to bend the line. Click the first point to close the shape. Enter ends the line, Delete removes the last point.";
    public override Key Key => Key.N;
    public override bool Bitmap => false;

    private DrawContour? Current => _id is not null && Editor.Costume?.Item(_id) is DrawPathItem { Contours: [{ Closed: false } c] } ? c : null;

    private void Edit(string text, Action<DrawPathItem> edit) => Editor.Edit(text, c => { if (c.Item(_id!) is DrawPathItem p) edit(p); }, _gesture);

    public override void Down(DrawPointer p)
    {
        _down = false;
        if (Editor.Writable() is null) return;
        _gesture = NewGesture();
        _pressed = _hover = p.At;
        if (Current is { } line)
        {
            if (p.Clicks == 2) { End(); return; }
            if (line.Nodes.Count > 1 && Vector2.Distance(line.Nodes[0].At, p.At) < 8 * p.Pixel)
            {
                Edit("Close shape", i => { i.Contours[0].Closed = true; i.Fill = Options.Fill; });
                End();
                return;
            }
            Edit("Pen", i => i.Contours[0].Nodes.Add(new(p.At)));
        }
        else
        {
            var s = Options.Stroke;
            var item = new DrawPathItem(new DrawContour(false, new DrawNode(p.At))) { Stroke = s.Visible ? s : s with { Width = 4, Color = s.Color with { A = 255 } } };
            _id = item.Id;
            Editor.SelectNoShapes();
            Editor.Edit("Pen", _ => Editor.Layer!.Items.Add(item), _gesture);
        }
        _down = true;
    }

    public override void Move(DrawPointer p)
    {
        _hover = p.At;
        if (!_down || Current is null || Vector2.Distance(p.At, _pressed) < 3 * p.Pixel) return;
        Edit("Pen", i => i.Contours[0].Nodes[^1] = new(_pressed, _pressed - p.At, p.At - _pressed, true));
    }

    public override void Up(DrawPointer p) => _down = false;
    public override void Hover(DrawPointer p) => _hover = p.At;

    private void End()
    {
        var id = _id;
        _id = null;
        if (id is not null && Editor.Costume?.Item(id) is DrawPathItem { Contours: [{ Nodes.Count: < 2 }] }) Editor.Edit("Pen", c => { foreach (var l in c.Layers) l.Items.RemoveAll(i => i.Id == id); }, _gesture);
        else if (id is not null && Editor.Costume?.Item(id) is not null) Editor.Select([id]);
    }

    public override void Leave() { if (_id is not null) End(); }

    public override bool KeyDown(Key key, KeyModifiers keys)
    {
        if (Current is not { } line) return false;
        if (key is Key.Enter or Key.Escape) { End(); return true; }
        if (key is not (Key.Delete or Key.Back)) return false;
        _gesture = NewGesture();
        if (line.Nodes.Count > 1) Edit("Remove last point", i => i.Contours[0].Nodes.RemoveAt(i.Contours[0].Nodes.Count - 1));
        else { Editor.Edit("Pen", c => { foreach (var l in c.Layers) l.Items.RemoveAll(i => i.Id == _id); }, _gesture); _id = null; }
        return true;
    }

    public override void Draw(DrawingContext ctx, ICanvasView view)
    {
        if (Current is not { } line) return;
        var last = line.Nodes[^1];
        if (!_down) Outline(ctx, view, [new DrawContour(false, last, new DrawNode(_hover))]);
        foreach (var h in new[] { last.In, last.Out }) if (h != default) { Line(ctx, view.ToScreen(last.At), view.ToScreen(last.At + h)); Handle(ctx, view.ToScreen(last.At + h), round: true); }
        foreach (var n in line.Nodes) Handle(ctx, view.ToScreen(n.At), n == last);
    }
}

public sealed class TextTool(DrawingEditor editor) : DrawTool(editor)
{
    public override string Name => "Text";
    public override string Icon => Icons.Text;
    public override string Tip => "Click where the text begins and write it. On a bitmap costume the letters become pixels.";
    public override Key Key => Key.T;
    public override StandardCursorType Cursor => StandardCursorType.Ibeam;

    // Asking for the text while the button is still held would leave the canvas waiting for its release.
    public override void Up(DrawPointer p) => _ = AskAsync(p.At);

    private async Task AskAsync(Vector2 at)
    {
        if (Editor.Writable() is null || Editor.AskText is not { } ask) return;
        var (id, costume) = (Editor.Id, Editor.CostumeId);
        if (await ask() is not { } text || text.Trim().Length == 0 || (id, costume) != (Editor.Id, Editor.CostumeId)) return;
        var item = new DrawTextItem
        {
            Text = text, Font = Options.Font, FontSize = Options.FontSize, Bold = Options.Bold, Italic = Options.Italic,
            Color = Options.Fill.Kind == PaintKind.None ? Rgba.Black : Options.Fill.A, Matrix = Matrix3x2.CreateTranslation(at.X, at.Y - Options.FontSize),
        };
        DrawingRenderer.Measure(item);
        if (Editor.Kind == CostumeKind.Vector)
        {
            Editor.Edit("Text", _ => Editor.Layer!.Items.Add(item));
            Editor.Tool = Editor.Get<SelectTool>();
            Editor.Select([item.Id]);
            return;
        }
        var d = Editor.Drawing!;
        item.Matrix = Matrix3x2.Identity;
        int w = (int)MathF.Ceiling(item.Size.X) + 4, h = (int)MathF.Ceiling(item.Size.Y) + 4;
        if (Math.Max(w, h) > Tessera.Drawings.Drawing.MaxSize * 2) { Editor.Say("This text is too big for the canvas."); return; }
        Editor.Float(DrawingRenderer.Render(w, h, c => DrawingRenderer.Draw(c, item, d.Crisp)), new(at.X, at.Y - Options.FontSize), "Text");
    }
}
