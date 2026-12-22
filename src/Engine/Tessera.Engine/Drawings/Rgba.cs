using System.Globalization;

namespace Tessera.Drawings;

/// <summary>One color of a drawing: red, green, blue and how solid it is, each 0 to 255.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static readonly Rgba Transparent = new(0, 0, 0, 0);
    public static readonly Rgba Black = new(0, 0, 0);
    public static readonly Rgba White = new(255, 255, 255);

    /// <summary>"#RRGGBB", or "#RRGGBBAA" when it is not solid.</summary>
    public override string ToString() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{R:X2}{G:X2}{B:X2}{A:X2}";

    public static bool TryParse(string? text, out Rgba color)
    {
        color = default;
        text = text?.Trim().TrimStart('#') ?? "";
        if (text.Length == 3) text = string.Concat(text.Select(c => $"{c}{c}"));
        if (text.Length is not (6 or 8) || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return false;
        if (text.Length == 6) v = v << 8 | 255;
        color = new((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>Puts this color, with <paramref name="cover"/> 0 to 1 of it, over another one.</summary>
    public Rgba Over(Rgba below, float cover = 1)
    {
        float a = A / 255f * cover, b = below.A / 255f * (1 - a), sum = a + b;
        if (a <= 0) return below;
        byte Mix(byte top, byte under) => (byte)MathF.Round((top * a + under * b) / sum);
        return new(Mix(R, below.R), Mix(G, below.G), Mix(B, below.B), (byte)MathF.Round(sum * 255));
    }

    /// <summary>The biggest difference between the four parts of two colors.</summary>
    public int Difference(Rgba o) => A == 0 && o.A == 0 ? 0 : Math.Max(Math.Max(Math.Abs(R - o.R), Math.Abs(G - o.G)), Math.Max(Math.Abs(B - o.B), Math.Abs(A - o.A)));
}
