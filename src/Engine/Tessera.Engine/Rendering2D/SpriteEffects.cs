namespace Tessera.Rendering2D;

/// <summary>
/// The graphic effects of Scratch for one sprite. Every effect is 0 when it is off. The picture is only changed when it
/// is drawn: colliders and the image file stay as they are.
/// </summary>
public sealed record SpriteEffects
{
    /// <summary>Effect names, as in the blocks.</summary>
    public static readonly IReadOnlyList<string> Names = ["color", "fisheye", "whirl", "pixelate", "mosaic", "brightness", "ghost"];
    public static readonly SpriteEffects None = new();

    /// <summary>Turns the colors around the color wheel; 200 is a full turn.</summary>
    public float Color { get; init; }
    /// <summary>Bulges the picture out (or in, down to -100).</summary>
    public float Fisheye { get; init; }
    /// <summary>Twists the picture around its middle, in degrees.</summary>
    public float Whirl { get; init; }
    /// <summary>Makes the picture blocky.</summary>
    public float Pixelate { get; init; }
    /// <summary>Repeats the picture in small copies.</summary>
    public float Mosaic { get; init; }
    /// <summary>-100 is black, 100 is white.</summary>
    public float Brightness { get; init; }
    /// <summary>How see-through the sprite is: 100 is invisible.</summary>
    public float Ghost { get; init; }

    /// <summary>What the ghost effect leaves of the opacity, 0..1.</summary>
    public float Opacity => 1 - Math.Clamp(Ghost, 0, 100) / 100;
    /// <summary>True when drawing needs more than the ghost effect's opacity.</summary>
    public bool ChangesPicture => Color != 0 || Fisheye != 0 || Whirl != 0 || Pixelate != 0 || Mosaic != 0 || Brightness != 0;

    // The values as the shader uses them.
    public float HueShift => Color / 200 % 1;
    public float FisheyePower => Math.Max(0, (Fisheye + 100) / 100);
    public float WhirlRadians => -Whirl * MathF.PI / 180;
    public float PixelSize => MathF.Abs(Pixelate) / 10;
    public float MosaicCount => Math.Clamp(MathF.Round((MathF.Abs(Mosaic) + 10) / 10), 1, 512);
    public float Lightness => Math.Clamp(Brightness, -100, 100) / 100;

    /// <summary>The value of an effect by name (any case); 0 for unknown names.</summary>
    public float Get(string name) => name.ToLowerInvariant() switch
    {
        "color" => Color,
        "fisheye" => Fisheye,
        "whirl" => Whirl,
        "pixelate" => Pixelate,
        "mosaic" => Mosaic,
        "brightness" => Brightness,
        "ghost" => Ghost,
        _ => 0,
    };

    /// <summary>A copy with one effect changed. Unknown names and values that aren't numbers change nothing.</summary>
    public SpriteEffects With(string name, double value)
    {
        if (!double.IsFinite(value)) return this;
        float v = (float)Math.Clamp(value, -1e6, 1e6);
        return name.ToLowerInvariant() switch
        {
            "color" => this with { Color = v },
            "fisheye" => this with { Fisheye = v },
            "whirl" => this with { Whirl = v },
            "pixelate" => this with { Pixelate = v },
            "mosaic" => this with { Mosaic = v },
            "brightness" => this with { Brightness = Math.Clamp(v, -100, 100) },
            "ghost" => this with { Ghost = Math.Clamp(v, 0, 100) },
            _ => this,
        };
    }

    /// <summary>The color and brightness effects on one color, the same as the sprite shader does it.</summary>
    public Core.Color Apply(Core.Color c)
    {
        float r = c.R, g = c.G, b = c.B;
        if (Color != 0)
        {
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            float h = d <= 0 ? 0 : (max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d) / 6;
            float s = max <= 0 ? 0 : d / max, v = max;
            // Black, white and gray have no hue to turn, so they get a little color first.
            if (v < 0.11f) (h, s, v) = (0, 1, 0.11f);
            else if (s < 0.09f) (h, s) = (0, 0.09f);
            h += HueShift;
            float Part(float n)
            {
                float k = (n + h * 6) % 6;
                if (k < 0) k += 6;
                return v - v * s * Math.Clamp(Math.Min(k, 4 - k), 0, 1);
            }
            (r, g, b) = (Part(5), Part(3), Part(1));
        }
        float l = Lightness;
        return new Core.Color(Math.Clamp(r + l, 0, 1), Math.Clamp(g + l, 0, 1), Math.Clamp(b + l, 0, 1), c.A);
    }
}
