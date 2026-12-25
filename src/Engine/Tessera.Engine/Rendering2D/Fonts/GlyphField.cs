using System.Numerics;

namespace Tessera.Rendering2D;

/// <summary>
/// Turns an outline into a small picture of distances to its edge (128 = the edge, higher = inside), which stays sharp at any size.
/// Parts of a letter may overlap: lines that lie inside the letter don't count as an edge.
/// </summary>
internal static class GlyphField
{
    /// <param name="rings">Closed outlines in pixels, y up.</param>
    /// <param name="left">Left edge of the picture.</param>
    /// <param name="top">Top edge of the picture.</param>
    public static byte[] Make(IReadOnlyList<Vector2[]> rings, int left, int top, int width, int height, float spread)
    {
        var all = new List<(Vector2 A, Vector2 B)>();
        foreach (var ring in rings)
            for (int i = 0; i < ring.Length; i++) all.Add((ring[i], ring[(i + 1) % ring.Length]));
        var edge = Edges(all);
        var pixels = new byte[width * height];
        var crossings = new List<(float X, int Way)>();
        for (int row = 0; row < height; row++)
        {
            float y = top - row - 0.5f;
            Cross(all, y, crossings);
            int next = 0, winding = 0;
            for (int col = 0; col < width; col++)
            {
                var p = new Vector2(left + col + 0.5f, y);
                while (next < crossings.Count && crossings[next].X <= p.X) winding += crossings[next++].Way;
                float best = spread * spread;
                foreach (var (a, b) in edge) best = MathF.Min(best, Distance2(p, a, b));
                float d = MathF.Sqrt(best);
                pixels[row * width + col] = (byte)Math.Clamp(MathF.Round(128 + (winding != 0 ? d : -d) / spread * 127), 0, 255);
            }
        }
        return pixels;
    }

    private static float Distance2(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.DistanceSquared(p, a + ab * t);
    }

    private static void Cross(List<(Vector2 A, Vector2 B)> lines, float y, List<(float X, int Way)> into)
    {
        into.Clear();
        foreach (var (a, b) in lines)
            if (a.Y <= y != b.Y <= y) into.Add((a.X + (y - a.Y) / (b.Y - a.Y) * (b.X - a.X), a.Y < b.Y ? 1 : -1));
        into.Sort((x, z) => x.X.CompareTo(z.X));
    }

    /// <summary>The lines around the letter, without those inside it. Lines are cut where they meet, so each piece is inside or not.</summary>
    private static List<(Vector2 A, Vector2 B)> Edges(List<(Vector2 A, Vector2 B)> all)
    {
        var cuts = new List<float>?[all.Count];
        bool any = false;
        for (int i = 0; i < all.Count; i++)
            for (int j = i + 1; j < all.Count; j++)
            {
                var (a, b) = all[i];
                var (c, d) = all[j];
                if (MathF.Max(a.X, b.X) < MathF.Min(c.X, d.X) || MathF.Max(c.X, d.X) < MathF.Min(a.X, b.X)
                    || MathF.Max(a.Y, b.Y) < MathF.Min(c.Y, d.Y) || MathF.Max(c.Y, d.Y) < MathF.Min(a.Y, b.Y)) continue;
                if (b == c || d == a) continue; // neighbours
                Vector2 r = b - a, s = d - c;
                float cross = r.X * s.Y - r.Y * s.X;
                if (MathF.Abs(cross) < 1e-6f) continue;
                const float e = 1e-4f;
                float t = ((c - a).X * s.Y - (c - a).Y * s.X) / cross, u = ((c - a).X * r.Y - (c - a).Y * r.X) / cross;
                if (t is < -e or > 1 + e || u is < -e or > 1 + e) continue;
                any = true;
                if (t is > e and < 1 - e) (cuts[i] ??= []).Add(t);
                if (u is > e and < 1 - e) (cuts[j] ??= []).Add(u);
            }
        if (!any) return all;

        var kept = new List<(Vector2, Vector2)>();
        for (int i = 0; i < all.Count; i++)
        {
            var (a, b) = all[i];
            var at = cuts[i] ?? [];
            at.Sort();
            at.Add(1);
            var from = a;
            foreach (float t in at)
            {
                var to = t >= 1 ? b : Vector2.Lerp(a, b, t);
                if (Vector2.DistanceSquared(from, to) < 1e-8f) continue;
                var side = Vector2.Normalize(new Vector2(to.Y - from.Y, from.X - to.X)) * 0.01f;
                var middle = (from + to) / 2;
                if (IsInside(all, middle + side) != IsInside(all, middle - side)) kept.Add((from, to));
                from = to;
            }
        }
        return kept;
    }

    private static bool IsInside(List<(Vector2 A, Vector2 B)> lines, Vector2 p)
    {
        int w = 0;
        foreach (var (a, b) in lines)
            if (a.Y <= p.Y != b.Y <= p.Y && a.X + (p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X) <= p.X) w += a.Y < b.Y ? 1 : -1;
        return w != 0;
    }
}
