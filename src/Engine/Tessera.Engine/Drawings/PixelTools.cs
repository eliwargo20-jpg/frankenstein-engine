using System.Numerics;

namespace Tessera.Drawings;

/// <summary>How a brush paints.</summary>
/// <param name="Color">The paint. The eraser doesn't use it.</param>
/// <param name="Size">Width in pixels.</param>
/// <param name="Hardness">1 has a sharp edge, 0 fades out from the middle.</param>
/// <param name="Opacity">How strong one stroke is at most, 0 to 1.</param>
/// <param name="Erase">Takes paint away.</param>
/// <param name="Crisp">Only whole pixels, without soft edges, for pixel art.</param>
public sealed record PixelBrush(Rgba Color, float Size = 1, float Hardness = 1, float Opacity = 1, bool Erase = false, bool Crisp = false);

/// <summary>
/// One stroke of a brush, from pressing to letting go. Overlapping dabs of one stroke don't add up, so a half transparent stroke stays even.
/// It starts from the picture as it was, which it needs until the end.
/// </summary>
public sealed class PixelStroke(PixelImage target, PixelBrush brush, PixelMask? limit = null)
{
    private readonly PixelImage _before = target.Clone();
    private readonly Dictionary<int, float> _cover = new();
    private Vector2? _last;
    private float _rest;

    /// <summary>Paints from the last point to this one. Positions are in pixels; 0.5, 0.5 is the middle of the first pixel.</summary>
    public void To(Vector2 p)
    {
        if (brush.Crisp) { CrispTo(p); return; }
        float step = Math.Max(0.5f, brush.Size * 0.12f);
        if (_last is not { } from) { Dab(p); _last = p; return; }
        float length = Vector2.Distance(from, p);
        for (float at = step - _rest; at <= length; at += step) Dab(Vector2.Lerp(from, p, at / length));
        _rest = (_rest + length) % step;
        _last = p;
    }

    private void CrispTo(Vector2 p)
    {
        var from = _last ?? p;
        foreach (var (x, y) in PixelTools.Line((int)MathF.Floor(from.X), (int)MathF.Floor(from.Y), (int)MathF.Floor(p.X), (int)MathF.Floor(p.Y))) CrispDab(x, y);
        _last = p;
    }

    private void CrispDab(int cx, int cy)
    {
        int size = Math.Max(1, (int)MathF.Round(brush.Size)), l = cx - (size - 1) / 2, t = cy - (size - 1) / 2;
        float r = size / 2f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
            if (size < 3 || Vector2.DistanceSquared(new(x + 0.5f, y + 0.5f), new(r, r)) <= r * r) Paint(l + x, t + y, 1);
    }

    private void Dab(Vector2 c)
    {
        float r = Math.Max(0.5f, brush.Size / 2), soft = Math.Max(1, r * (1 - Math.Clamp(brush.Hardness, 0, 1)));
        for (int y = (int)MathF.Floor(c.Y - r - 1); y <= c.Y + r + 1; y++)
        for (int x = (int)MathF.Floor(c.X - r - 1); x <= c.X + r + 1; x++)
        {
            float edge = (r + 0.5f - Vector2.Distance(new(x + 0.5f, y + 0.5f), c)) / soft;
            if (edge > 0) Paint(x, y, edge >= 1 ? 1 : edge * edge * (3 - 2 * edge));
        }
    }

    private void Paint(int x, int y, float cover)
    {
        if (!target.Contains(x, y) || limit is not null && !limit[x, y]) return;
        int key = y * target.Width + x;
        if (_cover.TryGetValue(key, out var was) && was >= cover) return;
        _cover[key] = cover;
        var old = _before[x, y];
        cover *= Math.Clamp(brush.Opacity, 0, 1);
        target[x, y] = brush.Erase ? old with { A = (byte)MathF.Round(old.A * (1 - cover)) } : brush.Color.Over(old, cover);
    }
}

/// <summary>Which pixels are selected.</summary>
public sealed class PixelMask(int width, int height)
{
    private readonly bool[] _on = new bool[width * height];
    public int Width => width;
    public int Height => height;

    public bool this[int x, int y]
    {
        get => (uint)x < (uint)width && (uint)y < (uint)height && _on[y * width + x];
        set { if ((uint)x < (uint)width && (uint)y < (uint)height) _on[y * width + x] = value; }
    }

    public static PixelMask Of(PixelBox box, int width, int height)
    {
        var mask = new PixelMask(width, height);
        box = box.Inside(width, height);
        for (int y = box.Y; y < box.Bottom; y++) Array.Fill(mask._on, true, y * width + box.X, box.Width);
        return mask;
    }

    /// <summary>Everything inside an outline drawn by hand.</summary>
    public static PixelMask Inside(IReadOnlyList<Vector2> outline, int width, int height)
    {
        var mask = new PixelMask(width, height);
        var crossings = new List<float>();
        for (int y = 0; y < height; y++)
        {
            crossings.Clear();
            float cy = y + 0.5f;
            for (int i = 0; i < outline.Count; i++)
            {
                Vector2 a = outline[i], b = outline[(i + 1) % outline.Count];
                if (a.Y <= cy != b.Y <= cy) crossings.Add(a.X + (cy - a.Y) / (b.Y - a.Y) * (b.X - a.X));
            }
            crossings.Sort();
            for (int i = 0; i + 1 < crossings.Count; i += 2)
                for (int x = Math.Max(0, (int)MathF.Ceiling(crossings[i] - 0.5f)); x < width && x + 0.5f <= crossings[i + 1]; x++) mask._on[y * width + x] = true;
        }
        return mask;
    }

