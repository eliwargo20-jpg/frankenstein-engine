using System.Numerics;
using Tessera.Core;
using Tessera.Rendering2D;

namespace Tessera.Particles;

/// <summary>A ready-made effect. <see cref="Build"/> makes ordinary, editable effects: the main one first, then the ones it adds.</summary>
public sealed record ParticlePreset(string Id, string Name, string Category, string Description, Func<IReadOnlyList<ParticleEffect>> Build);

/// <summary>The effects in the editor's library.</summary>
public static class ParticlePresets
{
    public static readonly IReadOnlyList<string> Categories = ["Basic", "Combat", "Magic", "Nature"];

    internal const SpriteBlend Light = SpriteBlend.Additive, Normal = SpriteBlend.Alpha;

    public static IReadOnlyList<ParticlePreset> All { get; } =
    [
        // ---------------------------------------------------------------------------------------------- basic
        One("dust", "Dust", "Basic", "A small puff, for landing or footsteps.", ParticleShape.Smoke, Normal, e =>
        {
            Once(e, 0.6f, 12);
            Start(e, (0.3f, 0.7f), (0.4f, 1.4f), (0.25f, 0.6f), "#CDBFA6");
            (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.4f, 150);
            Colors(e, "#FFFFFFB0", "#FFFFFF60", "#FFFFFF00");
            Sizes(e, 0.6f, 1.2f, 1.5f);
            Drag(e, 2.5f);
            Spin(e);
        }),
        One("smoke", "Smoke", "Basic", "Grey smoke that rises and spreads.", ParticleShape.Smoke, Normal, e =>
        {
            Forever(e, 12);
            Start(e, (2, 3.5f), (0.6f, 1.1f), (0.5f, 0.9f), "#8C8F96");
            (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.2f, 25);
            Colors(e, "#FFFFFF00", "#FFFFFFA0", "#FFFFFF50", "#FFFFFF00");
            Sizes(e, 0.5f, 1.4f, 2.2f);
            Swirl(e, 0.8f);
            Spin(e, 25);
        }),
        One("sparks", "Sparks", "Basic", "Hot sparks that fly up, fall and bounce on the ground below.", ParticleShape.Spark, Light, e =>
        {
            Forever(e, 45);
            Start(e, (0.6f, 1.3f), (3, 6.5f), (0.07f, 0.14f), "#FFD27A");
            (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.05f, 70);
            e.Main.Gravity = 1;
            Colors(e, "#FFFFFF", "#FFB04A", "#FF5A1E00");
            (e.Look.Align, e.Look.Aspect, e.Look.Stretch) = (true, 2, 0.8f);
            (e.Collision.Enabled, e.Collision.With, e.Collision.GroundHeight, e.Collision.Bounce) = (true, CollideWith.Ground, -1, 0.45f);
        }),
        One("fire", "Fire", "Basic", "A campfire with glowing flames.", ParticleShape.SoftCircle, Light, Fire),
        One("rain", "Rain", "Basic", "Rain over the whole screen. Put it above the camera.", ParticleShape.Spark, Normal, e =>
        {
            Forever(e, 180);
            Start(e, 1.1f, (11, 14), (0.06f, 0.1f), "#A9C8E8");
            (e.Shape.Kind, e.Shape.Length, e.Shape.Rotation) = (EmitterShape.Line, 22, 174);
            (e.Look.Align, e.Look.Aspect, e.Look.Stretch, e.Look.Opacity) = (true, 3, 0.5f, 0.6f);
            Colors(e, "#FFFFFF", "#FFFFFF");
            e.Main.Prewarm = true;
        }),
        One("snow", "Snow", "Basic", "Slow snowflakes. Put it above the camera.", ParticleShape.Snowflake, Normal, e =>
        {
            Forever(e, 22);
            Start(e, (7, 10), (0.9f, 1.5f), (0.1f, 0.24f), "#FFFFFF");
            e.Main.Rotation = (0, 360);
            (e.Shape.Kind, e.Shape.Length, e.Shape.Rotation) = (EmitterShape.Line, 22, 180);
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            Swirl(e, 0.5f, 3);
            Spin(e, 60);
            e.Main.Prewarm = true;
        }),
        Many("bubbles", "Bubbles", "Basic", "Bubbles that wobble up and pop.", () =>
        {
            var pop = Effect("Bubble Pop", ParticleShape.Circle, Normal, e =>
            {
                Once(e, 0.3f, 0);
                Start(e, (0.15f, 0.3f), (0.8f, 1.6f), (0.03f, 0.06f), "#CFEFFF");
                e.Shape.Kind = EmitterShape.Point;
            });
            var main = Effect("Bubbles", ParticleShape.Ring, Normal, e =>
            {
                Forever(e, 7);
                Start(e, (2, 3.5f), (0.7f, 1.2f), (0.15f, 0.45f), "#BFE8FF");
                (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.6f, 20);
                Colors(e, "#FFFFFF00", "#FFFFFFD0", "#FFFFFFD0");
                Swirl(e, 1.4f, 1);
            });
            Add(main, pop, SubEffectWhen.Death, 6);
            return [main, pop];
        }),
        // ---------------------------------------------------------------------------------------------- combat
        One("sword-slash", "Sword Slash", "Combat", "One quick swing. Turn the object to aim it.", ParticleShape.Slash, Light, e =>
        {
            Once(e, 0.4f, 1);
            Start(e, 0.22f, 2, 2.4f, "#DFF4FF");
            (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle, e.Shape.Rotation) = (EmitterShape.Cone, 0, 0, -90);
            e.Main.Rotation = 35;
            Colors(e, "#FFFFFF", "#9FD8FF", "#4A8CFF00");
            (e.Rotation.Enabled, e.Rotation.Spin) = (true, -420);
            Sizes(e, 0.75f, 1.05f);
            (e.Main.Space, e.Look.Aspect) = (ParticleSpace.Local, 0.8f);
        }),
        Many("magic-slash", "Magic Slash", "Combat", "A glowing swing with lines, flying magic and a flash. Turn the object to aim it.", () => new SlashMaker().Build("Magic Slash")),
        Many("punch-impact", "Punch Impact", "Combat", "A ring and short lines, like in a comic.", () =>
        {
            var lines = Effect("Punch Lines", ParticleShape.Spark, Light, e =>
            {
                Once(e, 0.3f, 10);
                Start(e, (0.12f, 0.22f), (5, 8), (0.16f, 0.24f), "#FFF1C2");
                (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.CircleEdge, 0.2f);
                (e.Look.Align, e.Look.Aspect) = (true, 3.5f);
                Drag(e, 6);
            });
            var main = Ring("Punch Impact", "#FFFFFF", 0.22f, 1.3f);
            Add(main, lines, SubEffectWhen.Together);
            return [main, lines];
        }),
        One("hit-sparks", "Hit Sparks", "Combat", "A burst of bright sparks, for metal on metal.", ParticleShape.Spark, Light, e =>
        {
            Once(e, 0.5f, 22);
            Start(e, (0.15f, 0.45f), (3, 9), (0.08f, 0.16f), "#FFE3A0");
            e.Shape.Kind = EmitterShape.Point;
            e.Main.Gravity = 0.8f;
            Colors(e, "#FFFFFF", "#FFC04D", "#FF6A0000");
            (e.Look.Align, e.Look.Aspect, e.Look.Stretch) = (true, 2, 1);
            Drag(e, 3);
        }),
        One("blood-splatter", "Splatter", "Combat", "Drops that fly and fall. Red for blood, green for slime: change the start color.", ParticleShape.Circle, Normal, e =>
        {
            Once(e, 0.6f, 24);
            Start(e, (0.4f, 0.9f), (1.5f, 5), (0.06f, 0.2f), "#B3131B", "#6E0A10");
            (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.1f, 130);
            e.Main.Gravity = 1.2f;
            Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            (e.Look.Align, e.Look.Stretch) = (true, 0.6f);
        }),
        One("projectile-trail", "Projectile Trail", "Combat", "Put it on something that flies: it leaves glowing embers behind.", ParticleShape.SoftCircle, Light, e =>
        {
            Forever(e, 20);
            e.Emission.RateOverDistance = 14;
            Start(e, (0.25f, 0.5f), (0, 0.4f), (0.25f, 0.4f), "#FFB04A");
            e.Shape.Kind = EmitterShape.Point;
            e.Shape.RandomPosition = 0.05f;
            Colors(e, "#FFFFFF", "#FF8A2A", "#B0200000");
            Sizes(e, 1, 0);
        }),
        Many("explosion", "Explosion", "Combat", "Flash, fire, smoke and flying pieces that leave smoke behind.", () =>
        {
            var flash = Effect("Explosion Flash", ParticleShape.SoftCircle, Light, e =>
            {
                Once(e, 0.2f, 1);
                Start(e, 0.16f, 0, 5, "#FFF3D0");
                e.Shape.Kind = EmitterShape.Point;
                Colors(e, "#FFFFFF", "#FFC66000");
            });
            var smoke = Effect("Explosion Smoke", ParticleShape.Smoke, Normal, e =>
            {
                Once(e, 0.3f, 22);
                e.Emission.Bursts[0].Time = 0.06f;
                Start(e, (0.9f, 1.8f), (0.6f, 2.6f), (0.8f, 1.6f), "#4A4542", "#77706A");
                (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.Circle, 0.5f);
                e.Main.Gravity = -0.06f;
                Colors(e, "#FFFFFF00", "#FFFFFFC0", "#FFFFFF60", "#FFFFFF00");
                Sizes(e, 0.5f, 1.3f, 1.7f);
                Drag(e, 2);
                Spin(e, 50);
            });
            var puff = Effect("Debris Smoke", ParticleShape.SoftCircle, Normal, e =>
            {
                Once(e, 0.2f, 0);
                Start(e, (0.3f, 0.6f), (0, 0.2f), (0.15f, 0.25f), "#6A625C");
                e.Shape.Kind = EmitterShape.Point;
                Colors(e, "#FFFFFF90", "#FFFFFF00");
            });
            var pieces = Debris("Explosion Debris", 14, "#3A332E", "#6B5A4A");
            Add(pieces, puff, SubEffectWhen.Hit, 4);
            var main = Effect("Explosion", ParticleShape.SoftCircle, Light, e =>
            {
                Once(e, 0.5f, 40);
                Start(e, (0.25f, 0.6f), (1, 6.5f), (0.7f, 1.5f), "#FFD98A");
                (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.Circle, 0.25f);
                Colors(e, "#FFF6D8", "#FFB43C", "#E8501A", "#5A120000");
                Sizes(e, 0.6f, 1.1f, 0.2f);
                Drag(e, 5);
            });
            Add(main, smoke, SubEffectWhen.Together);
            Add(main, flash, SubEffectWhen.Together);
            Add(main, pieces, SubEffectWhen.Together);
            return [main, smoke, flash, pieces, puff];
        }),
        Many("debris", "Debris", "Combat", "Pieces that fall, bounce and turn.", () => [Debris("Debris", 16, "#7A6A58", "#A8937A")]),
        Many("ground-impact", "Ground Impact", "Combat", "Dust to both sides and small stones, for something heavy that lands.", () =>
        {
            var stones = Debris("Impact Stones", 9, "#6B6156", "#93877A");
            stones.Main.Size = (0.06f, 0.13f);
            stones.Collision.GroundHeight = 0;
            var main = Effect("Ground Impact", ParticleShape.Smoke, Normal, e =>
            {
                Once(e, 0.6f, 30);
                Start(e, (0.5f, 1), (1.5f, 5), (0.4f, 0.8f), "#C9BCA6");
                (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.5f, 176);
                Colors(e, "#FFFFFFC0", "#FFFFFF60", "#FFFFFF00");
                Sizes(e, 0.6f, 1.4f);
                Drag(e, 5);
                Spin(e);
            });
            Add(main, stones, SubEffectWhen.Together);
            return [main, stones];
        }),
        // ---------------------------------------------------------------------------------------------- magic
        Many("energy-orb", "Energy Orb", "Magic", "A glowing ball that pulls in sparks.", () =>
        {
            var sparks = Effect("Orb Sparks", ParticleShape.Star, Light, e =>
            {
                Forever(e, 26);
                Start(e, (0.5f, 0.9f), 0, (0.12f, 0.26f), "#9FE8FF", "#7C8CFF");
                (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.CircleEdge, 1.1f);
                (e.Velocity.Enabled, e.Velocity.Radial, e.Velocity.Orbital) = (true, ParticleCurve.Line(-0.4f, -2.4f), 120);
                Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF");
                e.Main.Space = ParticleSpace.Local;
            });
            var main = Effect("Energy Orb", ParticleShape.SoftCircle, Light, e =>
            {
                Forever(e, 16);
                Start(e, (0.5f, 0.8f), (0, 0.15f), (0.8f, 1.2f), "#3AA0FF", "#6A5CFF");
                e.Shape.Kind = EmitterShape.Point;
                Colors(e, "#FFFFFF00", "#FFFFFFB0", "#FFFFFF00");
                e.Main.Space = ParticleSpace.Local;
            });
            Add(main, sparks, SubEffectWhen.Together);
            return [main, sparks];
        }),
        One("magic-projectile", "Magic Projectile", "Magic", "Put it on something that flies: stars with ribbons.", ParticleShape.Star, Light, e =>
        {
            Forever(e, 30);
            e.Emission.RateOverDistance = 5;
            Start(e, (0.4f, 0.8f), (0.2f, 0.9f), (0.18f, 0.4f), "#C58CFF", "#6FE0FF");
            e.Shape.Kind = EmitterShape.Point;
            Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            Sizes(e, 1, 0.2f);
            Swirl(e, 3, 0.8f);
            Spin(e, 200);
            (e.Trail.Enabled, e.Trail.Time, e.Trail.Width) = (true, 0.3f, ParticleCurve.Line(0.06f, 0));
        }),
        One("healing", "Healing", "Magic", "Soft green lights that rise around a character.", ParticleShape.Star, Light, e =>
        {
            Forever(e, 16);
            Start(e, (0.9f, 1.5f), (0.6f, 1.2f), (0.15f, 0.35f), "#7CFFB0", "#D8FF9A");
            (e.Shape.Kind, e.Shape.Size, e.Shape.Position) = (EmitterShape.Ellipse, new Vector2(1.6f, 0.4f), new Vector2(0, -0.5f));
            e.Shape.Kind = EmitterShape.Rectangle;
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF00");
            Sizes(e, 0.4f, 1, 0.3f);
            Spin(e, 60);
            e.Main.Space = ParticleSpace.Local;
        }),
        One("electric-aura", "Electric Aura", "Magic", "Flashes of lightning around an object.", ParticleShape.Bolt, Light, e =>
        {
            Forever(e, 24);
            Start(e, (0.06f, 0.14f), 0, (0.4f, 0.9f), "#CFEBFF", "#6FA8FF");
            e.Main.Rotation = (0, 360);
            (e.Shape.Kind, e.Shape.Radius, e.Shape.RingWidth) = (EmitterShape.Donut, 0.7f, 0.4f);
            Colors(e, "#FFFFFF", "#FFFFFF60");
            (e.Main.Space, e.Look.Aspect) = (ParticleSpace.Local, 0.8f);
        }),
        One("portal", "Portal", "Magic", "A spinning oval ring of light.", ParticleShape.SoftCircle, Light, e =>
        {
            Forever(e, 110);
            Start(e, (0.8f, 1.4f), 0, (0.16f, 0.34f), "#7A4DFF", "#34D8FF");
            (e.Shape.Kind, e.Shape.Size) = (EmitterShape.EllipseEdge, new Vector2(1.7f, 2.6f));
            (e.Velocity.Enabled, e.Velocity.Orbital, e.Velocity.Radial) = (true, 55, (-0.35f, 0.05f));
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF00");
            Sizes(e, 1, 0.3f);
            (e.Main.Space, e.Main.Prewarm, e.Main.Duration) = (ParticleSpace.Local, true, 2);
        }),
        Many("magical-explosion", "Magical Explosion", "Magic", "A bright ring, and stars that drift and swirl.", () =>
        {
            var stars = Effect("Magic Stars", ParticleShape.Star, Light, e =>
            {
                Once(e, 0.5f, 45);
                Start(e, (0.6f, 1.4f), (1.5f, 6), (0.15f, 0.45f), "#FF8CF0", "#7CC8FF");
                (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.Circle, 0.2f);
                Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF00");
                Sizes(e, 1, 0.1f);
                Drag(e, 3);
                Swirl(e, 3);
                Spin(e, 240);
            });
            var main = Ring("Magical Explosion", "#C9A0FF", 0.5f, 3.4f);
            Add(main, stars, SubEffectWhen.Together);
            return [main, stars];
        }),
        One("energy-beam", "Energy Beam", "Magic", "A straight beam to the right. Turn the object to aim it.", ParticleShape.SoftCircle, Light, e =>
        {
            Forever(e, 120);
            Start(e, 0.45f, (13, 16), (0.22f, 0.4f), "#58F0D8");
            (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle, e.Shape.Rotation) = (EmitterShape.Cone, 0.06f, 0, -90);
            Colors(e, "#FFFFFF", "#9FFFF0", "#20B0FF00");
            (e.Look.Align, e.Look.Aspect, e.Look.Stretch) = (true, 2.5f, 0.1f);
            (e.Main.Space, e.Main.Prewarm, e.Main.Duration) = (ParticleSpace.Local, true, 1);
        }),
        // ---------------------------------------------------------------------------------------------- nature
        One("waterfall-spray", "Waterfall Spray", "Nature", "Fine water that splashes up at the foot of a waterfall.", ParticleShape.SoftCircle, Normal, e =>
        {
            Forever(e, 70);
            Start(e, (0.6f, 1.2f), (1, 3), (0.15f, 0.5f), "#DCEFFF");
            (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 1.5f, 90);
            e.Main.Gravity = 0.45f;
            Colors(e, "#FFFFFF90", "#FFFFFF50", "#FFFFFF00");
            Sizes(e, 0.5f, 1.4f);
        }),
        One("falling-leaves", "Falling Leaves", "Nature", "Autumn leaves that sail down. Put it above the camera.", ParticleShape.Leaf, Normal, e =>
        {
            Forever(e, 4);
            Start(e, (6, 9), (0.7f, 1.2f), (0.22f, 0.4f), "#FFFFFF");
            (e.Main.ColorMode, e.Main.Colors) = (StartColorMode.Gradient, ParticleGradient.Of("#C8452A", "#E89A2E", "#D9C23A", "#8A6A2A"));
            e.Main.Rotation = (0, 360);
            (e.Shape.Kind, e.Shape.Length, e.Shape.Rotation) = (EmitterShape.Line, 18, 180);
            (e.Velocity.Enabled, e.Velocity.X) = (true, new ParticleValue(ParticleCurve.Through(0.8f, -0.8f, 0.8f, -0.8f, 0.8f), ParticleCurve.Through(-0.8f, 0.8f, -0.8f, 0.8f, -0.8f)));
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            Spin(e, 110);
            e.Main.Prewarm = true;
            e.Main.Duration = 8;
        }),
        One("fireflies", "Fireflies", "Nature", "Small lights that wander and blink.", ParticleShape.SoftCircle, Light, e =>
        {
            Forever(e, 4);
            Start(e, (3, 6), (0.1f, 0.4f), (0.1f, 0.2f), "#E6FF8A");
            (e.Shape.Kind, e.Shape.Size, e.Shape.RandomDirection) = (EmitterShape.Rectangle, new Vector2(9, 4), 1);
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF20", "#FFFFFF", "#FFFFFF20", "#FFFFFF", "#FFFFFF00");
            Swirl(e, 1.2f, 1.5f);
            Drag(e, 0.8f);
            e.Main.Prewarm = true;
        }),
        One("wind", "Wind", "Nature", "Thin lines that rush by. Put it left of the camera.", ParticleShape.Circle, Normal, e =>
        {
            Forever(e, 3);
            Start(e, (1.6f, 2.4f), (8, 11), 0.05f, "#FFFFFF");
            (e.Shape.Kind, e.Shape.Length, e.Shape.Rotation) = (EmitterShape.Line, 8, -90);
            (e.Velocity.Enabled, e.Velocity.Y) = (true, new ParticleValue(ParticleCurve.Through(0, 1.6f, -1.2f, 0.4f), ParticleCurve.Through(0, -1.4f, 1.6f, 0)));
            Colors(e, "#FFFFFF00", "#FFFFFF90", "#FFFFFF90", "#FFFFFF00");
            (e.Trail.Enabled, e.Trail.Time, e.Trail.Width, e.Trail.HideParticles) = (true, 0.4f, ParticleCurve.Through(0, 0.05f, 0), true);
        }),
        One("ash", "Ash", "Nature", "Grey flakes and a few embers that float up.", ParticleShape.Circle, Normal, e =>
        {
            Forever(e, 16);
            Start(e, (4, 7), (0.3f, 0.8f), (0.04f, 0.11f), "#9A9590");
            (e.Main.ColorMode, e.Main.Colors) = (StartColorMode.Gradient, new ParticleGradient([(0, Color.Parse("#6E6A66")), (0.8f, Color.Parse("#B8B2AB")), (0.85f, Color.Parse("#FF8A3C")), (1, Color.Parse("#FFB060"))], [(0, 1)]));
            (e.Shape.Kind, e.Shape.Length) = (EmitterShape.Line, 14);
            Colors(e, "#FFFFFF00", "#FFFFFF", "#FFFFFF", "#FFFFFF00");
            Swirl(e, 0.9f, 2);
            e.Main.Prewarm = true;
        }),
        One("sandstorm", "Sandstorm", "Nature", "Clouds of sand from the left. Put it left of the camera.", ParticleShape.Smoke, Normal, e =>
        {
            Forever(e, 45);
            Start(e, (2, 3), (7, 11), (1.4f, 3), "#D9B27C", "#B98F5A");
            e.Main.Rotation = (0, 360);
            (e.Shape.Kind, e.Shape.Length, e.Shape.Rotation) = (EmitterShape.Line, 11, -90);
            Colors(e, "#FFFFFF00", "#FFFFFF60", "#FFFFFF60", "#FFFFFF00");
            Swirl(e, 2, 2);
            Spin(e, 70);
            e.Main.Prewarm = true;
        }),
        One("fog", "Fog", "Nature", "Wide, slow banks of fog.", ParticleShape.Smoke, Normal, e =>
        {
            Forever(e, 3);
            Start(e, (7, 11), (0.1f, 0.4f), (3, 5), "#CBD3DC");
            e.Main.Rotation = (0, 360);
            (e.Shape.Kind, e.Shape.Size, e.Shape.RandomDirection) = (EmitterShape.Rectangle, new Vector2(12, 2), 1);
            Colors(e, "#FFFFFF00", "#FFFFFF50", "#FFFFFF50", "#FFFFFF00");
            Spin(e, 6);
            (e.Main.Prewarm, e.Main.Duration) = (true, 10);
        }),
    ];

