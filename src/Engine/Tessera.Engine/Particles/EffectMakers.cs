using System.Numerics;
using Tessera.Core;
using static Tessera.Particles.ParticlePresets;

namespace Tessera.Particles;

/// <summary>
/// Makes a whole layered effect from a few simple settings. The result is made of ordinary effects that can be changed further;
/// nothing of the maker stays behind in the project. The editor shows the settings as sliders, from their <see cref="EffectSettingAttribute"/>.
/// </summary>
public abstract class EffectMaker : EffectPart
{
    public abstract string Name { get; }
    public abstract string Help { get; }

    /// <summary>The main effect first, then its layers, with new ids. The layers are named after the effect.</summary>
    public abstract IReadOnlyList<ParticleEffect> Build(string name);

    /// <summary>Puts all settings back to their start values.</summary>
    public void Reset()
    {
        var fresh = Activator.CreateInstance(GetType())!;
        foreach (var s in EffectSetting.Of(GetType())) s.Set(this, s.Get(fresh));
    }

    /// <summary>One new maker of every kind, with its start values.</summary>
    public static IReadOnlyList<EffectMaker> All() => [new SlashMaker(), new BurstMaker(), new AuraMaker()];

    /// <summary>New random settings that still look good: numbers stay near their start values, colors are bright.</summary>
    public void Surprise(Random random)
    {
        var fresh = (EffectMaker)Activator.CreateInstance(GetType())!;
        float hue = random.NextSingle();
        foreach (var s in EffectSetting.Of(GetType()))
        {
            float Near(float start) => (float)Math.Clamp(start * (0.5f + random.NextSingle() * 1.1f), s.Info.Min, s.Info.Max);
            switch (s.Get(fresh))
            {
                case Color: s.Set(this, Bright(hue)); hue += 0.12f + random.NextSingle() * 0.35f; break; // the second color goes with the first
                case float f: s.Set(this, Near(f)); break;
                case int i: s.Set(this, (int)MathF.Round(Near(i))); break;
                case bool: s.Set(this, random.Next(2) == 0); break;
                case ParticleShape: s.Set(this, new[] { ParticleShape.Star, ParticleShape.SoftCircle, ParticleShape.Spark, ParticleShape.Square, ParticleShape.Flame }[random.Next(5)]); break;
            }
        }
    }

    private static Color Bright(float hue)
    {
        float Part(float shift) => 0.18f + 0.82f * Math.Clamp(MathF.Abs((hue + shift) % 1 * 6 - 3) - 1, 0, 1);
        return new Color(Part(0), Part(2 / 3f), Part(1 / 3f));
    }

    /// <summary>The color, mixed with white (above 0) or black (below 0), with an opacity.</summary>
    protected static string Tone(Color c, float light, float opacity = 1)
    {
        float Mix(float v) => Math.Clamp(light >= 0 ? v + (1 - v) * light : v * (1 + light), 0, 1);
        return new Color(Mix(c.R), Mix(c.G), Mix(c.B), Math.Clamp(opacity, 0, 1)).ToHex();
    }

    protected static void Amount(ParticleEffect e, int count) => e.Emission.Bursts[0].Count = count;

    /// <summary>Puts the layers on the main effect, from back to front.</summary>
    protected static IReadOnlyList<ParticleEffect> Stack(ParticleEffect main, IEnumerable<ParticleEffect?> behind, IEnumerable<ParticleEffect?> front)
    {
        var all = new List<ParticleEffect> { main };
        foreach (var (layer, back) in behind.Select(l => (l, true)).Concat(front.Select(l => (l, false))))
        {
            if (layer is null) continue;
            Add(main, layer, SubEffectWhen.Together);
            main.SubEffects.Effects[^1].Behind = back;
            all.Add(layer);
        }
        SimpleControls.Add(all);
        return all;
    }
}

/// <summary>A swing of a sword or claw, made of ribbons that run along a part of a circle.</summary>
public sealed class SlashMaker : EffectMaker
{
    public override string Name => "Slash";
    public override string Help => "A swing of a sword, claw or spell. It points to the right; turn the object to aim it.";

