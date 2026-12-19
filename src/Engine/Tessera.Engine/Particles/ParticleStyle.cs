using System.Numerics;
using Tessera.Core;

namespace Tessera.Particles;

/// <summary>A change of hue, strength and brightness, followed by a tint, as one calculation. Several of them can be joined to one.</summary>
internal readonly struct ColorChange
{
    private readonly Vector3 _r, _g, _b; // what red, green and blue of the result are made of
    private readonly float _opacity;
    private readonly bool _changes;

    private ColorChange(Vector3 r, Vector3 g, Vector3 b, float opacity) => (_r, _g, _b, _opacity, _changes) = (r, g, b, opacity, true);

    public static ColorChange Of(float hue, float saturation, float brightness, Color tint, float opacity = 1)
    {
        if (hue == 0 && saturation == 1 && brightness == 1 && tint == Color.White && opacity == 1) return default;
        var (sin, cos) = MathF.SinCos(hue * MathF.PI / 180);
        Vector3 Row(int own)
        {
            // Turns the color around the gray axis, so gray and white keep their color.
            const float third = 1 / 3f;
            float k = MathF.Sqrt(third) * sin, rest = third * (1 - cos);
            var row = new Vector3(rest);
            row[own] = cos + rest;
            row[(own + 1) % 3] -= k;
            row[(own + 2) % 3] += k;
            return Vector3.Lerp(new Vector3(0.299f, 0.587f, 0.114f), row, saturation) * brightness;
        }
        return new ColorChange(Row(0) * tint.R, Row(1) * tint.G, Row(2) * tint.B, tint.A * opacity);
    }

    /// <summary>First this change, then <paramref name="next"/>.</summary>
    public ColorChange Then(in ColorChange next)
    {
        if (!next._changes) return this;
        if (!_changes) return next;
        var (r, g, b) = (_r, _g, _b);
        Vector3 Join(Vector3 of) => r * of.X + g * of.Y + b * of.Z;
        return new ColorChange(Join(next._r), Join(next._g), Join(next._b), _opacity * next._opacity);
    }

    public Color Apply(in Color c)
    {
        if (!_changes) return c;
        var v = new Vector3(c.R, c.G, c.B);
        static float In(float f) => Math.Clamp(f, 0, 1);
        return new Color(In(Vector3.Dot(_r, v)), In(Vector3.Dot(_g, v)), In(Vector3.Dot(_b, v)), In(c.A * _opacity));
    }
}

/// <summary>
/// What "Whole effect" and the settings of a layer do to a simulation, together with everything above it. It is worked out once, when the
/// simulation is made. <c>default</c> must not be used; start with <see cref="None"/>.
/// </summary>
internal readonly record struct ParticleStyle(Matrix3x2 Place, float Size, float Turn, float Speed, float Amount, ColorChange Color)
{
    public static readonly ParticleStyle None = new(Matrix3x2.Identity, 1, 0, 1, 1, default);

    /// <summary>The module "Whole effect" of an effect.</summary>
    public static ParticleStyle Of(WholeModule w) =>
        new(Matrix3x2.CreateScale(w.Size), w.Size, 0, w.Speed, w.Amount, ColorChange.Of(w.Hue, w.Saturation, w.Brightness, w.Tint, w.Opacity));

    /// <summary>The settings of a layer.</summary>
    public static ParticleStyle Of(SubEffect s) => new(
        Matrix3x2.CreateScale(s.Size) * Matrix3x2.CreateRotation(s.Turn * MathF.PI / 180) * Matrix3x2.CreateTranslation(s.Offset),
        s.Size, s.Turn * MathF.PI / 180, s.Speed, 1, ColorChange.Of(s.Hue, 1, 1, s.Tint));

    /// <summary>This style inside <paramref name="outer"/>.</summary>
    public ParticleStyle In(in ParticleStyle outer) =>
        new(Place * outer.Place, Size * outer.Size, Turn + outer.Turn, Speed * outer.Speed, Amount * outer.Amount, Color.Then(outer.Color));
}