    /// <summary>The effect a new particle system starts with.</summary>
    public static ParticlePreset Default => All.First(p => p.Id == "fire");

    private static void Fire(ParticleEffect e)
    {
        Forever(e, 80);
        Start(e, (0.5f, 1.1f), (1.2f, 2.6f), (0.4f, 0.8f), "#FF9A3C9A");
        (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.35f, 14);
        Colors(e, "#FFE9A800", "#FFC24A", "#FF6A1A", "#8A1A0000");
        Sizes(e, 0.7f, 1, 0.15f);
        Swirl(e, 1.2f, 0.9f);
    }

    internal static ParticleEffect Ring(string name, string color, float seconds, float size) => Effect(name, ParticleShape.Ring, Light, e =>
    {
        Once(e, seconds, 1);
        Start(e, seconds, 0, size, color);
        e.Shape.Kind = EmitterShape.Point;
        Colors(e, "#FFFFFF", "#FFFFFFB0", "#FFFFFF00");
        Sizes(e, 0.15f, 0.8f, 1);
    });

    private static ParticleEffect Debris(string name, int count, string color, string color2) => Effect(name, ParticleShape.Square, Normal, e =>
    {
        Once(e, 0.5f, count);
        Start(e, (1.2f, 2), (3, 7.5f), (0.08f, 0.22f), color, color2);
        e.Main.Rotation = (0, 360);
        (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle) = (EmitterShape.Cone, 0.2f, 130);
        e.Main.Gravity = 1.4f;
        Colors(e, "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF00");
        Spin(e, 400);
        (e.Collision.Enabled, e.Collision.With, e.Collision.GroundHeight, e.Collision.Bounce, e.Collision.Friction) = (true, CollideWith.Ground, -1, 0.35f, 0.4f);
    });