    [EffectSetting("Color", "The blade and its glow.")] public Color Main { get; set; } = Color.Parse("#A040FF");
    [EffectSetting("Second color", "The thin lines and some of the sparks.")] public Color Second { get; set; } = Color.Parse("#5FD8FF");
    [EffectSetting("Size", "How far the swing reaches, in units.", Min = 0.3, Max = 8)] public float Size { get; set; } = 1.5f;
    [EffectSetting("Width", "How wide the blade is.", Min = 0.2, Max = 3)] public float Width { get; set; } = 1;
    [EffectSetting("Swing", "How far around it goes, in degrees.", Min = 40, Max = 340)] public float Sweep { get; set; } = 200;
    [EffectSetting("Seconds", "How long the swing takes.", Min = 0.3, Max = 1.5)] public float Seconds { get; set; } = 0.42f;
    [EffectSetting("Upwards", "Swings from below to above.")] public bool Up { get; set; }
    [EffectSetting("Glow", "How strong the light around the blade is.", Min = 0, Max = 2)] public float Glow { get; set; } = 1;
    [EffectSetting("Lines", "Thin lines that follow the blade.", Min = 0, Max = 30)] public int Lines { get; set; } = 9;
    [EffectSetting("Sparks", "Little lights that stay in the air.", Min = 0, Max = 120)] public int Sparks { get; set; } = 33;
    [EffectSetting("Spark picture", "What the sparks look like.")] public ParticleShape Picture { get; set; } = ParticleShape.Star;
    [EffectSetting("Flash", "A flash at the tip, at the end of the swing.")] public bool Flash { get; set; } = true;

