using System.Numerics;
using Box2D.NET;
using static Box2D.NET.B2Hulls;

namespace Tessera.Physics2D;

/// <summary>
/// A <see cref="PolygonCollider2D"/> outline at one scale, split into convex pieces that Box2D (and the engine's own
/// trigger and query code) can use: each piece has at most <see cref="MaxPieceVertices"/> corners, counter-clockwise.
/// </summary>
public sealed class PolygonPieces2D
{
    /// <summary>Most corners Box2D allows in one convex piece.</summary>
    public const int MaxPieceVertices = 8;

    /// <summary>Most points a polygon collider may have.</summary>
    public const int MaxPoints = 256;

    internal Vector2[] Source = [];
    internal Vector2 Scale;

    /// <summary>The scaled outline (counter-clockwise), relative to the collider's offset.</summary>
    public Vector2[] Outline { get; internal set; } = [];

    /// <summary>The convex pieces, scaled, relative to the collider's offset.</summary>
    public Vector2[][] Pieces { get; internal set; } = [];

    internal B2Hull[] Hulls = [];

    /// <summary>Bounds of the scaled outline, relative to the collider's offset.</summary>
    public Vector2 Min { get; internal set; }

    /// <inheritdoc cref="Min"/>
    public Vector2 Max { get; internal set; }

    /// <summary>Why the outline can't be used (null when it can).</summary>
    public string? Error { get; internal set; }

    /// <summary>Splits <paramref name="points"/> (scaled already) into convex pieces.</summary>
    public static PolygonPieces2D Build(ReadOnlySpan<Vector2> points)
    {
        var result = new PolygonPieces2D();
        if (!PolygonDecomposition2D.TryDecompose(points, out var outline, out var pieces, out var error))
        {
            result.Error = error;
            return result;
        }
        var hulls = new List<B2Hull>(pieces.Count);
        var kept = new List<Vector2[]>(pieces.Count);
        Span<B2Vec2> buffer = stackalloc B2Vec2[MaxPieceVertices];
        foreach (var piece in pieces)
        {
            for (int i = 0; i < piece.Length; i++) buffer[i] = new B2Vec2(piece[i].X, piece[i].Y);
            var hull = b2ComputeHull(buffer, piece.Length);
            if (hull.count < 3) continue; // a sliver thinner than Box2D can handle
            var pts = new Vector2[hull.count];
            for (int i = 0; i < hull.count; i++) pts[i] = new Vector2(hull.points[i].X, hull.points[i].Y);
            hulls.Add(hull);
            kept.Add(pts);
        }
        if (kept.Count == 0)
        {
            result.Error = "The outline is too thin for physics.";
            return result;
        }
        result.Outline = outline;
        result.Pieces = kept.ToArray();
        result.Hulls = hulls.ToArray();
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var p in outline)
        {
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }
        result.Min = min;
        result.Max = max;
        return result;
    }
}

/// <summary>
/// Splits a simple polygon (any winding, dents allowed, no crossing edges) into convex pieces of at most
/// <see cref="PolygonPieces2D.MaxPieceVertices"/> corners: ear-clipping into triangles, then merging neighbours while
/// the result stays convex (Hertel-Mehlhorn).
/// </summary>
public static class PolygonDecomposition2D
{
    private const float Eps = 1e-6f;