    // ------------------------------------------------------------------------------------------------ helpers

    private static ParticlePreset One(string id, string name, string category, string description, ParticleShape shape, SpriteBlend blend, Action<ParticleEffect> set) =>
        new(id, name, category, description, () => WithControls([Effect(name, shape, blend, set)]));

    private static ParticlePreset Many(string id, string name, string category, string description, Func<IReadOnlyList<ParticleEffect>> build) => new(id, name, category, description, () => WithControls(build()));

    private static IReadOnlyList<ParticleEffect> WithControls(IReadOnlyList<ParticleEffect> effects)
    {
        SimpleControls.Add(effects);
        return effects;
    }

    internal static ParticleEffect Effect(string name, ParticleShape shape, SpriteBlend blend, Action<ParticleEffect> set)
    {
        var e = new ParticleEffect { Name = name };
        (e.Look.Shape, e.Look.Blend, e.Color.Enabled) = (shape, blend, false);
        set(e);
        return e;
    }

    internal static void Once(ParticleEffect e, float duration, int count)
    {
        (e.Main.Loop, e.Main.Duration, e.Emission.Rate) = (false, duration, 0);
        if (count > 0) e.Emission.Bursts.Add(new ParticleBurst { Count = count });
        e.Main.MaxParticles = Math.Max(200, count * 4); // room for several hits at once
    }

