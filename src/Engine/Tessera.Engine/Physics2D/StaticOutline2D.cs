using System.Numerics;

namespace Tessera.Physics2D;

/// <summary>An axis-aligned static box to merge. Boxes with the same <see cref="Group"/> may share a straight segment.</summary>
public readonly record struct OutlineBox(Vector2 Min, Vector2 Max, int Group);

/// <summary>
/// One closed outline around solid boxes, counter-clockwise (solid on the left of every segment).
/// <see cref="SegmentBoxes"/>[i] is the index of the box that segment <c>Points[i] → Points[i+1]</c> belongs to.
/// </summary>
public sealed class OutlineLoop
{
    /// <summary>The corners, counter-clockwise around solid ground (clockwise around a hole).</summary>
    public List<Vector2> Points { get; } = new();

    /// <summary>For each segment, the index (into the input list) of the box it lies on.</summary>
    public List<int> SegmentBoxes { get; } = new();
}

/// <summary>
/// Merges touching axis-aligned boxes (tiles, walls, floors) into closed outlines. A body sliding along one outline
/// never catches on the seams between the boxes it was made of, which separate boxes cannot promise.
/// </summary>
public static class StaticOutline2D
{
    /// <summary>
    /// Builds the outlines of the union of <paramref name="boxes"/>. Boxes that touch or overlap form one shape; boxes
    /// that touch nothing get their own rectangle. A group of boxes too large to merge comes back as <paramref name="unmerged"/>.
    /// </summary>
    /// <param name="boxes">The boxes; empty or non-finite boxes are skipped.</param>
    /// <param name="unmerged">Indexes of boxes that were not merged (they should be used as plain boxes).</param>
    /// <param name="tolerance">Coordinates closer than this are treated as equal (so neighbouring tiles share an edge).</param>
    /// <param name="maxCells">Largest merge grid for one group of boxes; bigger groups are left unmerged.</param>
    public static List<OutlineLoop> Build(IReadOnlyList<OutlineBox> boxes, List<int> unmerged, float tolerance = 1e-4f, int maxCells = 4_000_000)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        ArgumentNullException.ThrowIfNull(unmerged);
        var loops = new List<OutlineLoop>();
        var valid = new List<int>(boxes.Count);
        for (int i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            if (Finite(b.Min) && Finite(b.Max) && b.Max.X - b.Min.X > tolerance && b.Max.Y - b.Min.Y > tolerance) valid.Add(i);
        }
        foreach (var cluster in Clusters(boxes, valid, tolerance))
        {
            if (cluster.Count == 1)
            {
                loops.Add(Rectangle(boxes[cluster[0]], cluster[0]));
                continue;
            }
            if (!MergeCluster(boxes, cluster, tolerance, maxCells, loops)) unmerged.AddRange(cluster);
        }
        return loops;
    }

    private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    private static OutlineLoop Rectangle(OutlineBox b, int index)
    {
        var loop = new OutlineLoop();
        loop.Points.Add(b.Min);
        loop.Points.Add(new Vector2(b.Max.X, b.Min.Y));
        loop.Points.Add(b.Max);
        loop.Points.Add(new Vector2(b.Min.X, b.Max.Y));
        for (int i = 0; i < 4; i++) loop.SegmentBoxes.Add(index);
        return loop;
    }

    // ---------------------------------------------------------------------------------------------- clustering

    private static List<List<int>> Clusters(IReadOnlyList<OutlineBox> boxes, List<int> valid, float tol)
    {
        var parent = new Dictionary<int, int>(valid.Count);
        foreach (var i in valid) parent[i] = i;
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }

        // Sweep along x: a box only needs testing against boxes whose x range is still open.
        var order = valid.ToArray();
        Array.Sort(order, (a, b) => boxes[a].Min.X.CompareTo(boxes[b].Min.X));
        var active = new List<int>();
        foreach (var i in order)
        {
            var bi = boxes[i];
            active.RemoveAll(j => boxes[j].Max.X < bi.Min.X - tol);
            foreach (var j in active)
            {
                var bj = boxes[j];
                if (bj.Max.Y < bi.Min.Y - tol || bj.Min.Y > bi.Max.Y + tol) continue;
                int ri = Find(i), rj = Find(j);
                if (ri != rj) parent[ri] = rj;
            }
            active.Add(i);
        }

        var groups = new Dictionary<int, List<int>>();
        var result = new List<List<int>>();
        foreach (var i in valid) // input order, so results are deterministic
        {
            int r = Find(i);
            if (!groups.TryGetValue(r, out var list)) { list = new List<int>(); groups[r] = list; result.Add(list); }
            list.Add(i);
        }
        return result;
    }

    // ---------------------------------------------------------------------------------------------- merging

    private static List<float> Coordinates(IEnumerable<float> values, float tol)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var unique = new List<float>(sorted.Count);
        foreach (var v in sorted)
            if (unique.Count == 0 || v - unique[^1] > tol) unique.Add(v);
        return unique;
    }

    private static int IndexOf(List<float> coords, float v, float tol)
    {
        int lo = 0, hi = coords.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (coords[mid] < v - tol) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private readonly record struct Edge(int Sx, int Sy, int Ex, int Ey, int Box);

    private static bool MergeCluster(IReadOnlyList<OutlineBox> boxes, List<int> cluster, float tol, int maxCells, List<OutlineLoop> loops)
    {
        var xs = Coordinates(cluster.SelectMany(i => new[] { boxes[i].Min.X, boxes[i].Max.X }), tol);
        var ys = Coordinates(cluster.SelectMany(i => new[] { boxes[i].Min.Y, boxes[i].Max.Y }), tol);
        int nx = xs.Count - 1, ny = ys.Count - 1;
        if (nx <= 0 || ny <= 0 || (long)nx * ny > maxCells) return false;

        // Each grid cell remembers the first box that covers it.
        var owner = new int[nx * ny];
        Array.Fill(owner, -1);
        foreach (var i in cluster)
        {
            var b = boxes[i];
            int x0 = IndexOf(xs, b.Min.X, tol), x1 = IndexOf(xs, b.Max.X, tol);
            int y0 = IndexOf(ys, b.Min.Y, tol), y1 = IndexOf(ys, b.Max.Y, tol);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                    if (owner[y * nx + x] < 0) owner[y * nx + x] = i;
        }
        int Owner(int x, int y) => x < 0 || y < 0 || x >= nx || y >= ny ? -1 : owner[y * nx + x];

        // Boundary edges, directed so the solid cell is on the left (counter-clockwise around solid ground).
        var edges = new List<Edge>();
        for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
            {
                int o = owner[y * nx + x];
                if (o < 0) continue;
                if (Owner(x, y - 1) < 0) edges.Add(new Edge(x, y, x + 1, y, o));
                if (Owner(x + 1, y) < 0) edges.Add(new Edge(x + 1, y, x + 1, y + 1, o));
                if (Owner(x, y + 1) < 0) edges.Add(new Edge(x + 1, y + 1, x, y + 1, o));
                if (Owner(x - 1, y) < 0) edges.Add(new Edge(x, y + 1, x, y, o));
            }

        var starts = new Dictionary<long, List<int>>();
        for (int e = 0; e < edges.Count; e++)
        {
            long key = ((long)edges[e].Sx << 32) | (uint)edges[e].Sy;
            if (!starts.TryGetValue(key, out var list)) { list = new List<int>(2); starts[key] = list; }
            list.Add(e);
        }

        var used = new bool[edges.Count];
        var built = new List<OutlineLoop>();
        for (int first = 0; first < edges.Count; first++)
        {
            if (used[first]) continue;
            var corners = new List<(int X, int Y)>();
            var segBoxes = new List<int>();
            int cur = first;
            while (true)
            {
                used[cur] = true;
                var e = edges[cur];
                corners.Add((e.Sx, e.Sy));
                segBoxes.Add(e.Box);
                long key = ((long)e.Ex << 32) | (uint)e.Ey;
                int next = -1, bestRank = int.MaxValue;
                if (starts.TryGetValue(key, out var candidates))
                {
                    int dx = e.Ex - e.Sx, dy = e.Ey - e.Sy;
                    foreach (var c in candidates)
                    {
                        if (used[c] && c != first) continue;
                        var ce = edges[c];
                        int cx = ce.Ex - ce.Sx, cy = ce.Ey - ce.Sy;
                        int cross = dx * cy - dy * cx;
                        // Hug the solid: turn left first, then go straight, then turn right.
                        int rank = cross > 0 ? 0 : cross == 0 ? 1 : 2;
                        if (rank < bestRank) { bestRank = rank; next = c; }
                    }
                }
                if (next < 0) return false; // open boundary: should not happen, but never build a broken shape
                if (next == first) break;
                cur = next;
            }
            built.Add(Simplify(corners, segBoxes, xs, ys, boxes));
        }
        loops.AddRange(built);
        return true;
    }

    /// <summary>Drops corners in the middle of a straight run when both sides belong to the same group.</summary>
    private static OutlineLoop Simplify(List<(int X, int Y)> corners, List<int> segBoxes, List<float> xs, List<float> ys, IReadOnlyList<OutlineBox> boxes)
    {
        int n = corners.Count;
        var keep = new bool[n];
        for (int i = 0; i < n; i++)
        {
            int prev = (i - 1 + n) % n, next = (i + 1) % n;
            var a = corners[prev];
            var b = corners[i];
            var c = corners[next];
            int d1x = Math.Sign(b.X - a.X), d1y = Math.Sign(b.Y - a.Y);
            int d2x = Math.Sign(c.X - b.X), d2y = Math.Sign(c.Y - b.Y);
            bool straight = d1x == d2x && d1y == d2y;
            keep[i] = !straight || boxes[segBoxes[prev]].Group != boxes[segBoxes[i]].Group;
        }
        var loop = new OutlineLoop();
        // Start at a kept corner so each kept segment carries the box of its first piece.
        int start = Array.IndexOf(keep, true);
        if (start < 0) start = 0;
        for (int k = 0; k < n; k++)
        {
            int i = (start + k) % n;
            if (!keep[i]) continue;
            loop.Points.Add(new Vector2(xs[corners[i].X], ys[corners[i].Y]));
            loop.SegmentBoxes.Add(segBoxes[i]);
        }
        return loop;
    }
}