    /// <summary>The smallest rectangle around the selected pixels, or null when there are none.</summary>
    public PixelBox? Bounds()
    {
        int l = int.MaxValue, t = int.MaxValue, r = -1, b = -1;
        for (int i = 0; i < _on.Length; i++)
            if (_on[i]) (l, t, r, b) = (Math.Min(l, i % width), Math.Min(t, i / width), Math.Max(r, i % width), Math.Max(b, i / width));
        return r < 0 ? null : new PixelBox(l, t, r - l + 1, b - t + 1);
    }
}

/// <summary>Changes to pixels that need no brush.</summary>
public static class PixelTools
{
    /// <summary>The pixels of a straight line, one for each step, both ends included.</summary>
    public static IEnumerable<(int X, int Y)> Line(int x0, int y0, int x1, int y1)
    {
        int dx = Math.Abs(x1 - x0), dy = -Math.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, error = dx + dy;
        while (true)
        {
            yield return (x0, y0);
            if (x0 == x1 && y0 == y1) yield break;
            int twice = 2 * error;
            if (twice >= dy) { error += dy; x0 += sx; }
            if (twice <= dx) { error += dx; y0 += sy; }
        }
    }

    /// <summary>The pixels a paint bucket reaches: those like the clicked one, touching it or everywhere.</summary>
    public static PixelMask Alike(PixelImage image, int x, int y, int tolerance, bool everywhere)
    {
        var mask = new PixelMask(image.Width, image.Height);
        if (!image.Contains(x, y)) return mask;
        var from = image[x, y];
        bool Fits(int px, int py) => image[px, py].Difference(from) <= tolerance;
        if (everywhere)
        {
            for (int py = 0; py < image.Height; py++) for (int px = 0; px < image.Width; px++) if (Fits(px, py)) mask[px, py] = true;
            return mask;
        }
        // Whole runs of pixels at a time, so a big area needs few steps.
        var open = new Stack<(int X, int Y)>();
        open.Push((x, y));
        while (open.TryPop(out var p))
        {
            if (mask[p.X, p.Y] || !Fits(p.X, p.Y)) continue;
            int l = p.X, r = p.X;
            while (l > 0 && !mask[l - 1, p.Y] && Fits(l - 1, p.Y)) l--;
            while (r < image.Width - 1 && !mask[r + 1, p.Y] && Fits(r + 1, p.Y)) r++;
            for (int px = l; px <= r; px++) mask[px, p.Y] = true;
            for (int side = -1; side <= 1; side += 2)
            {
                int py = p.Y + side;
                if ((uint)py >= (uint)image.Height) continue;
                bool inRun = false;
                for (int px = l; px <= r; px++)
                {
                    bool fits = !mask[px, py] && Fits(px, py);
                    if (fits && !inRun) open.Push((px, py));
                    inRun = fits;
                }
            }
        }
        return mask;
    }

    /// <summary>Fills like a paint bucket. Colors that differ by up to <paramref name="tolerance"/> (0 to 255) count as the same.</summary>
    public static void Fill(PixelImage image, int x, int y, Rgba color, int tolerance = 0, bool everywhere = false, PixelMask? limit = null)
    {
        if (limit is not null && !limit[x, y]) return;
        var mask = Alike(image, x, y, tolerance, everywhere);
        if (mask.Bounds() is not { } b) return;
        for (int py = b.Y; py < b.Bottom; py++)
        for (int px = b.X; px < b.Right; px++)
            if (mask[px, py] && (limit is null || limit[px, py])) image[px, py] = color;
    }

    /// <summary>Takes the selected pixels out of a picture and gives them back as a picture of the size of their bounds.</summary>
    public static PixelImage Cut(PixelImage image, PixelMask mask, bool keep = false)
    {
        var b = mask.Bounds() ?? new PixelBox(0, 0, 1, 1);
        var part = new PixelImage(b.Width, b.Height);
        for (int y = b.Y; y < b.Bottom; y++)
        for (int x = b.X; x < b.Right; x++)
        {
            if (!mask[x, y]) continue;
            part[x - b.X, y - b.Y] = image[x, y];
            if (!keep) image[x, y] = default;
        }
        return part;
    }

    /// <summary>Lays a picture over another one.</summary>
    public static void Paste(PixelImage image, PixelImage part, int left, int top)
    {
        for (int y = 0; y < part.Height; y++)
        for (int x = 0; x < part.Width; x++)
            if (part[x, y] is { A: > 0 } c && image.Contains(left + x, top + y)) image[left + x, top + y] = c.Over(image[left + x, top + y]);
    }

    public static PixelImage Flip(PixelImage image, bool horizontal)
    {
        var made = new PixelImage(image.Width, image.Height);
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            if (image[x, y] is { A: > 0 } c) made[horizontal ? image.Width - 1 - x : x, horizontal ? y : image.Height - 1 - y] = c;
        return made;
    }

    /// <summary>Turns a picture a quarter to the right. Its width and height change places.</summary>
    public static PixelImage Turn(PixelImage image)
    {
        var made = new PixelImage(image.Height, image.Width);
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            if (image[x, y] is { A: > 0 } c) made[image.Height - 1 - y, x] = c;
        return made;
    }
}