    public override IReadOnlyList<ParticleEffect> Build(string name)
    {
        // A short swing gets a narrower blade and gathers its lines and sparks, or it would be a blob instead of a slash.
        float width = Width * MathF.Min(1, Sweep / 126), gather = MathF.Min(1, Sweep / 200);
        float start = Sweep * 0.575f, way = Up ? 1 : -1;
        // Fast at first and slow at the end. The curve is scaled so that the whole way is the wanted angle.
        ParticleCurve Turn(float fast, float slow, float part = 1)
        {
            float all = ParticleCurve.Through(fast, slow, 0).Bake().Average() * Seconds;
            float k = way * Sweep * part / all;
            return ParticleCurve.Through(fast * k, slow * k, 0);
        }

        ParticleEffect Swing(string part, float radius, float reach, string[] colors, Action<ParticleEffect> set) => Effect(part, ParticleShape.SoftCircle, Light, e =>
        {
            Once(e, Seconds + 0.08f, 1);
            Start(e, Seconds, 0, 0.1f, "#FFFFFF");
            e.Main.Space = ParticleSpace.Local; // stays with the object, so the swing follows a running hero
            (e.Shape.Kind, e.Shape.Radius, e.Shape.RingWidth, e.Shape.Arc, e.Shape.Rotation) = (EmitterShape.Donut, Size * radius, 0, 0, -way * start);
            (e.Velocity.Enabled, e.Velocity.Orbital) = (true, Turn(9, 1));
            (e.Trail.Enabled, e.Trail.HideParticles, e.Trail.Time) = (true, true, Seconds * reach);
            e.Trail.Colors = ParticleGradient.Of(colors);
            Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFFB0", "#FFFFFF30", "#FFFFFF00");
            set(e);
        });
        // Several ribbons of different widths on top of each other have a soft edge.
        ParticleValue Between(float thin, float wide)
        {
            ParticleCurve Wide(float w) => ParticleCurve.Through(0, w * 0.7f, w, w * 0.65f, 0);
            return new ParticleValue(Wide(thin * Size * width), Wide(wide * Size * width));
        }

        var blade = Swing(name, 1, 0.43f, [Tone(Main, 0.7f, 0.44f), Tone(Main, 0.1f, 0.38f), Tone(Main, -0.2f, 0)], e => { Amount(e, 4); e.Trail.Width = Between(0.107f, 0.367f); });
        var glow = Glow < 0.01f ? null : Swing($"{name} Glow", 1, 0.48f, [Tone(Main, 0, 0.19f * Glow), Tone(Main, -0.1f, 0.17f * Glow), Tone(Main, -0.4f, 0)],
            e => { Amount(e, 7); e.Trail.Width = Between(0.233f, 0.733f); });
        var edge = Swing($"{name} Edge", 1.12f, 0.4f, ["#FFFFFF", Tone(Main, 0.9f), Tone(Main, 0.6f, 0)], e => e.Trail.Width = ParticleCurve.Through(0, 0.087f * Size * width, 0.052f * Size * width, 0));
        var lines = Lines == 0 ? null : Swing($"{name} Lines", 0.947f, 0.48f, ["#FFFFFF", Tone(Second, 0.1f), Tone(Second, -0.1f, 0)], e =>
        {
            Amount(e, Lines);
            (e.Shape.RingWidth, e.Shape.Arc, e.Shape.Rotation) = (0.53f * Size * width, 30 * gather, e.Shape.Rotation - (Up ? 20 : 10) * gather);
            e.Velocity.Orbital = new ParticleValue(Turn(9, 1.1f), Turn(9, 1, 0.68f));
            e.Trail.Width = ParticleCurve.Through(0, 0.047f * Size, 0.028f * Size, 0);
        });
        var sparks = Sparks == 0 ? null : Effect($"{name} Sparks", Picture, Light, e =>
        {
            Once(e, Seconds * 0.29f, Math.Max(1, Sparks * 2 / 5));
            e.Emission.Rate = Sparks * 0.6f / (Seconds * 0.29f);
            Start(e, (0.35f, 0.85f), (0.1f, 0.9f), (0.08f * Size, 0.227f * Size), Tone(Main, 0.4f), Tone(Second, 0.1f));
            // They start where the swing starts and are dragged along it, some farther than others.
            (e.Shape.Kind, e.Shape.Radius, e.Shape.RingWidth, e.Shape.Arc, e.Shape.Rotation) = (EmitterShape.Donut, 0.967f * Size, 0.333f * Size, 40 * gather, Up ? -start + 25 * gather : start - 65 * gather);
            float far = way * Sweep / 0.2f;
            (e.Velocity.Enabled, e.Velocity.Orbital) = (true, new ParticleValue(ParticleCurve.Through(far, far * 0.055f, 0), ParticleCurve.Through(far * 0.14f, far * 0.018f, 0)));
            Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            Sizes(e, 0.3f, 1, 0.5f, 0);
            Spin(e, 200);
        });
        var flash = !Flash ? null : Effect($"{name} Flash", ParticleShape.Star, Light, e =>
        {
            Once(e, 0.3f, 1);
            Start(e, 0.2f, 0, Size, Tone(Main, 0.8f));
            (e.Main.StartDelay, e.Main.Space) = (Seconds * 0.24f, ParticleSpace.Local);
            // Where the blade is when the flash is brightest.
            var (sin, cos) = MathF.SinCos((-way * start + way * Sweep * 0.88f) * MathF.PI / 180);
            (e.Shape.Kind, e.Shape.Position) = (EmitterShape.Point, new Vector2(cos, sin) * Size * 1.03f);
            Colors(e, "#FFFFFF", "#FFFFFF00");
            Sizes(e, 0.3f, 1, 0.2f);
            (e.Rotation.Enabled, e.Rotation.Spin) = (true, 120);
        });
        return Stack(blade, [glow], [lines, edge, sparks, flash]);
    }
}

/// <summary>Something that bursts: an explosion, an impact, a spell that hits.</summary>
public sealed class BurstMaker : EffectMaker
{
    public override string Name => "Burst";
    public override string Help => "Something that bursts: an explosion, a hit, a spell or a collected coin.";

