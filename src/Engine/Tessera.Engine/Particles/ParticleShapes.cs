using Tessera.Rendering2D;

namespace Tessera.Particles;

/// <summary>The particle pictures that come with the engine, so an effect looks right before any image is imported.</summary>
public enum ParticleShape { SoftCircle, Circle, Square, Ring, Star, Spark, Smoke, Leaf, Slash, Flame, Bolt, Snowflake }

/// <summary>
/// Draws the built-in particle pictures into one small image, so all of them render from a single texture. The renderer and
/// the editor upload <see cref="Pixels"/> under the texture id <see cref="TextureId"/>.
/// </summary>
public static class ParticleShapes
{
    /// <summary>Not a valid asset id, so it can never clash with one.</summary>
    public const string TextureId = "builtin:particles";
    public const int Cell = 64, Columns = 4, Rows = 3, Width = Cell * Columns, Height = Cell * Rows;

    private static readonly Lazy<byte[]> Image = new(Build);

    /// <summary>RGBA pixels, top row first, color not multiplied by opacity.</summary>
    public static byte[] Pixels => Image.Value;

    public static PixelRect RectOf(ParticleShape shape)
    {
        int i = Math.Clamp((int)shape, 0, Columns * Rows - 1);
        return new PixelRect(i % Columns * Cell, i / Columns * Cell, Cell, Cell);
    }

    private static byte[] Build()
    {
        var px = new byte[Width * Height * 4];
        foreach (var shape in Enum.GetValues<ParticleShape>())
        {
            var r = RectOf(shape);
            for (int y = 0; y < Cell; y++)
                for (int x = 0; x < Cell; x++)
                {
                    // 4 samples per pixel keep hard edges smooth.
                    float alpha = 0, shade = 0;
                    for (int s = 0; s < 4; s++)
                    {
                        float u = (x + 0.25f + 0.5f * (s & 1)) / Cell * 2 - 1, v = 1 - (y + 0.25f + 0.5f * (s >> 1)) / Cell * 2;
                        var (a, l) = Sample(shape, u * 1.04f, v * 1.04f);
                        alpha += Math.Clamp(a, 0, 1);
                        shade += l;
                    }
                    int o = ((r.Y + y) * Width + r.X + x) * 4;
                    px[o] = px[o + 1] = px[o + 2] = (byte)(255 * Math.Clamp(shade / 4, 0, 1));
                    px[o + 3] = (byte)(255 * alpha / 4);
                }
        }
        return px;
    }

    private static (float Alpha, float Light) Sample(ParticleShape shape, float x, float y)
    {
        float r = MathF.Sqrt(x * x + y * y);
        switch (shape)
        {
            case ParticleShape.SoftCircle: { float f = Math.Clamp(1 - r, 0, 1); return (f * f * (3 - 2 * f), 1); }
            case ParticleShape.Circle: return (In(0.96f - r), 1);
            case ParticleShape.Square: return (Math.Max(Math.Abs(x), Math.Abs(y)) < 0.98f ? 1 : 0, 1);
            case ParticleShape.Ring: return (1 - MathF.Abs(r - 0.8f) / 0.16f, 1);
            case ParticleShape.Star: return ((1 - (MathF.Sqrt(MathF.Abs(x)) + MathF.Sqrt(MathF.Abs(y)))) * 5 + Math.Clamp(1 - r * 3, 0, 1), 1);
            case ParticleShape.Spark: { float w = 0.34f * (1 - x * x); return (w <= 0 ? 0 : (1 - MathF.Abs(y) / w) * 1.6f, 1); }
            case ParticleShape.Smoke:
            {
                float n = Noise(x * 2.2f + 7, y * 2.2f + 3) * 0.6f + Noise(x * 4.7f + 1, y * 4.7f + 9) * 0.4f;
                float f = Math.Clamp((1 - r) * 1.7f, 0, 1);
                return (f * f * (3 - 2 * f) * Math.Clamp(0.25f + n * 1.1f, 0, 1), 0.82f + 0.18f * n);
            }
            case ParticleShape.Leaf:
            {
                float w = 0.46f * (1 - x * x) * (1 - 0.25f * x);
                return (In(w - MathF.Abs(y)), MathF.Abs(y) < 0.035f ? 0.72f : 1);
            }
            case ParticleShape.Slash:
            {
                float inner = MathF.Sqrt((x + 0.42f) * (x + 0.42f) + y * y);
                return (In(0.97f - r) * Math.Clamp((inner - 0.86f) * 5, 0, 1), 1);
            }
            case ParticleShape.Flame:
            {
                float h = (y + 0.95f) / 1.9f; // 0 at the bottom, 1 at the tip
                if (h is < 0 or > 1) return (0, 1);
                float w = 0.62f * MathF.Sqrt(Math.Clamp(h * 3.2f, 0, 1)) * (1 - h * h);
                return (w <= 0 ? 0 : (1 - MathF.Abs(x) / w) * 2.2f, 1);
            }
            case ParticleShape.Bolt:
            {
                float d = Math.Min(Segment(x, y, 0.25f, 1, -0.28f, 0.12f), Math.Min(Segment(x, y, -0.28f, 0.12f, 0.26f, 0.02f), Segment(x, y, 0.26f, 0.02f, -0.2f, -1)));
                return (1.25f - d / 0.11f, 1);
            }
            case ParticleShape.Snowflake:
            {
                float best = 9;
                for (int i = 0; i < 6; i++)
                {
                    var (s, c) = MathF.SinCos(i * MathF.PI / 3);
                    float u = x * c + y * s, v = MathF.Abs(-x * s + y * c);
                    best = Math.Min(best, Math.Min(Segment(u, v, 0, 0, 0.92f, 0), Segment(u, v, 0.5f, 0, 0.74f, 0.24f)));
                }
                return (1.3f - best / 0.07f, 1);
            }
        }
        return (0, 1);
    }

    private static float In(float distance) => distance > 0 ? 1 : 0;

    private static float Segment(float x, float y, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax, dy = by - ay, t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy), 0, 1);
        return MathF.Sqrt((x - ax - dx * t) * (x - ax - dx * t) + (y - ay - dy * t) * (y - ay - dy * t));
    }

    /// <summary>Smooth noise from 0 to 1. Also drives the "Turbulence" force.</summary>
    internal static float Noise(float x, float y)
    {
        float fx = MathF.Floor(x), fy = MathF.Floor(y);
        int ix = (int)fx, iy = (int)fy;
        float u = x - fx, v = y - fy;
        u = u * u * (3 - 2 * u); v = v * v * (3 - 2 * v);
        float a = Hash(ix, iy), b = Hash(ix + 1, iy), c = Hash(ix, iy + 1), d = Hash(ix + 1, iy + 1);
        return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
    }

    private static float Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)x * 374761393u + (uint)y * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
