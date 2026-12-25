using System.Globalization;
using System.Numerics;
using System.Text;

namespace Tessera.Rendering2D;

/// <summary>One character in the font atlas. Offsets and advance are in atlas pixels, measured from the top-left of the line.</summary>
public readonly record struct FontGlyph(PixelRect Source, int OffsetX, int OffsetY, float Advance);

/// <summary>A font whose letters are pictures in an atlas of distances to their edge.</summary>
public abstract class TextFont
{
    /// <summary>Texture id of the atlas. The ':' keeps it apart from asset ids, which can't contain one.</summary>
    public abstract string TextureId { get; }
    /// <summary>Font size of the atlas in pixels. It is the same for all fonts, so that their letters can stand next to each other.</summary>
    public abstract float EmSize { get; }
    /// <summary>Atlas pixels of distance stored on each side of a glyph's edge.</summary>
    public abstract float Spread { get; }
    /// <summary>Distance between lines for text of size 1.</summary>
    public abstract float LineHeight { get; }
    /// <summary>From the top of a line to where letters stand, in atlas pixels.</summary>
    public abstract float Ascent { get; }

    /// <summary>Whether a texture id belongs to a font.</summary>
    public static bool IsFont(string? textureId) => textureId == BuiltInFont.Texture || textureId?.StartsWith(FileFont.TexturePrefix, StringComparison.Ordinal) == true;

    public abstract bool Has(Rune character);
    /// <summary>The character's glyph, or null when the font doesn't have it or can't draw it.</summary>
    protected abstract FontGlyph? Find(Rune character);

    /// <summary>The character's glyph. One that this font doesn't have comes from the built-in font, standing on the same line; that shows an empty box for one it doesn't have either.</summary>
    public (FontGlyph Glyph, TextFont From) Glyph(Rune character)
    {
        if (Find(character) is { } own) return (own, this);
        var other = BuiltInFont.Default;
        var g = other.Get(character);
        if (ReferenceEquals(this, other)) return (g, this);
        return (g with { OffsetY = g.OffsetY + (int)MathF.Round(Ascent - other.Ascent) }, other);
    }
}

/// <summary>
/// The built-in font (Inter SemiBold as a distance-field atlas): Latin, Greek, Cyrillic, currency signs, arrows and a few
/// symbols. It ships with the engine, so a game looks the same on every computer.
/// </summary>
public sealed class BuiltInFont : TextFont
{
    /// <summary>Texture id renderers use for the atlas.</summary>
    public const string Texture = "builtin:font";
    private const int Missing = 0, Disc = 1;

    private static readonly Lazy<BuiltInFont> Loaded = new(() => new BuiltInFont());
    public static BuiltInFont Default => Loaded.Value;

    private readonly Dictionary<int, FontGlyph> _glyphs = new();

    private BuiltInFont()
    {
        using var reader = new StreamReader(Open("default-font.txt"));
        var header = reader.ReadLine()!.Split(' ').Skip(1).Select(p => p.Split('=')).ToDictionary(p => p[0], p => Number(p[1]));
        EmSize = header["em"];
        Spread = header["spread"];
        Ascent = header["ascent"];
        LineHeight = (Ascent + header["descent"]) / EmSize;
        DiscRadius = header["radius"];
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            var f = line.Split(' ');
            int I(int i) => int.Parse(f[i], CultureInfo.InvariantCulture);
            _glyphs[I(0)] = new FontGlyph(new PixelRect(I(1), I(2), I(3), I(4)), I(5), I(6), Number(f[7]));
        }
    }

    public override string TextureId => Texture;
    public override float EmSize { get; }
    public override float Spread { get; }
    public override float LineHeight { get; }
    public override float Ascent { get; }
    internal float DiscRadius { get; }
    internal FontGlyph DiscGlyph => _glyphs[Disc];

    /// <summary>The atlas image (8-bit gray PNG; 128 = glyph edge, higher = inside).</summary>
    public static Stream OpenAtlas() => Open("default-font.png");

    public override bool Has(Rune character) => character.Value > Disc && _glyphs.ContainsKey(character.Value);

    protected override FontGlyph? Find(Rune character) => Get(character);

    /// <summary>The character's glyph, or an empty box when the font doesn't have it.</summary>
    public FontGlyph Get(Rune character) => character.Value > Disc && _glyphs.TryGetValue(character.Value, out var g) ? g : _glyphs[Missing];

    private static float Number(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    private static Stream Open(string name) =>
        typeof(BuiltInFont).Assembly.GetManifestResourceStream("Tessera.Fonts." + name)
        ?? throw new InvalidOperationException($"The engine is missing its built-in font ({name}).");
}