    [EffectSetting("Color", "The light in the middle and the ring.")] public Color Main { get; set; } = Color.Parse("#FF8A2B");
    [EffectSetting("Second color", "Some of the pieces and rays.")] public Color Second { get; set; } = Color.Parse("#FFE36B");
    [EffectSetting("Size", "How far it reaches, in units.", Min = 0.3, Max = 8)] public float Size { get; set; } = 2;
    [EffectSetting("Seconds", "How long the pieces fly.", Min = 0.2, Max = 3)] public float Seconds { get; set; } = 0.8f;
    [EffectSetting("Glow", "How strong the light in the middle is.", Min = 0, Max = 2)] public float Glow { get; set; } = 1;
    [EffectSetting("Pieces", "How many pieces fly out.", Min = 0, Max = 150)] public int Pieces { get; set; } = 30;
    [EffectSetting("Piece picture", "What the pieces look like.")] public ParticleShape Picture { get; set; } = ParticleShape.SoftCircle;
    [EffectSetting("Falling", "0 floats, 1 falls like a stone.", Min = 0, Max = 3)] public float Falling { get; set; } = 0.4f;
    [EffectSetting("Rays", "Fast, long lines.", Min = 0, Max = 60)] public int Rays { get; set; } = 14;
    [EffectSetting("Smoke", "How much smoke is left.", Min = 0, Max = 40)] public int Smoke { get; set; } = 8;
    [EffectSetting("Ring", "A ring that grows.")] public bool Ring { get; set; } = true;

    public override IReadOnlyList<ParticleEffect> Build(string name)
    {
        var main = Effect(name, ParticleShape.SoftCircle, Light, e =>
        {
            Once(e, 0.3f, Glow < 0.01f ? 0 : 2);
            Start(e, (0.16f, 0.28f), 0, (Size * 0.8f, Size * 1.5f), Tone(Main, 0.25f, 0.5f * Glow));
            e.Shape.Kind = EmitterShape.Point;
            Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            Sizes(e, 0.4f, 1, 1.15f);
        });
        var ring = !Ring ? null : ParticlePresets.Ring($"{name} Ring", Tone(Main, 0.35f, 0.8f), MathF.Min(0.5f, 0.2f + Seconds * 0.2f), Size * 2);
        var pieces = Pieces == 0 ? null : Effect($"{name} Pieces", Picture, Light, e =>
        {
            Once(e, 0.3f, Pieces);
            // With this air resistance a piece flies about a third of its speed (in units).
            Start(e, (Seconds * 0.5f, Seconds), (Size * 0.6f, Size * 3.2f), (Size * 0.07f, Size * 0.19f), Tone(Main, 0.15f), Tone(Second, 0.15f));
            (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.Circle, Size * 0.1f);
            e.Main.Gravity = Falling;
            Drag(e, 3);
            Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            Sizes(e, 1, 0.9f, 0.3f);
            Spin(e, 180);
        });
        var rays = Rays == 0 ? null : Effect($"{name} Rays", ParticleShape.Spark, Light, e =>
        {
            Once(e, 0.3f, Rays);
            Start(e, (0.15f, 0.3f), (Size * 3, Size * 6), (Size * 0.07f, Size * 0.12f), Tone(Second, 0.4f), Tone(Main, 0.3f));
            (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.CircleEdge, Size * 0.12f);
            (e.Look.Align, e.Look.Aspect) = (true, 4);
            Drag(e, 5);
            Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF00");
        });
        var smoke = Smoke == 0 ? null : Effect($"{name} Smoke", ParticleShape.Smoke, Normal, e =>
        {
            Once(e, 0.3f, Smoke);
            Start(e, (Seconds * 0.8f, Seconds * 1.6f), (Size * 0.2f, Size * 0.7f), (Size * 0.4f, Size * 0.8f), "#6E6A70", Tone(Main, -0.65f));
            (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.Circle, Size * 0.2f);
            Drag(e, 2);
            Colors(e, "#FFFFFF00", "#FFFFFF80", "#FFFFFF40", "#FFFFFF00");
            Sizes(e, 0.5f, 1.1f, 1.4f);
            Spin(e, 40);
        });
        return Stack(main, [smoke], [ring, pieces, rays]);
    }
}

/// <summary>Something that surrounds an object and goes on: power, healing, a shield, a curse.</summary>
public sealed class AuraMaker : EffectMaker
{
    public override string Name => "Aura";
    public override string Help => "Goes on around an object: power, healing, a shield or a curse. Put it on a character or an item.";

