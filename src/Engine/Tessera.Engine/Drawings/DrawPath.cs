using System.Numerics;

namespace Tessera.Drawings;

/// <summary>
/// One point of an outline. <paramref name="In"/> and <paramref name="Out"/> are its handles, measured from the point;
/// a line between two points without handles is straight.
/// </summary>
public readonly record struct DrawNode(Vector2 At, Vector2 In = default, Vector2 Out = default, bool Smooth = false)
{
    public DrawNode Transform(Matrix3x2 m) => this with { At = Vector2.Transform(At, m), In = Vector2.TransformNormal(In, m), Out = Vector2.TransformNormal(Out, m) };
}

/// <summary>A line through points, open or closed.</summary>
public sealed class DrawContour
{
    public List<DrawNode> Nodes { get; } = [];
    public bool Closed { get; set; }

    public DrawContour() { }
    public DrawContour(bool closed, IEnumerable<DrawNode> nodes) { Closed = closed; Nodes.AddRange(nodes); }
    public DrawContour(bool closed, params DrawNode[] nodes) : this(closed, (IEnumerable<DrawNode>)nodes) { }

    public int Segments => Closed && Nodes.Count > 1 ? Nodes.Count : Math.Max(0, Nodes.Count - 1);
    public DrawContour Clone() => new(Closed, Nodes);

    /// <summary>The four points that make the curve of a segment.</summary>
    public (Vector2 A, Vector2 B, Vector2 C, Vector2 D) Segment(int i)
    {
        DrawNode from = Nodes[i], to = Nodes[(i + 1) % Nodes.Count];
        return (from.At, from.At + from.Out, to.At + to.In, to.At);
    }

    public bool IsStraight(int i) => Nodes[i].Out == default && Nodes[(i + 1) % Nodes.Count].In == default;

    /// <summary>The outline as many short straight lines.</summary>
    public List<Vector2> Flatten()
    {
        var points = new List<Vector2>();
        if (Nodes.Count == 0) return points;
        points.Add(Nodes[0].At);
        for (int i = 0; i < Segments; i++)
        {
            var (a, b, c, d) = Segment(i);
            int steps = IsStraight(i) ? 1 : Math.Clamp((int)MathF.Sqrt(Vector2.Distance(a, b) + Vector2.Distance(b, c) + Vector2.Distance(c, d)) + 3, 4, 40);
            for (int s = 1; s <= steps; s++) points.Add(DrawMath.Curve(a, b, c, d, (float)s / steps));
        }
        return points;
    }

    /// <summary>Adds a point in the middle of a segment without changing the form of the line.</summary>
    public int Split(int segment, float t)
    {
        var (a, b, c, d) = Segment(segment);
        int next = (segment + 1) % Nodes.Count;
        DrawNode made;
        if (IsStraight(segment)) made = new DrawNode(Vector2.Lerp(a, d, t));
        else
        {
            Vector2 ab = Vector2.Lerp(a, b, t), bc = Vector2.Lerp(b, c, t), cd = Vector2.Lerp(c, d, t), abc = Vector2.Lerp(ab, bc, t), bcd = Vector2.Lerp(bc, cd, t), p = Vector2.Lerp(abc, bcd, t);
            Nodes[segment] = Nodes[segment] with { Out = ab - a };
            Nodes[next] = Nodes[next] with { In = cd - d };
            made = new DrawNode(p, abc - p, bcd - p, true);
        }
        Nodes.Insert(segment + 1, made);
        return segment + 1;
    }

    /// <summary>Gives a point handles that make the line round there, or takes them away.</summary>
    public void SetSmooth(int i, bool smooth)
    {
        var n = Nodes[i];
        if (!smooth) { Nodes[i] = new DrawNode(n.At); return; }
        Vector2? before = i > 0 || Closed ? Nodes[(i + Nodes.Count - 1) % Nodes.Count].At : null, after = i < Nodes.Count - 1 || Closed ? Nodes[(i + 1) % Nodes.Count].At : null;
        var along = (after ?? n.At) - (before ?? n.At);
        if (along == default) return;
        along = Vector2.Normalize(along);
        Nodes[i] = new DrawNode(n.At, before is { } b ? -along * Vector2.Distance(b, n.At) / 3 : default, after is { } a ? along * Vector2.Distance(a, n.At) / 3 : default, true);
    }

