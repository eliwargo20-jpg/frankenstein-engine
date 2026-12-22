using System.Numerics;
using SkiaSharp;
using Tessera.Drawings;

namespace Tessera.Editor.Drawings;

public enum CombineMode { Union, Subtract, Intersect, Exclude, Divide }

/// <summary>Joins and cuts shapes.</summary>
public static class ShapeOps
{
    /// <summary>The area an item covers: its fill, or the line itself when it has no fill.</summary>
    private static (SKPath Path, DrawPaint Fill, DrawStroke Stroke) Area(DrawItem item)
    {
        switch (item)
        {
            case DrawTextItem t: return (DrawingRenderer.TextPath(t), DrawPaint.Solid(t.Color), DrawStroke.None);
            case DrawPathItem p:
                var path = DrawingRenderer.ToPath(p.Contours);
                if (p.Fill.Kind != PaintKind.None || !p.Stroke.Visible) return (path, p.Fill, p.Stroke);
                using (path)
                using (var paint = DrawingRenderer.StrokePaint(p.Stroke)) return (paint.GetFillPath(path), DrawPaint.Solid(p.Stroke.Color), DrawStroke.None);
            default: throw new ArgumentException("Groups have no area of their own.");
        }
    }

    /// <summary>Whether <see cref="Combine"/> can use the item.</summary>
    public static bool HasArea(DrawItem item) => item is DrawPathItem or DrawTextItem;

    /// <summary>Makes one shape out of several, from back to front. The result looks like the one at the back. <see cref="CombineMode.Divide"/> gives every piece.</summary>
    public static List<DrawItem> Combine(IReadOnlyList<DrawItem> items, CombineMode mode)
    {
        var areas = items.Select(Area).ToList();
        try
        {
            if (mode == CombineMode.Divide)
            {
                // Each new shape cuts the pieces so far into the part under it and the rest.
                var pieces = new List<(SKPath Path, DrawPaint Fill, DrawStroke Stroke)> { (new SKPath(areas[0].Path), areas[0].Fill, areas[0].Stroke) };
                foreach (var next in areas.Skip(1))
                {
                    var rest = new SKPath(next.Path);
                    var cut = new List<(SKPath, DrawPaint, DrawStroke)>();
                    foreach (var p in pieces)
                    {
                        cut.Add((p.Path.Op(next.Path, SKPathOp.Difference), p.Fill, p.Stroke));
                        cut.Add((p.Path.Op(next.Path, SKPathOp.Intersect), next.Fill, next.Stroke));
                        rest = rest.Op(p.Path, SKPathOp.Difference);
                    }
                    cut.Add((rest, next.Fill, next.Stroke));
                    pieces = cut;
                }
                return pieces.Select(p => Item(p.Item1, p.Item2, p.Item3)).OfType<DrawItem>().ToList();
            }
            var op = mode switch { CombineMode.Union => SKPathOp.Union, CombineMode.Subtract => SKPathOp.Difference, CombineMode.Intersect => SKPathOp.Intersect, _ => SKPathOp.Xor };
            var all = areas[0].Path;
            foreach (var next in areas.Skip(1)) all = all.Op(next.Path, op);
            return Item(all, areas[0].Fill, areas[0].Stroke) is { } one ? [one] : [];
        }
        finally { foreach (var a in areas) a.Path.Dispose(); }
    }

    private static DrawPathItem? Item(SKPath path, DrawPaint fill, DrawStroke stroke)
    {
        var contours = DrawingRenderer.FromPath(path);
        return contours.Count == 0 ? null : new DrawPathItem(contours) { Fill = fill, Stroke = stroke };
    }

    /// <summary>Rubs a line out of an item. Null when nothing is left; the same item when the eraser didn't touch it.</summary>
    public static DrawItem? Erase(DrawItem item, IReadOnlyList<Vector2> line, float width)
    {
        using var rubber = Rubber(line, width);
        return Erase(item, rubber);
    }

    private static DrawItem? Erase(DrawItem item, SKPath rubber)
    {
        if (item is DrawGroupItem g)
        {
            var left = g.Items.Select(i => (Old: i, New: Erase(i, rubber))).ToList();
            if (left.All(i => i.Old == i.New)) return g;
            var made = new DrawGroupItem(left.Select(i => i.New).OfType<DrawItem>()) { Id = g.Id, Opacity = g.Opacity };
            return made.Items.Count == 0 ? null : made;
        }
        var (path, fill, stroke) = Area(item);
        using (path)
        {
            using var hit = path.Op(rubber, SKPathOp.Intersect);
            if (hit is null || hit.IsEmpty) return item;
            using var rest = path.Op(rubber, SKPathOp.Difference);
            if (Item(rest, fill, stroke) is not { } made) return null;
            (made.Id, made.Opacity) = (item.Id, item.Opacity);
            return made;
        }
    }

    private static SKPath Rubber(IReadOnlyList<Vector2> line, float width)
    {
        using var path = new SKPath();
        path.MoveTo(line[0].Sk());
        if (line.Count == 1) path.LineTo(line[0].Sk() + new SKPoint(0.01f, 0));
        foreach (var p in line.Skip(1)) path.LineTo(p.Sk());
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var area = paint.GetFillPath(path);
        return area.Simplify() ?? new SKPath(area);
    }
}