/// <summary>Text broken into lines and placed glyphs. X grows right and Y grows up from the block's top-left corner.</summary>
public sealed class TextLayout
{
    /// <summary>Characters drawn at most; the rest is cut off.</summary>
    public const int MaxCharacters = 10_000;

    /// <summary>A glyph's atlas region and its rectangle (bottom-left corner and size) in the block.</summary>
    /// <param name="Texture">The atlas it is in: letters that a font doesn't have come from the built-in one.</param>
    public readonly record struct Placed(PixelRect Source, Vector2 Min, Vector2 Size, string Texture);

    private TextLayout(List<Placed> glyphs, Vector2 size, int lines)
    {
        Glyphs = glyphs;
        Size = size;
        LineCount = lines;
    }

    public IReadOnlyList<Placed> Glyphs { get; }
    /// <summary>Width of the longest line and height of all lines.</summary>
    public Vector2 Size { get; }
    public int LineCount { get; }

    /// <param name="text">Text; line breaks start new lines.</param>
    /// <param name="size">Font size in units.</param>
    /// <param name="maxWidth">Lines longer than this wrap at spaces (0 = never).</param>
    /// <param name="align">0 = left, 0.5 = centered, 1 = right, within the longest line.</param>
    /// <param name="font">The font, or null for the built-in one.</param>
    public static TextLayout Create(string text, float size, float maxWidth = 0, float align = 0, TextFont? font = null)
    {
        if (!(size > 0) || !float.IsFinite(size)) return new TextLayout([], Vector2.Zero, 0);
        if (text.Length > MaxCharacters) text = text[..MaxCharacters];
        font ??= BuiltInFont.Default;
        float scale = size / font.EmSize;

        var lines = new List<(List<Rune> Runes, float Width)>();
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\t', ' ').Split('\n'))
            Wrap(raw.EnumerateRunes().ToList(), maxWidth / scale, font, lines);

        float blockWidth = lines.Max(l => l.Width) * scale, lineHeight = font.LineHeight * size;
        var glyphs = new List<Placed>(text.Length);
        for (int n = 0; n < lines.Count; n++)
        {
            float x = (blockWidth - lines[n].Width * scale) * align, top = -n * lineHeight;
            foreach (var r in lines[n].Runes)
            {
                var (g, from) = font.Glyph(r);
                var s = g.Source;
                if (s.Width > 0)
                    glyphs.Add(new Placed(s, new Vector2(x + g.OffsetX * scale, top - (g.OffsetY + s.Height) * scale), new Vector2(s.Width, s.Height) * scale, from.TextureId));
                x += g.Advance * scale;
            }
        }
        return new TextLayout(glyphs, new Vector2(blockWidth, lines.Count * lineHeight), lines.Count);
    }

    /// <summary>Splits one line at spaces so every part fits; a single word that is too long is split inside. Widths are in atlas pixels.</summary>
    private static void Wrap(List<Rune> runes, float max, TextFont font, List<(List<Rune>, float)> into)
    {
        float Width(int from, int to)
        {
            float w = 0;
            for (int i = from; i < to; i++) w += font.Glyph(runes[i]).Glyph.Advance;
            return w;
        }

        int start = 0, space = -1;
        if (max > 0)
        {
            float w = 0;
            for (int i = 0; i < runes.Count; i++)
            {
                float advance = font.Glyph(runes[i]).Glyph.Advance;
                if (runes[i].Value == ' ') space = i;
                else if (w + advance > max && i > start)
                {
                    int end = space > start ? space : i, next = space > start ? space + 1 : i;
                    into.Add((runes.GetRange(start, end - start), Width(start, end)));
                    start = next;
                    space = -1;
                    w = Width(start, i);
                }
                w += advance;
            }
        }
        into.Add((runes.GetRange(start, runes.Count - start), Width(start, runes.Count)));
    }
}