    internal static void Forever(ParticleEffect e, float rate) => (e.Main.Loop, e.Emission.Rate) = (true, rate);

    internal static void Start(ParticleEffect e, ParticleValue life, ParticleValue speed, ParticleValue size, string color, string? color2 = null)
    {
        (e.Main.Lifetime, e.Main.Speed, e.Main.Size, e.Main.Color) = (life, speed, size, Color.Parse(color));
        if (color2 is not null) (e.Main.ColorMode, e.Main.Color2) = (StartColorMode.TwoColors, Color.Parse(color2));
    }

    internal static void Colors(ParticleEffect e, params string[] colors) => (e.Color.Enabled, e.Color.Colors) = (true, ParticleGradient.Of(colors));
    internal static void Sizes(ParticleEffect e, params float[] sizes) => (e.Size.Enabled, e.Size.Size) = (true, ParticleCurve.Through(sizes));
    internal static void Drag(ParticleEffect e, float drag) => (e.Force.Enabled, e.Force.Drag) = (true, drag);
    internal static void Swirl(ParticleEffect e, float strength, float size = 1.5f) => (e.Force.Enabled, e.Force.Noise, e.Force.NoiseSize) = (true, strength, size);

    internal static void Spin(ParticleEffect e, float degrees = 90)
    {
        (e.Rotation.Enabled, e.Rotation.Spin) = (true, (-degrees, degrees));
        if (e.Main.Rotation is { Mode: ValueMode.Fixed, Min: 0 }) e.Main.Rotation = (0, 360);
    }

    internal static void Add(ParticleEffect e, ParticleEffect other, SubEffectWhen when, float count = 1)
    {
        e.SubEffects.Enabled = true;
        e.SubEffects.Effects.Add(new SubEffect { When = when, Effect = new AssetRef(other.Id), Count = count });
    }
}
