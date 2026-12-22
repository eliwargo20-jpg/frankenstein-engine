using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings.Tools;

/// <summary>Selects, moves, stretches and turns shapes.</summary>
public sealed class SelectTool(DrawingEditor editor) : DrawTool(editor)
{
    private readonly Gizmo _gizmo = new();
    private List<DrawItem>? _from;
    private DrawBox _box;
    private Vector2? _marquee;
    private Vector2 _now;
    private string _gesture = "";
    private float? _guideX, _guideY;
    private bool _moved;

    public override string Name => "Select";
    public override string Icon => Icons.Pointer;
    public override string Tip => "Click a shape to select it, or drag around several. Drag to move, the squares to stretch, the circle to turn. Shift adds shapes; double-click edits points.";
    public override Key Key => Key.V;
    public override bool Bitmap => false;
    public override bool IsFirst => true;
    public override StandardCursorType Cursor => StandardCursorType.Arrow;

    /// <summary>The topmost shape at a point, in a layer that can be changed.</summary>
    public static DrawItem? At(DrawingEditor e, DrawPointer p) =>
        e.Costume?.Layers.Where(l => l is { Visible: true, Locked: false }).Reverse().SelectMany(l => Enumerable.Reverse(l.Items)).FirstOrDefault(i => i.Hit(p.At, 4 * p.Pixel));

    public override void Down(DrawPointer p)
    {
        _from = null;
        _marquee = null;
        _moved = false;
        _gesture = NewGesture();
        if (Editor.SelectionBounds is { } b && !p.Shift && _gizmo.Begin(b, p, inside: false)) { Take(b); return; }
        var hit = At(Editor, p);
        if (hit is null)
        {
            if (!p.Shift) Editor.Select([]);
            _marquee = _now = p.At;
            return;
        }
        if (p.Clicks == 2 && hit is DrawPathItem) { Editor.Select([hit.Id]); Editor.Tool = Editor.Get<PointsTool>(); return; }
        if (p.Shift)
        {
            Editor.Select(Editor.Selection.Contains(hit.Id) ? Editor.Selection.Where(i => i != hit.Id).ToList() : Editor.Selection.Append(hit.Id).ToList());
            if (!Editor.Selection.Contains(hit.Id)) return;
        }
        else if (!Editor.Selection.Contains(hit.Id)) Editor.Select([hit.Id]);
        if (Editor.SelectionBounds is { } all) { _gizmo.BeginMove(all, p); Take(all); }
    }

    private void Take(DrawBox box) => (_from, _box) = (Editor.SelectedItems.Select(i => i.Clone()).ToList(), box);

    public override void Move(DrawPointer p)
    {
        _now = p.At;
        if (_from is null) return;
        var m = _gizmo.Matrix(p);
        if (!_moved && _gizmo.IsMoving && m.Translation.Length() < 3 * p.Pixel) return; // a click, not a drag
        _moved = true;
        (_guideX, _guideY) = (null, null);
        if (_gizmo.IsMoving && !p.Alt) m = Snap(m, p);
        Editor.Edit("Change shapes", c => DrawingEditor.Replace(c, _from.Select(i => { var n = i.Clone(); n.Transform(m); return n; })), _gesture);
    }

    /// <summary>Pulls the box to the edges and the middle of the canvas and of the other shapes.</summary>
    private Matrix3x2 Snap(Matrix3x2 m, DrawPointer p)
    {
        var d = Editor.Drawing!;
        var others = Editor.Costume!.Layers.Where(l => l.Visible).SelectMany(l => l.Items).Where(i => !Editor.Selection.Contains(i.Id)).Take(200).Select(i => i.Bounds).OfType<DrawBox>().Append(new(default, new(d.Width, d.Height))).ToList();
        var box = new DrawBox(_box.Min + m.Translation, _box.Max + m.Translation);
        float near = 6 * p.Pixel;
        (float By, float? Line) Best(float a, float b, IEnumerable<(float A, float B)> to)
        {
            (float By, float? Line) best = (0, null);
            float closest = near;
            foreach (var (l, h) in to)
                foreach (var target in new[] { l, (l + h) / 2, h })
                    foreach (var mine in new[] { a, (a + b) / 2, b })
                        if (Math.Abs(target - mine) < closest) { closest = Math.Abs(target - mine); best = (target - mine, target); }
            return best;
        }
        var (dx, gx) = Best(box.Min.X, box.Max.X, others.Select(o => (o.Min.X, o.Max.X)));
        var (dy, gy) = Best(box.Min.Y, box.Max.Y, others.Select(o => (o.Min.Y, o.Max.Y)));
        (_guideX, _guideY) = (gx, gy);
        return m * Matrix3x2.CreateTranslation(dx, dy);
    }