    /// <summary>
    /// Splits <paramref name="input"/>. On success <paramref name="outline"/> is the cleaned outline (counter-clockwise,
    /// no repeated or straight-line points) and <paramref name="pieces"/> the convex pieces. Otherwise
    /// <paramref name="error"/> says why, in plain words.
    /// </summary>
    public static bool TryDecompose(ReadOnlySpan<Vector2> input, out Vector2[] outline, out List<Vector2[]> pieces, out string? error)
    {
        outline = [];
        pieces = [];
        error = null;
        if (input.Length > PolygonPieces2D.MaxPoints)
        {
            error = $"The outline has {input.Length} points; at most {PolygonPieces2D.MaxPoints} are allowed.";
            return false;
        }
        foreach (var p in input)
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y))
            {
                error = "A point of the outline is not a finite number.";
                return false;
            }

        var pts = Clean(input);
        if (pts.Count < 3)
        {
            error = "The outline needs at least 3 different corners that are not all on one line.";
            return false;
        }
        if (CrossesItself(pts))
        {
            error = "The outline crosses itself. Put the points in order around the shape.";
            return false;
        }
        float area = SignedArea(pts);
        if (MathF.Abs(area) < 1e-6f)
        {
            error = "The outline has no area.";
            return false;
        }
        if (area < 0) pts.Reverse();
        outline = pts.ToArray();

        var triangles = Triangulate(pts);
        if (triangles is null)
        {
            error = "The outline could not be split into pieces. Check that it doesn't cross or touch itself.";
            return false;
        }
        pieces = Merge(triangles);
        return true;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static float SignedArea(List<Vector2> p)
    {
        float a = 0;
        for (int i = 0; i < p.Count; i++) a += Cross(p[i], p[(i + 1) % p.Count]);
        return a / 2;
    }

    /// <summary>Drops repeated points and points on a straight line between their neighbours.</summary>
    private static List<Vector2> Clean(ReadOnlySpan<Vector2> input)
    {
        var pts = new List<Vector2>(input.Length);
        foreach (var p in input)
            if (pts.Count == 0 || Vector2.DistanceSquared(pts[^1], p) > 1e-10f) pts.Add(p);
        while (pts.Count > 1 && Vector2.DistanceSquared(pts[0], pts[^1]) <= 1e-10f) pts.RemoveAt(pts.Count - 1);
        bool changed = true;
        while (changed && pts.Count >= 3)
        {
            changed = false;
            for (int i = 0; i < pts.Count && pts.Count >= 3; i++)
            {
                var a = pts[(i + pts.Count - 1) % pts.Count];
                var b = pts[i];
                var c = pts[(i + 1) % pts.Count];
                float scale = MathF.Max(1e-12f, (b - a).Length() * (c - b).Length());
                if (MathF.Abs(Cross(b - a, c - b)) / scale < 1e-5f && Vector2.Dot(b - a, c - b) > 0)
                {
                    pts.RemoveAt(i);
                    changed = true;
                    i--;
                }
            }
        }
        return pts;
    }

    private static bool CrossesItself(List<Vector2> p)
    {
        int n = p.Count;
        for (int i = 0; i < n; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % n];
            for (int j = i + 1; j < n; j++)
            {
                if (j == i || (j + 1) % n == i || (i + 1) % n == j) continue; // neighbouring edges share a corner
                if (SegmentsTouch(a, b, p[j], p[(j + 1) % n])) return true;
            }
        }
        return false;
    }

    private static bool SegmentsTouch(Vector2 p1, Vector2 p2, Vector2 q1, Vector2 q2)
    {
        float d1 = Cross(q2 - q1, p1 - q1), d2 = Cross(q2 - q1, p2 - q1);
        float d3 = Cross(p2 - p1, q1 - p1), d4 = Cross(p2 - p1, q2 - p1);
        if (((d1 > Eps && d2 < -Eps) || (d1 < -Eps && d2 > Eps)) && ((d3 > Eps && d4 < -Eps) || (d3 < -Eps && d4 > Eps))) return true;
        return (MathF.Abs(d1) <= Eps && OnSegment(q1, q2, p1)) || (MathF.Abs(d2) <= Eps && OnSegment(q1, q2, p2))
            || (MathF.Abs(d3) <= Eps && OnSegment(p1, p2, q1)) || (MathF.Abs(d4) <= Eps && OnSegment(p1, p2, q2));
    }

    private static bool OnSegment(Vector2 a, Vector2 b, Vector2 p) =>
        p.X >= MathF.Min(a.X, b.X) - Eps && p.X <= MathF.Max(a.X, b.X) + Eps && p.Y >= MathF.Min(a.Y, b.Y) - Eps && p.Y <= MathF.Max(a.Y, b.Y) + Eps;

    /// <summary>Ear clipping of a counter-clockwise simple polygon. Null when no ear can be found (bad input).</summary>
    private static List<List<Vector2>>? Triangulate(List<Vector2> pts)
    {
        var idx = Enumerable.Range(0, pts.Count).ToList();
        var tris = new List<List<Vector2>>(pts.Count - 2);
        int guard = pts.Count * pts.Count + 10;
        while (idx.Count > 3)
        {
            if (guard-- <= 0) return null;
            bool clipped = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int ia = idx[(i + idx.Count - 1) % idx.Count], ib = idx[i], ic = idx[(i + 1) % idx.Count];
                Vector2 a = pts[ia], b = pts[ib], c = pts[ic];
                if (Cross(b - a, c - b) <= Eps) continue; // a dent (or flat) corner is not an ear
                bool empty = true;
                foreach (var k in idx)
                {
                    if (k == ia || k == ib || k == ic) continue;
                    if (InTriangle(pts[k], a, b, c)) { empty = false; break; }
                }
                if (!empty) continue;
                tris.Add([a, b, c]);
                idx.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) return null;
        }
        if (Cross(pts[idx[1]] - pts[idx[0]], pts[idx[2]] - pts[idx[1]]) > Eps)
            tris.Add([pts[idx[0]], pts[idx[1]], pts[idx[2]]]);
        return tris;
    }

    private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
        Cross(b - a, p - a) >= -Eps && Cross(c - b, p - b) >= -Eps && Cross(a - c, p - c) >= -Eps;

    /// <summary>Joins neighbouring pieces while the joined piece stays convex and small enough.</summary>
    private static List<Vector2[]> Merge(List<List<Vector2>> polys)
    {
        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < polys.Count && !merged; i++)
            {
                var p = polys[i];
                for (int e = 0; e < p.Count && !merged; e++)
                {
                    var a = p[e];
                    var b = p[(e + 1) % p.Count];
                    for (int j = 0; j < polys.Count && !merged; j++)
                    {
                        if (j == i) continue;
                        var q = polys[j];
                        int f = -1;
                        for (int k = 0; k < q.Count; k++)
                            if (q[k] == b && q[(k + 1) % q.Count] == a) { f = k; break; }
                        if (f < 0) continue;
                        // p walked from b around to a, then q's corners strictly between a and b.
                        var joined = new List<Vector2>(p.Count + q.Count - 2);
                        for (int k = 0; k < p.Count; k++) joined.Add(p[(e + 1 + k) % p.Count]);
                        for (int k = 2; k < q.Count; k++) joined.Add(q[(f + k) % q.Count]);
                        RemoveStraight(joined);
                        if (joined.Count > PolygonPieces2D.MaxPieceVertices || !IsConvex(joined)) continue;
                        polys[i] = joined;
                        polys.RemoveAt(j);
                        merged = true;
                    }
                }
            }
        }
        return polys.Select(p => p.ToArray()).ToList();
    }

    private static void RemoveStraight(List<Vector2> p)
    {
        for (int i = 0; i < p.Count && p.Count > 3; i++)
        {
            var a = p[(i + p.Count - 1) % p.Count];
            var c = p[(i + 1) % p.Count];
            if (MathF.Abs(Cross(p[i] - a, c - p[i])) <= Eps && Vector2.Dot(p[i] - a, c - p[i]) > 0)
            {
                p.RemoveAt(i);
                i--;
            }
        }
    }

    private static bool IsConvex(List<Vector2> p)
    {
        for (int i = 0; i < p.Count; i++)
            if (Cross(p[(i + 1) % p.Count] - p[i], p[(i + 2) % p.Count] - p[(i + 1) % p.Count]) <= Eps) return false;
        return true;
    }
}