    [EffectSetting("Color", "The light and the rising pieces.")] public Color Main { get; set; } = Color.Parse("#3DE08A");
    [EffectSetting("Second color", "The circling lights.")] public Color Second { get; set; } = Color.Parse("#C8FF7A");
    [EffectSetting("Size", "How far around the object it reaches, in units.", Min = 0.3, Max = 8)] public float Size { get; set; } = 1.2f;
    [EffectSetting("Speed", "How fast everything moves.", Min = 0.2, Max = 4)] public float Speed { get; set; } = 1;
    [EffectSetting("Glow", "How strong the soft light is.", Min = 0, Max = 2)] public float Glow { get; set; } = 1;
    [EffectSetting("Rising", "Pieces that float up, per second.", Min = 0, Max = 100)] public int Rising { get; set; } = 18;
    [EffectSetting("Piece picture", "What the rising pieces look like.")] public ParticleShape Picture { get; set; } = ParticleShape.Star;
    [EffectSetting("Circling", "Lights that circle around.", Min = 0, Max = 24)] public int Circling { get; set; } = 5;
    [EffectSetting("Pulse", "Rings that grow again and again.")] public bool Pulse { get; set; } = true;

    public override IReadOnlyList<ParticleEffect> Build(string name)
    {
        var main = Effect(name, ParticleShape.SoftCircle, Light, e =>
        {
            Forever(e, Glow < 0.01f ? 0 : 4);
            Start(e, 1.2f, 0, (Size * 1.6f, Size * 2.3f), Tone(Main, 0, 0.14f * Glow));
            (e.Shape.Kind, e.Shape.Radius, e.Main.Space) = (EmitterShape.Circle, Size * 0.15f, ParticleSpace.Local);
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF00");
        });
        var rising = Rising == 0 ? null : Effect($"{name} Rising", Picture, Light, e =>
        {
            Forever(e, Rising);
            Start(e, (0.8f / Speed, 1.5f / Speed), (Size * 0.6f * Speed, Size * 1.3f * Speed), (Size * 0.08f, Size * 0.2f), Tone(Main, 0.2f), Tone(Main, 0.6f));
            (e.Shape.Kind, e.Shape.Size, e.Shape.Position) = (EmitterShape.Rectangle, new Vector2(Size * 1.7f, Size * 0.5f), new Vector2(0, -Size * 0.6f));
            e.Main.MaxParticles = 1000;
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF00");
            Sizes(e, 0.4f, 1, 0.4f);
            Swirl(e, 0.6f * Speed);
            Spin(e, 90);
        });
        var circling = Circling == 0 ? null : Effect($"{name} Circling", ParticleShape.SoftCircle, Light, e =>
        {
            Forever(e, Circling / 1.6f);
            Start(e, 1.6f, 0, (Size * 0.13f, Size * 0.2f), Tone(Second, 0.3f));
            (e.Shape.Kind, e.Shape.Radius, e.Shape.RingWidth, e.Main.Space) = (EmitterShape.Donut, Size, Size * 0.25f, ParticleSpace.Local);
            (e.Velocity.Enabled, e.Velocity.Orbital) = (true, (170 * Speed, 240 * Speed));
            (e.Trail.Enabled, e.Trail.Time) = (true, 0.45f / Speed);
            e.Trail.Width = ParticleCurve.Line(0.07f * Size, 0);
            e.Trail.Colors = ParticleGradient.Of(Tone(Second, 0.2f, 0.9f), Tone(Second, -0.2f, 0));
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF", "#FFFFFF00");
        });
        var pulse = !Pulse ? null : ParticlePresets.Ring($"{name} Pulse", Tone(Main, 0.2f, 0.45f), 1, Size * 2.4f);
        if (pulse is not null)
        {
            (pulse.Main.Loop, pulse.Main.Duration, pulse.Main.Space) = (true, 1.4f / Speed, ParticleSpace.Local);
            pulse.Main.Lifetime = 1.1f / Speed;
        }
        return Stack(main, [], [pulse, rising, circling]);
    }
}
