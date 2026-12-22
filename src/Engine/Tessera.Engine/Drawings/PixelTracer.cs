using System.Numerics;

namespace Tessera.Drawings;

/// <summary>Turns pixels into shapes: finds the areas of each color and draws a line around them.</summary>
public static class PixelTracer
{
    /// <summary>Traces a picture into at most <paramref name="colors"/> shapes, the biggest at the back.</summary>
    /// <param name="image">The picture. Pixels that are less than half solid are left out.</param>
    /// <param name="colors">Most colors to use. Others become the closest of them.</param>
    /// <param name="smooth">Round lines, for drawings. Off keeps the corners of every pixel, for pixel art.</param>
    public static List<DrawItem> Trace(PixelImage image, int colors = 12, bool smooth = true)
    {
        int width = image.Width, height = image.Height;
        // The most used colors, counting similar ones together.
        var counts = new Dictionary<int, (long R, long G, long B, int Count)>();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (image[x, y] is not { A: >= 128 } c) continue;
            int bin = c.R >> 4 << 8 | c.G >> 4 << 4 | c.B >> 4;
            var t = counts.GetValueOrDefault(bin);
            counts[bin] = (t.R + c.R, t.G + c.G, t.B + c.B, t.Count + 1);
        }
        var palette = new List<Rgba>();
        foreach (var t in counts.Values.OrderByDescending(t => t.Count))
        {
            var c = new Rgba((byte)(t.R / t.Count), (byte)(t.G / t.Count), (byte)(t.B / t.Count));
            if (palette.All(p => p.Difference(c) > 24)) palette.Add(c);
            if (palette.Count >= Math.Max(1, colors)) break;
        }
        var nearest = new Dictionary<Rgba, int>();
        var area = new int[width * height]; // which color each pixel gets, from 1; 0 is nothing
        var sizes = new int[palette.Count + 1];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (image[x, y] is not { A: >= 128 } c) continue;
            c = c with { A = 255 };
            if (!nearest.TryGetValue(c, out var at)) nearest[c] = at = 1 + Enumerable.Range(0, palette.Count).MinBy(i => Distance(palette[i], c));
            area[y * width + x] = at;
            sizes[at]++;
        }
        return Enumerable.Range(1, palette.Count).Where(i => sizes[i] > 0).OrderByDescending(i => sizes[i]).Select(i =>
        {
            var color = palette[i - 1];
            var item = new DrawPathItem(Loops(area, width, height, i).Select(l => smooth ? DrawMath.Smooth(l, 0.75f, true) : new DrawContour(true, Corners(l).Select(p => new DrawNode(p)))).Where(c => c.Nodes.Count > 2))
            {
                Fill = DrawPaint.Solid(color),
                // A thin line of the same color closes the gaps between areas that smooth lines leave.
                Stroke = smooth ? new DrawStroke(color, 0.6f) : DrawStroke.None,
            };
            return (DrawItem)item;
        }).Where(i => ((DrawPathItem)i).Contours.Count > 0).ToList();
    }

    private static int Distance(Rgba a, Rgba b) => (a.R - b.R) * (a.R - b.R) + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B);

    /// <summary>The closed lines around all pixels with this number. Holes are lines of their own.</summary>
    private static IEnumerable<List<Vector2>> Loops(int[] area, int width, int height, int number)
    {
        bool In(int x, int y) => (uint)x < (uint)width && (uint)y < (uint)height && area[y * width + x] == number;
        // Edges between inside and outside, always with the inside on the right.
        var edges = new Dictionary<(int X, int Y), List<(int X, int Y)>>();
        void Add(int x0, int y0, int x1, int y1)
        {
            if (!edges.TryGetValue((x0, y0), out var list)) edges[(x0, y0)] = list = new(1);
            list.Add((x1, y1));
        }
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (!In(x, y)) continue;
            if (!In(x, y - 1)) Add(x, y, x + 1, y);
            if (!In(x + 1, y)) Add(x + 1, y, x + 1, y + 1);
            if (!In(x, y + 1)) Add(x + 1, y + 1, x, y + 1);
            if (!In(x - 1, y)) Add(x, y + 1, x, y);
        }
        foreach (var start in edges.Keys.ToList())
            while (edges.TryGetValue(start, out var first) && first.Count > 0)
            {
                var loop = new List<Vector2>();
                var at = start;
                (int X, int Y) direction = default;
                do
                {
                    loop.Add(new(at.X, at.Y));
                    var next = edges[at];
                    // Where two areas touch at a corner, turn right, so they stay apart.
                    int pick = next.Count == 1 || direction == default ? 0 : Math.Max(0, next.FindIndex(n => (n.X - at.X, n.Y - at.Y) == (-direction.Y, direction.X)));
                    var to = next[pick];
                    next.RemoveAt(pick);
                    direction = (to.X - at.X, to.Y - at.Y);
                    at = to;
                } while (at != start);
                yield return loop;
            }
    }

    /// <summary>Only the points where the line turns.</summary>
    private static IEnumerable<Vector2> Corners(List<Vector2> loop)
    {
        for (int i = 0; i < loop.Count; i++)
        {
            Vector2 before = loop[(i + loop.Count - 1) % loop.Count], after = loop[(i + 1) % loop.Count];
            if (loop[i] - before != after - loop[i]) yield return loop[i];
        }
    }
}