    public override void Up(DrawPointer p)
    {
        if (_marquee is { } from)
        {
            var box = DrawBox.Between(from, p.At);
            if (box.Size.Length() > 3 * p.Pixel)
            {
                var inside = Editor.Costume!.Layers.Where(l => l is { Visible: true, Locked: false }).SelectMany(l => l.Items).Where(i => i.Bounds is { } b && box.Contains(b)).Select(i => i.Id);
                Editor.Select(p.Shift ? inside.Concat(Editor.Selection).ToList() : inside.ToList());
            }
        }
        (_from, _marquee, _guideX, _guideY) = (null, null, null, null);
    }

    public override void Draw(DrawingContext ctx, ICanvasView view)
    {
        if (_marquee is { } from) Box(ctx, view, DrawBox.Between(from, _now));
        if (Editor.SelectionBounds is { } b) Gizmo.Draw(ctx, view, b);
        if (Editor.Drawing is not { } d) return;
        if (_guideX is { } x) Line(ctx, view.ToScreen(new(x, 0)), view.ToScreen(new(x, d.Height)));
        if (_guideY is { } y) Line(ctx, view.ToScreen(new(0, y)), view.ToScreen(new(d.Width, y)));
    }
}

/// <summary>Moves, adds and removes the points of a shape and bends its lines.</summary>
public sealed class PointsTool(DrawingEditor editor) : DrawTool(editor)
{
    private enum Part { None, Point, In, Out }
    private readonly HashSet<(int Contour, int Node)> _points = [];
    private string? _item;
    private Part _part;
    private (int Contour, int Node) _held;
    private DrawPathItem? _from;
    private Vector2 _start;
    private string _gesture = "";

    public override string Name => "Edit Points";
    public override string Icon => Icons.Points;
    public override string Tip => "Drag the points of a shape, or their round handles to bend the line. Double-click the line to add a point. Delete removes points.";
    public override Key Key => Key.A;
    public override bool Bitmap => false;
    public override StandardCursorType Cursor => StandardCursorType.Arrow;

    /// <summary>The shape whose points are shown.</summary>
    public DrawPathItem? Item => Editor.SelectedItems is [DrawPathItem p] ? p : null;
    public IReadOnlyCollection<(int Contour, int Node)> Points
    {
        get
        {
            if (Item is not { } i || i.Id != _item) _points.Clear();
            else _points.RemoveWhere(p => p.Contour >= i.Contours.Count || p.Node >= i.Contours[p.Contour].Nodes.Count);
            return _points;
        }
    }

    public override void Down(DrawPointer p)
    {
        _part = Part.None;
        _start = p.At;
        _gesture = NewGesture();
        float near = 7 * p.Pixel;
        if (Item is { } item)
        {
            _item = item.Id;
            var points = Points;
            // Handles are shown for selected points only.
            foreach (var at in points)
            {
                var n = item.Contours[at.Contour].Nodes[at.Node];
                if (n.Out != default && Vector2.Distance(p.At, n.At + n.Out) <= near) { Hold(Part.Out, at, item); return; }
                if (n.In != default && Vector2.Distance(p.At, n.At + n.In) <= near) { Hold(Part.In, at, item); return; }
            }
            for (int c = 0; c < item.Contours.Count; c++)
            for (int i = 0; i < item.Contours[c].Nodes.Count; i++)
            {
                if (Vector2.Distance(p.At, item.Contours[c].Nodes[i].At) > near) continue;
                if (p.Clicks == 2) { _points.Clear(); _points.Add((c, i)); SetSmooth(!item.Contours[c].Nodes[i].Smooth); return; }
                if (p.Shift) { if (!_points.Remove((c, i))) _points.Add((c, i)); }
                else if (!_points.Contains((c, i))) { _points.Clear(); _points.Add((c, i)); }
                Hold(Part.Point, (c, i), item);
                Editor.Set(_ => { });
                return;
            }
            if (p.Clicks == 2)
            {
                var (c, near2) = item.Contours.Select((c, i) => (i, DrawMath.Nearest(c, p.At))).MinBy(o => o.Item2.Distance);
                if (near2.Distance <= near)
                {
                    int made = 0;
                    Edit("Add point", i => made = i.Contours[c].Split(near2.Segment, near2.T));
                    _points.Clear();
                    _points.Add((c, made));
                    Editor.Set(_ => { });
                    return;
                }
            }
            if (item.Hit(p.At, near)) { if (!p.Shift) _points.Clear(); Editor.Set(_ => { }); return; }
        }
        _points.Clear();
        Editor.Select(SelectTool.At(Editor, p) is { } other ? [other.Id] : []);
        if (Editor.SelectedItems is [DrawGroupItem]) Editor.Say("This is a group. Ungroup it to change the points of its shapes.");
        else if (Editor.SelectedItems is [DrawTextItem]) Editor.Say("Text has no points. Use \"Turn into shape\" on the right first.");
        _item = Item?.Id;
    }

