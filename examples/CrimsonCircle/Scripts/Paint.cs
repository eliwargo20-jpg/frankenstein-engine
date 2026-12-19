using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>The white shapes in Assets/Art/shapes.png, in the order tools/make_art.py draws them.</summary>
public enum Shape
{
    Disc, Ring, ThickRing, Spikes, Hexagon, Triangle, Shield, Drop, Crescent, Diamond, Glow, Splat1, Splat2, Splat3, DashedRing,
    Dot, SmallGlow, SmallRing, Square, RuneStar, RuneWheel, BigSplat, Halo,
}

/// <summary>Colors of the game.</summary>
public static class Ink
{
    public static readonly Color Black = Color.Parse("#0C0C10"), Skin = Color.Parse("#FFC890"), Bone = Color.Parse("#F1E6CF"),
        Blood = Color.Parse("#B3122B"), Crimson = Color.Parse("#E8274B"), DarkBlood = Color.Parse("#6E0B1C"),
        Toxic = Color.Parse("#A8E63C"), Arcane = Color.Parse("#A56BFF"), Electric = Color.Parse("#6FD3FF"), Gold = Color.Parse("#FFC93C"),
        Fire = Color.Parse("#FF7A2A"), Ice = Color.Parse("#A9E8FF"), Shadow = Color.Parse("#5B3B8C"), Navy = Color.Parse("#141A2B"),
        Panel = Color.Parse("#10131CE8"), Grey = Color.Parse("#9AA3B5"), White = new(1, 1, 1);

    public static Color Of(DamageType type) => type switch
    {
        DamageType.Fire => Fire, DamageType.Ice => Ice, DamageType.Lightning => Electric, DamageType.Arcane => Arcane,
        DamageType.Blood => Crimson, DamageType.Poison => Toxic, DamageType.Shadow => Shadow, _ => Bone,
    };

    public static Color Fade(this Color c, float alpha) => c with { A = c.A * Math.Clamp(alpha, 0, 1) };
    public static Color Mix(Color a, Color b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);
}

/// <summary>Draws shapes from one texture, so hundreds of them cost one draw call. Every drawing of the game goes through here.</summary>
public ref struct Brush(RenderQueue2D queue, int layer, int order = 0, bool screen = false)
{
    public const string Texture = "tex-shapes";
    private readonly RenderQueue2D _queue = queue;
    public int Layer = layer, Order = order;
    public SpriteBlend Blend = SpriteBlend.Alpha;
    public readonly bool Screen = screen;

    private static readonly PixelRect[] Rects = Enum.GetValues<Shape>().Select(RectOf).ToArray();

    private static PixelRect RectOf(Shape s) => s switch
    {
        < Shape.Dot => new((int)s % 4 * 128, (int)s / 4 * 128, 128, 128),
        Shape.Dot => new(384, 384, 64, 64),
        Shape.SmallGlow => new(448, 384, 64, 64),
        Shape.SmallRing => new(384, 448, 64, 64),
        Shape.Square => new(456, 456, 48, 48),
        _ => new(512 + ((int)s - (int)Shape.RuneStar) % 2 * 256, ((int)s - (int)Shape.RuneStar) / 2 * 256, 256, 256),
    };

    public readonly bool Hidden(Vector2 at, float radius) => !Screen && _queue.IsOutsideView(at, radius);

    /// <summary>A shape with a width and height, turned by an angle.</summary>
    public readonly void Draw(Shape shape, Vector2 at, float width, float height, float angle, Color color)
    {
        if (color.A < 0.004f) return;
        var (s, c) = angle == 0 ? (0f, 1f) : MathF.SinCos(angle);
        var r = new Vector2(c, s) * (width / 2);
        var u = new Vector2(-s, c) * (height / 2);
        _queue.Add(new SpriteDraw
        {
            TextureId = Texture, Frame = -1, Source = Rects[(int)shape], C0 = at - r - u, C1 = at + r - u, C2 = at + r + u, C3 = at - r + u,
            Color = color, Layer = Layer, Order = Order, Blend = Blend, Batched = true, Screen = Screen,
        });
    }

    public readonly void Draw(Shape shape, Vector2 at, float size, float angle, Color color) => Draw(shape, at, size, size, angle, color);

    /// <summary>A filled circle with a thick black outline: the look of everything alive in this game.</summary>
    public readonly void Body(Vector2 at, float radius, Color color, float outline = 0.07f)
    {
        var shape = radius < 0.3f ? Shape.Dot : Shape.Disc;
        Draw(shape, at, radius * 2.08f, 0, Ink.Black.Fade(color.A));
        Draw(shape, at, (radius - outline) * 2.08f, 0, color);
    }

    /// <summary>Any shape with a black outline.</summary>
    public readonly void Outlined(Shape shape, Vector2 at, float size, float angle, Color color, float outline = 0.07f)
    {
        Draw(shape, at, size + outline * 2, angle, Ink.Black.Fade(color.A));
        Draw(shape, at, size, angle, color);
    }

    public readonly void Line(Vector2 a, Vector2 b, float width, Color color)
    {
        var d = b - a;
        float length = d.Length();
        if (length > 1e-4f) Draw(Shape.Square, (a + b) / 2, length, width, MathF.Atan2(d.Y, d.X), color);
    }

    public readonly void OutlinedLine(Vector2 a, Vector2 b, float width, Color color, float outline = 0.06f)
    {
        var d = Aim.Unit(b - a) * outline;
        Line(a - d, b + d, width + outline * 2, Ink.Black.Fade(color.A));
        Line(a, b, width, color);
    }

    /// <summary>A line that fades out at its start, like a tracer.</summary>
    public readonly void Tracer(Vector2 tail, Vector2 head, float width, Color color)
    {
        for (int i = 0; i < 4; i++)
            Line(Vector2.Lerp(tail, head, i / 4f), Vector2.Lerp(tail, head, (i + 1) / 4f), width, color.Fade((i + 1) / 4f));
    }

    public readonly void Text(TextLayout text, Vector2 at, Vector2 pivot, Color color, float scale = 1) =>
        _queue.AddText(text, (scale == 1 ? Matrix4x4.Identity : Matrix4x4.CreateScale(scale)) * Matrix4x4.CreateTranslation(at.X, at.Y, 0), pivot, color, Layer, Order, null, Screen);

    public readonly void Panel(Vector2 center, Vector2 size, float radius, Color color) =>
        _queue.AddPanel(Matrix4x4.CreateTranslation(center.X, center.Y, 0), -size / 2, size, radius, color, Layer, Order, null, Screen);
}

/// <summary>Laid-out texts, kept so a text that stays the same costs nothing in the next frame.</summary>
public static class Words
{
    private static readonly Dictionary<(string, float, float, float), TextLayout> Known = new();

    public static TextLayout Of(string text, float size, float maxWidth = 0, float align = 0)
    {
        var key = (text, size, maxWidth, align);
        if (Known.TryGetValue(key, out var found)) return found;
        if (Known.Count > 3000) Known.Clear();
        return Known[key] = TextLayout.Create(text, size, maxWidth, align);
    }
}