    public void Reverse()
    {
        Nodes.Reverse();
        for (int i = 0; i < Nodes.Count; i++) Nodes[i] = Nodes[i] with { In = Nodes[i].Out, Out = Nodes[i].In };
    }
}

/// <summary>A rectangle in a drawing.</summary>
public readonly record struct DrawBox(Vector2 Min, Vector2 Max)
{
    public Vector2 Size => Max - Min;
    public Vector2 Center => (Min + Max) / 2;
    public bool Contains(Vector2 p) => p.X >= Min.X && p.Y >= Min.Y && p.X <= Max.X && p.Y <= Max.Y;
    public bool Contains(DrawBox b) => Contains(b.Min) && Contains(b.Max);
    public DrawBox Union(DrawBox b) => new(Vector2.Min(Min, b.Min), Vector2.Max(Max, b.Max));
    public DrawBox Grow(float by) => new(Min - new Vector2(by), Max + new Vector2(by));
    public static DrawBox Between(Vector2 a, Vector2 b) => new(Vector2.Min(a, b), Vector2.Max(a, b));
    public static DrawBox? Around(IEnumerable<Vector2> points)
    {
        DrawBox? box = null;
        foreach (var p in points) box = box is { } b ? new(Vector2.Min(b.Min, p), Vector2.Max(b.Max, p)) : new(p, p);
        return box;
    }
}

public static class DrawMath
{
    public static Vector2 Curve(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
    {
        float u = 1 - t;
        return a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t);
    }

    public static float DistanceToLine(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float l = ab.LengthSquared();
        return Vector2.Distance(p, l == 0 ? a : a + ab * Math.Clamp(Vector2.Dot(p - a, ab) / l, 0, 1));
    }

    /// <summary>The place on an outline closest to a point.</summary>
    public static (int Segment, float T, float Distance) Nearest(DrawContour contour, Vector2 p)
    {
        (int, float, float) best = (-1, 0, float.MaxValue);
        for (int i = 0; i < contour.Segments; i++)
        {
            var (a, b, c, d) = contour.Segment(i);
            const int steps = 40;
            for (int s = 0; s <= steps; s++)
            {
                float t = (float)s / steps, distance = Vector2.Distance(p, contour.IsStraight(i) ? Vector2.Lerp(a, d, t) : Curve(a, b, c, d, t));
                if (distance < best.Item3) best = (i, t, distance);
            }
        }
        return best;
    }

    /// <summary>True when a point is inside the outlines. An outline inside another one is a hole.</summary>
    public static bool Inside(IEnumerable<DrawContour> contours, Vector2 p)
    {
        bool inside = false;
        foreach (var c in contours)
        {
            var points = c.Flatten();
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
                if (points[i].Y > p.Y != points[j].Y > p.Y && p.X < (points[j].X - points[i].X) * (p.Y - points[i].Y) / (points[j].Y - points[i].Y) + points[i].X) inside = !inside;
        }
        return inside;
    }

    /// <summary>Turns a line drawn by hand into a smooth one with few points.</summary>
    public static DrawContour Smooth(IReadOnlyList<Vector2> points, float tolerance, bool closed)
    {
        var kept = Simplify(points, tolerance);
        if (closed && kept.Count > 3 && Vector2.Distance(kept[0], kept[^1]) < tolerance * 4) kept.RemoveAt(kept.Count - 1);
        var contour = new DrawContour(closed, kept.Select(p => new DrawNode(p)));
        for (int i = 0; i < kept.Count; i++)
        {
            Vector2 before = kept[i > 0 ? i - 1 : closed ? kept.Count - 1 : 0], after = kept[i < kept.Count - 1 ? i + 1 : closed ? 0 : i], at = kept[i];
            if (before == at || after == at) continue; // an end stays without handles
            if (Vector2.Dot(Vector2.Normalize(at - before), Vector2.Normalize(after - at)) < 0.2f) continue; // a sharp corner stays one
            var along = Vector2.Normalize(after - before);
            contour.Nodes[i] = new DrawNode(at, -along * Vector2.Distance(before, at) / 3, along * Vector2.Distance(after, at) / 3, true);
        }
        return contour;
    }