    private void Hold(Part part, (int, int) at, DrawPathItem item) => (_part, _held, _from) = (part, at, (DrawPathItem)item.Clone());

    private void Edit(string text, Action<DrawPathItem> edit, string? key = null) => Editor.EditSelection(text, i => { if (i is DrawPathItem p) edit(p); }, key);

    public override void Move(DrawPointer p)
    {
        if (_part == Part.None || _from is not { } from || Item is null) return;
        var by = p.At - _start;
        if (_part == Part.Point && by.Length() < 2 * p.Pixel) return;
        Edit(_part == Part.Point ? "Move points" : "Bend line", i =>
        {
            if (_part == Part.Point)
            {
                foreach (var (c, n) in _points)
                {
                    var o = from.Contours[c].Nodes[n];
                    var to = o.At + by;
                    if (p.Ctrl) to = new(MathF.Round(to.X), MathF.Round(to.Y));
                    i.Contours[c].Nodes[n] = o with { At = to };
                }
                return;
            }
            var node = from.Contours[_held.Contour].Nodes[_held.Node];
            var now = (_part == Part.Out ? node.Out : node.In) + by;
            bool together = node.Smooth && !p.Alt;
            Vector2 Other(Vector2 other) => !together ? other : now == default ? other : -Vector2.Normalize(now) * (other == default ? now.Length() : other.Length());
            i.Contours[_held.Contour].Nodes[_held.Node] = _part == Part.Out ? node with { Out = now, In = Other(node.In), Smooth = together } : node with { In = now, Out = Other(node.Out), Smooth = together };
        }, _gesture);
    }

    public override void Up(DrawPointer p) => (_part, _from) = (Part.None, null);

    public override void Leave() { _points.Clear(); _part = Part.None; }

    public override bool KeyDown(Key key, KeyModifiers keys)
    {
        if (key is not (Key.Delete or Key.Back) || Points.Count == 0) return false;
        DeletePoints();
        return true;
    }

    // ---- also buttons in the properties

    public void SetSmooth(bool smooth)
    {
        Edit(smooth ? "Make points round" : "Make points sharp", i => { foreach (var (c, n) in Points) i.Contours[c].SetSmooth(n, smooth); });
        Editor.Set(_ => { });
    }

    public void DeletePoints()
    {
        if (Item is not { } item) return;
        var gone = Points.OrderByDescending(p => p.Node).ToList();
        if (gone.Count == 0) return;
        if (item.Contours.Select((c, i) => c.Nodes.Count - gone.Count(p => p.Contour == i)).All(left => left < 2)) { Editor.Delete(); return; }
        Edit("Delete points", i =>
        {
            foreach (var (c, n) in gone) i.Contours[c].Nodes.RemoveAt(n);
            i.Contours.RemoveAll(c => c.Nodes.Count < 2);
        });
        _points.Clear();
        Editor.Set(_ => { });
    }

    /// <summary>Whether every line of the shape is closed.</summary>
    public bool IsClosed => Item?.Contours.All(c => c.Closed) == true;
    public void SetClosed(bool closed) => Edit(closed ? "Close line" : "Open line", i => { foreach (var c in i.Contours) c.Closed = closed; });

    /// <summary>Cuts the line at the selected point.</summary>
    public void Split()
    {
        if (Points.Count != 1) return;
        var (c, n) = Points.First();
        Edit("Cut line", i =>
        {
            var line = i.Contours[c];
            if (line.Closed)
            {
                // The point becomes both ends.
                var nodes = line.Nodes.Skip(n).Concat(line.Nodes.Take(n)).ToList();
                nodes.Add(nodes[0]);
                i.Contours[c] = new DrawContour(false, nodes);
            }
            else if (n > 0 && n < line.Nodes.Count - 1)
            {
                i.Contours[c] = new DrawContour(false, line.Nodes.Take(n + 1));
                i.Contours.Insert(c + 1, new DrawContour(false, line.Nodes.Skip(n)));
            }
        });
        _points.Clear();
        Editor.Set(_ => { });
    }

    public override void Draw(DrawingContext ctx, ICanvasView view)
    {
        if (Item is not { } item) return;
        Outline(ctx, view, item.Contours);
        var points = Points;
        foreach (var (c, n) in points)
        {
            var node = item.Contours[c].Nodes[n];
            foreach (var h in new[] { node.In, node.Out })
                if (h != default) { Line(ctx, view.ToScreen(node.At), view.ToScreen(node.At + h)); Handle(ctx, view.ToScreen(node.At + h), round: true); }
        }
        for (int c = 0; c < item.Contours.Count; c++)
            for (int n = 0; n < item.Contours[c].Nodes.Count; n++) Handle(ctx, view.ToScreen(item.Contours[c].Nodes[n].At), points.Contains((c, n)));
    }
}

/// <summary>Selects pixels in a rectangle, an ellipse or an outline drawn by hand, and moves, stretches and turns them.</summary>
public class AreaTool(DrawingEditor editor) : DrawTool(editor)
{
    private readonly Gizmo _gizmo = new();
    private readonly List<Vector2> _line = [];
    private Vector2 _start, _now;
    private bool _drawing, _dragging;
    private string _gesture = "";

    public override string Name => "Select Area";
    public override string Icon => Icons.Area;
    public override string Tip => "Drag around pixels to select them; painting then stays inside. Drag the selection to move it, the squares to stretch it, the circle to turn it.";
    public override Key Key => Key.S;
    public override bool Vector => false;

    protected static DrawBox? BoxOf(PixelMask? mask) => mask?.Bounds() is { } b ? new(new(b.X, b.Y), new(b.Right, b.Bottom)) : null;

    protected virtual void Start(DrawPointer p)
    {
        _drawing = true;
        _start = _now = p.At;
        _line.Clear();
        _line.Add(p.At);
    }

    public override void Down(DrawPointer p)
    {
        _drawing = _dragging = false;
        if (BoxOf(Editor.Mask) is { } box && _gizmo.Begin(box, p))
        {
            if (Editor.Writable() is null) return;
            _gesture = NewGesture();
            _dragging = true;
            return;
        }
        Start(p);
    }

    public override void Move(DrawPointer p)
    {
        _now = p.At;
        if (_dragging)
        {
            Editor.Lift("Move pixels");
            Editor.MoveFloating("Move pixels", _gizmo.Matrix(p), _gesture);
        }
        else if (_drawing && Vector2.Distance(_line[^1], p.At) > p.Pixel) _line.Add(p.At);
    }

    public override void Up(DrawPointer p)
    {
        if (_dragging) Editor.DropFloating();
        else if (_drawing && Editor.Drawing is { } d)
        {
            var box = Shape(p.Shift);
            Editor.SelectPixels(Vector2.Distance(_start, p.At) < 2 * p.Pixel && _line.Count < 3 ? null : Options.Area switch
            {
                AreaShape.Freehand => PixelMask.Inside(_line, d.Width, d.Height),
                AreaShape.Ellipse => PixelMask.Inside(DrawShapes.Ellipse(box).Flatten(), d.Width, d.Height),
                _ => PixelMask.Of(new((int)box.Min.X, (int)box.Min.Y, (int)box.Size.X, (int)box.Size.Y), d.Width, d.Height),
            });
        }
        _drawing = _dragging = false;
    }

    /// <summary>The dragged rectangle, on whole pixels.</summary>
    private DrawBox Shape(bool square)
    {
        var by = _now - _start;
        if (square) by = new Vector2(MathF.CopySign(1, by.X), MathF.CopySign(1, by.Y)) * Math.Max(Math.Abs(by.X), Math.Abs(by.Y));
        var b = DrawBox.Between(_start, _start + by);
        return new(new(MathF.Floor(b.Min.X), MathF.Floor(b.Min.Y)), new(MathF.Ceiling(b.Max.X), MathF.Ceiling(b.Max.Y)));
    }

    public override void Draw(DrawingContext ctx, ICanvasView view)
    {
        if (_drawing)
        {
            if (Options.Area == AreaShape.Freehand) Outline(ctx, view, [new DrawContour(true, _line.Select(p => new DrawNode(p)))]);
            else if (Options.Area == AreaShape.Ellipse) Outline(ctx, view, [DrawShapes.Ellipse(Shape(false))]);
            else Box(ctx, view, Shape(false));
        }
        else if (BoxOf(Editor.Mask) is { } box) Gizmo.Draw(ctx, view, box);
    }
}

/// <summary>Selects pixels of one color.</summary>
public sealed class WandTool(DrawingEditor editor) : AreaTool(editor)
{
    public override string Name => "Magic Wand";
    public override string Icon => Icons.Wand;
    public override string Tip => "Click a color to select the area that has it. \"How alike\" on the right decides which colors count as the same.";
    public override Key Key => Key.W;

    protected override void Start(DrawPointer p)
    {
        if (Editor.Layer?.Pixels is { } pixels) Editor.SelectPixels(PixelTools.Alike(pixels, (int)MathF.Floor(p.At.X), (int)MathF.Floor(p.At.Y), Options.Tolerance, Options.FillEverywhere));
    }
}