    /// <summary>Leaves out points that change the line by less than <paramref name="tolerance"/>.</summary>
    public static List<Vector2> Simplify(IReadOnlyList<Vector2> points, float tolerance)
    {
        if (points.Count < 3) return [.. points.Distinct()];
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var open = new Stack<(int, int)>();
        open.Push((0, points.Count - 1));
        while (open.TryPop(out var part))
        {
            var (from, to) = part;
            float most = tolerance;
            int at = -1;
            for (int i = from + 1; i < to; i++)
                if (DistanceToLine(points[i], points[from], points[to]) is var d && d > most) (most, at) = (d, i);
            if (at < 0) continue;
            keep[at] = true;
            open.Push((from, at));
            open.Push((at, to));
        }
        return points.Where((_, i) => keep[i]).ToList();
    }
}

/// <summary>Outlines of the usual shapes.</summary>
public static class DrawShapes
{
    /// <summary>How long handles must be for a quarter of a circle with radius 1.</summary>
    private const float Round = 0.5522848f;

    public static DrawContour Rectangle(DrawBox box, float corner = 0)
    {
        var (l, t, r, b) = (box.Min.X, box.Min.Y, box.Max.X, box.Max.Y);
        corner = Math.Clamp(corner, 0, Math.Min(r - l, b - t) / 2);
        if (corner < 0.01f) return new(true, new(new(l, t)), new(new(r, t)), new(new(r, b)), new(new(l, b)));
        float h = corner * Round;
        return new(true,
            new(new(l + corner, t), new(-h, 0)), new(new(r - corner, t), default, new(h, 0)),
            new(new(r, t + corner), new(0, -h)), new(new(r, b - corner), default, new(0, h)),
            new(new(r - corner, b), new(h, 0)), new(new(l + corner, b), default, new(-h, 0)),
            new(new(l, b - corner), new(0, h)), new(new(l, t + corner), default, new(0, -h)));
    }

    public static DrawContour Ellipse(DrawBox box)
    {
        var (c, r) = (box.Center, box.Size / 2);
        float hx = r.X * Round, hy = r.Y * Round;
        return new(true,
            new(new(c.X, c.Y - r.Y), new(-hx, 0), new(hx, 0), true), new(new(c.X + r.X, c.Y), new(0, -hy), new(0, hy), true),
            new(new(c.X, c.Y + r.Y), new(hx, 0), new(-hx, 0), true), new(new(c.X - r.X, c.Y), new(0, hy), new(0, -hy), true));
    }

    /// <summary>A shape with equal sides, or a star when <paramref name="inner"/> (0 to 1, how deep it goes in) is below 1. It fills the box.</summary>
    public static DrawContour Polygon(DrawBox box, int sides, float inner = 1)
    {
        sides = Math.Clamp(sides, 3, 100);
        bool star = inner < 1;
        int count = star ? sides * 2 : sides;
        var points = Enumerable.Range(0, count).Select(i =>
        {
            float angle = MathF.Tau * i / count - MathF.PI / 2, r = star && i % 2 == 1 ? Math.Clamp(inner, 0.05f, 1) : 1;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * r;
        }).ToList();
        var around = DrawBox.Around(points)!.Value;
        return new(true, points.Select(p => new DrawNode(box.Min + (p - around.Min) / around.Size * box.Size)));
    }

    public static DrawContour Line(Vector2 a, Vector2 b) => new(false, new DrawNode(a), new DrawNode(b));
}
