using System.Numerics;
using System.Runtime.CompilerServices;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.SceneManagement;

namespace Tessera.Particles;

/// <summary>
/// The live particles of one effect, one array per quantity. Particles stay in the order they were born. The arrays grow
/// up to the effect's limit and are then reused, so a running effect does not allocate memory.
/// </summary>
public sealed class ParticleStore(int capacity, bool trails, int trailPoints = ParticleStore.TrailPoints)
{
    /// <summary>Points remembered per ribbon, unless the effect wants more or fewer.</summary>
    public const int TrailPoints = 12;
    public const int MaxTrailPoints = 64;

    public int Count;
    public readonly int Capacity = capacity;
    public Vector2[] Position = [], Velocity = [], Motion = [];
    public float[] Age = [], Lifetime = [], Size = [], Rotation = [];
    public Color[] StartColor = [];
    /// <summary>Random number of each particle; everything random about it comes from this.</summary>
    public uint[] Seed = [];
    public Vector2[] Trail = [];
    public byte[] TrailCount = [];

    public bool HasTrails { get; } = trails;
    /// <summary>Points remembered per ribbon of this effect.</summary>
    public int Points { get; } = Math.Clamp(trailPoints, 2, MaxTrailPoints);

    internal void Reserve(int count)
    {
        if (count <= Position.Length) return;
        int n = Math.Min(Capacity, Math.Max(count, Math.Max(32, Position.Length * 2)));
        Array.Resize(ref Position, n); Array.Resize(ref Velocity, n); Array.Resize(ref Motion, n);
        Array.Resize(ref Age, n); Array.Resize(ref Lifetime, n); Array.Resize(ref Size, n); Array.Resize(ref Rotation, n);
        Array.Resize(ref StartColor, n); Array.Resize(ref Seed, n);
        if (!HasTrails) return;
        Array.Resize(ref Trail, n * Points);
        Array.Resize(ref TrailCount, n);
    }

    /// <summary>Goes on with the particles of another store, as many as fit. Ribbons of another length start again.</summary>
    internal void TakeOver(ParticleStore other)
    {
        Count = Math.Min(other.Count, Capacity);
        (Position, Velocity, Motion, Age, Lifetime, Size) = (other.Position, other.Velocity, other.Motion, other.Age, other.Lifetime, other.Size);
        (Rotation, StartColor, Seed) = (other.Rotation, other.StartColor, other.Seed);
        if (!HasTrails) return;
        bool same = other.HasTrails && other.Points == Points;
        Trail = same ? other.Trail : new Vector2[Position.Length * Points];
        TrailCount = same ? other.TrailCount : new byte[Position.Length];
    }

    internal void Move(int from, int to)
    {
        Position[to] = Position[from]; Velocity[to] = Velocity[from]; Motion[to] = Motion[from];
        Age[to] = Age[from]; Lifetime[to] = Lifetime[from]; Size[to] = Size[from]; Rotation[to] = Rotation[from];
        StartColor[to] = StartColor[from]; Seed[to] = Seed[from];
        if (!HasTrails) return;
        Array.Copy(Trail, from * Points, Trail, to * Points, Points);
        TrailCount[to] = TrailCount[from];
    }

    /// <summary>A random number from 0 to 1 that stays the same for a particle and <paramref name="salt"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Random(int i, uint salt) => Hash(Seed[i] + salt * 0x9E3779B9u);

    internal static float Hash(uint h)
    {
        unchecked
        {
            h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
            return (h >> 8) / (float)0x1000000;
        }
    }
}

/// <summary>What a step gets to work with. Positions are in the space of the simulation: the world, or the object for local effects.</summary>
public sealed class ParticleContext
{
    public ParticleStore Particles = null!;
    /// <summary>Seconds of this step.</summary>
    public float Delta;
    /// <summary>Seconds since the effect started.</summary>
    public float Time;
    /// <summary>How far the current round is, 0..1.</summary>
    public float Round;
    /// <summary>From the object to the space of the simulation.</summary>
    public Matrix3x2 Emitter = Matrix3x2.Identity;
    /// <summary>How far the emitter moved in this step.</summary>
    public Vector2 EmitterMoved;
    /// <summary>Speed of the object, for effects in world space.</summary>
    public Vector2 EmitterVelocity;
    /// <summary>Particles made since the start, for shapes that are filled in order.</summary>
    public int Born;
    /// <summary>How much "Whole effect" and layers enlarge distances that are not part of <see cref="Emitter"/>, such as speeds and forces.</summary>
    public float Units = 1;
    /// <summary>How far layers turn the pictures of particles in world space, in radians. It is added when they are drawn.</summary>
    public float Turn;
    /// <summary>Size of the object; applies to size and speed of new particles.</summary>
    public float Scale = 1;
    public Vector2 Center;
    /// <summary>The direction things fall in.</summary>
    public Vector2 Down = -Vector2.UnitY;
    /// <summary>From the simulation to the world (not the identity for local effects).</summary>
    public Matrix3x2 ToWorld = Matrix3x2.Identity;
    public IPhysicsWorld2D? Physics;
    public GameObject? Owner;
    public ParticleTuning Tuning = new();
    /// <summary>Speed and color new particles take over from the particle that started them.</summary>
    public Vector2 Inherited;
    public Color InheritedColor = Color.White;
    internal ParticleEvents Events = null!;
}

/// <summary>Changes one object makes to its effect, without changing the effect itself. 1 is "as designed".</summary>
public sealed class ParticleTuning
{
    public float Rate = 1, Size = 1, Speed = 1, Lifetime = 1;
    public Color Tint = Color.White;
}

/// <summary>Things that happened to particles in a step, for added effects. Surplus events of one step are dropped.</summary>
internal sealed class ParticleEvents
{
    public readonly (SubEffectWhen When, Vector2 Position, Vector2 Velocity, Color Color)[] Items = new (SubEffectWhen, Vector2, Vector2, Color)[512];
    public int Count;
    public bool Hit;
    public bool WantBirth, WantDeath, WantHit, WantAlive;

    public void Add(SubEffectWhen when, Vector2 position, Vector2 velocity, Color color)
    {
        if (Count < Items.Length) Items[Count++] = (when, position, velocity, color);
    }
}

/// <summary>
/// One operation on a range of particles. An effect is a list of these. Modules are turned into steps by
/// <see cref="ParticleProgram.Compile"/>; other sources of effects can make the same steps.
/// </summary>
public interface IParticleStep
{
    /// <summary>Works on particles <paramref name="from"/> up to (not including) <paramref name="to"/>.</summary>
    void Run(ParticleContext c, int from, int to);
}

/// <summary>A <see cref="ParticleValue"/> prepared for reading it thousands of times.</summary>
public readonly struct Sampler
{
    private readonly float _a, _b;
    private readonly float[]? _curve, _curve2;

    public Sampler(ParticleValue v) => (_a, _b, _curve, _curve2) = (v.Min, v.Max - v.Min, v.Curve?.Baked, v.Curve2?.Baked);

    /// <summary>Always 0.</summary>
    public bool IsZero => _curve is null && _a == 0 && _b == 0;
    public bool IsOne => _curve is null && _a == 1 && _b == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float At(float t, float random)
    {
        if (_curve is null) return _a + _b * random;
        float v = Read(_curve, t);
        return _curve2 is null ? v : v + (Read(_curve2, t) - v) * random;
    }

    private static float Read(float[] c, float t)
    {
        t = Math.Clamp(t, 0, 1) * ParticleCurve.Samples;
        int i = Math.Min((int)t, ParticleCurve.Samples - 1);
        return c[i] + (c[i + 1] - c[i]) * (t - i);
    }
}

/// <summary>
/// The runnable form of an effect: steps for new particles, steps for every moment of their life, and how they are drawn.
/// Does not change, so any number of objects can play the same program.
/// </summary>
public sealed class ParticleProgram
{
    /// <summary>How deep effects can add effects.</summary>
    public const int MaxDepth = 3;
    /// <summary>Units per second squared of "Gravity 1".</summary>
    public const float GravityStrength = 10;

    public ParticleEffect Effect { get; }
    public IReadOnlyList<IParticleStep> Birth { get; }
    public IReadOnlyList<IParticleStep> Update { get; }
    /// <summary>The effects that are played too. Index is the place in the list of the effect, also when others before it are not shown.</summary>
    public IReadOnlyList<(SubEffect Settings, ParticleProgram Program, Sampler Count, int Index)> Added { get; }

    internal readonly Sampler StartDelay, Rate, RateOverDistance, SizeX, SizeY, TrailWidth, Aspect;
    internal readonly Sampler[] BurstCounts;
    internal readonly Color[]? Colors, SpeedColors, TrailColors;

    private ParticleProgram(ParticleEffect e, List<IParticleStep> birth, List<IParticleStep> update, List<(SubEffect, ParticleProgram, Sampler, int)> added)
    {
        (Effect, Birth, Update, Added) = (e, birth, update, added);
        StartDelay = new(e.Main.StartDelay);
        Rate = new(e.Emission.Enabled ? e.Emission.Rate : 0);
        RateOverDistance = new(e.Emission.Enabled ? e.Emission.RateOverDistance : 0);
        BurstCounts = e.Emission.Enabled ? e.Emission.Bursts.Select(b => new Sampler(b.Count)).ToArray() : [];
        SizeX = new(e.Size.Enabled ? e.Size.Size : 1);
        SizeY = e.Size.Enabled && e.Size.Separate ? new(e.Size.SizeY) : SizeX;
        Colors = e.Color.Enabled ? e.Color.Colors.Bake() : null;
        SpeedColors = e.Color.Enabled && e.Color.BySpeed ? e.Color.SpeedColors.Bake() : null;
        TrailWidth = new(e.Trail.Width);
        Aspect = new(e.Look.Aspect);
        TrailColors = e.Trail.Enabled ? e.Trail.Colors.Bake() : null;
    }

    /// <summary>Makes the program of <paramref name="source"/>. Later changes to the effect do not change it.</summary>
    /// <param name="source">The effect.</param>
    /// <param name="library">Where the effects it adds are.</param>
    /// <param name="values">Values for the controls of the effect.</param>
    public static ParticleProgram Compile(ParticleEffect source, ParticleEffectLibrary? library = null, EffectValues? values = null) => Compile(source, library, 0, values ?? EffectValues.None);

    private static ParticleProgram Compile(ParticleEffect source, ParticleEffectLibrary? library, int depth, EffectValues values)
    {
        var e = source.Snapshot();
        var solver = new EffectSolver(e, values);
        solver.Apply();
        var m = e.Main;
        var birth = new List<IParticleStep> { new ShapeStep(e.Shape.Enabled ? e.Shape : new ShapeModule { Kind = EmitterShape.Point }), new StartStep(m) };
        var update = new List<IParticleStep>();
        if (new Sampler(m.Gravity) is { IsZero: false } g) update.Add(new GravityStep(g));
        if (e.Force.Enabled)
        {
            var (x, y, noise, drag) = (new Sampler(e.Force.X), new Sampler(e.Force.Y), new Sampler(e.Force.Noise), new Sampler(e.Force.Drag));
            if (!x.IsZero || !y.IsZero) update.Add(new WindStep(x, y));
            if (e.Force.Magnet != 0 || e.Force.Whirl != 0 || e.Force.Swallow > 0) update.Add(new MagnetStep(e.Force));
            if (!noise.IsZero) update.Add(new NoiseStep(noise, e.Force));
            if (!drag.IsZero) update.Add(new DragStep(drag));
        }
        if (e.Rotation.Enabled) update.Add(new SpinStep(new Sampler(e.Rotation.Spin), e.Rotation.Roll));
        update.Add(new MoveStep(e.Velocity.Enabled ? e.Velocity : null));
        if (e.Collision.Enabled) update.Add(new CollisionStep(e.Collision));

        var added = new List<(SubEffect, ParticleProgram, Sampler, int)>();
        if (e.SubEffects.Enabled && library is not null && depth < MaxDepth)
            for (int i = 0; i < e.SubEffects.Effects.Count; i++)
                if (e.SubEffects.Effects[i] is { Shown: true } s && library.Get(s.Effect.Id) is { } sub)
                    added.Add((s, Compile(sub, library, depth + 1, solver.For(s)), new Sampler(s.Count), i));
        return new ParticleProgram(e, birth, update, added);
    }
}

/// <summary>Places new particles inside the shape and gives them a direction (a velocity of length 1).</summary>
internal sealed class ShapeStep(ShapeModule s) : IParticleStep
{
    private readonly float _sin = MathF.Sin(s.Rotation * MathF.PI / 180), _cos = MathF.Cos(s.Rotation * MathF.PI / 180);
    private readonly float _flightSin = MathF.Sin((s.Rotation + s.DirectionTurn) * MathF.PI / 180), _flightCos = MathF.Cos((s.Rotation + s.DirectionTurn) * MathF.PI / 180);

    /// <summary>The place of the next particle along the shape, 0..1.</summary>
    private float Next(ParticleContext c)
    {
        int n = Math.Max(1, s.Places), round = s.Order == PlaceOrder.BackAndForth ? n * 2 : n, at = c.Born % round;
        c.Born = at + 1;
        return ((at < n ? at : n * 2 - 1 - at) + 0.5f) / n;
    }

    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        for (int i = from; i < to; i++)
        {
            float r1 = s.Order == PlaceOrder.Random ? p.Random(i, 1) : Next(c), r2 = p.Random(i, 2);
            var (sin, cos) = MathF.SinCos(r1 * s.Arc * (MathF.PI / 180));
            Vector2 at, dir = new(cos, sin);
            switch (s.Kind)
            {
                case EmitterShape.Circle: at = dir * (s.Radius * MathF.Sqrt(r2)); break;
                case EmitterShape.CircleEdge: at = dir * s.Radius; break;
                case EmitterShape.Donut: at = dir * MathF.Max(0, s.Radius + (r2 - 0.5f) * s.RingWidth); break;
                case EmitterShape.Ellipse: at = dir * s.Size * (0.5f * MathF.Sqrt(r2)); break;
                case EmitterShape.EllipseEdge: at = dir * s.Size * 0.5f; break;
                case EmitterShape.Polygon:
                    at = OnPolygon(r1);
                    dir = at.LengthSquared() > 1e-12f ? Vector2.Normalize(at) : Vector2.UnitY;
                    break;
                case EmitterShape.Spiral:
                    (sin, cos) = MathF.SinCos(r1 * s.Windings * MathF.Tau);
                    (at, dir) = (new Vector2(cos, sin) * (s.Radius * r1), new Vector2(cos, sin));
                    break;
                case EmitterShape.Rectangle: (at, dir) = (new Vector2(r1 - 0.5f, r2 - 0.5f) * s.Size, Vector2.UnitY); break;
                case EmitterShape.RectangleEdge: (at, dir) = (OnEdge(r1), Vector2.UnitY); break;
                case EmitterShape.Line: (at, dir) = (new Vector2((r1 - 0.5f) * s.Length, 0), Vector2.UnitY); break;
                case EmitterShape.Cone:
                    (sin, cos) = MathF.SinCos((r2 - 0.5f) * s.Angle * (MathF.PI / 180));
                    (at, dir) = (new Vector2((r1 * 2 - 1) * s.Radius, 0), new Vector2(sin, cos));
                    break;
                default: at = Vector2.Zero; break;
            }
            if (s.RandomDirection > 0)
            {
                var (rs, rc) = MathF.SinCos(p.Random(i, 3) * MathF.Tau);
                dir = Vector2.Lerp(dir, new Vector2(rc, rs), s.RandomDirection);
                dir = dir.LengthSquared() > 1e-8f ? Vector2.Normalize(dir) : new Vector2(rc, rs);
            }
            if (s.RandomPosition > 0)
            {
                var (rs, rc) = MathF.SinCos(p.Random(i, 4) * MathF.Tau);
                at += new Vector2(rc, rs) * (s.RandomPosition * MathF.Sqrt(p.Random(i, 5)));
            }
            at = new Vector2(at.X * _cos - at.Y * _sin, at.X * _sin + at.Y * _cos) + s.Position;
            dir = new Vector2(dir.X * _flightCos - dir.Y * _flightSin, dir.X * _flightSin + dir.Y * _flightCos);
            // New particles are spread along the way the object moved, so a fast object leaves no gaps.
            p.Position[i] = Vector2.Transform(at, c.Emitter) - c.EmitterMoved * p.Random(i, 6);
            var d = Vector2.TransformNormal(dir, c.Emitter);
            p.Velocity[i] = d.LengthSquared() > 1e-12f ? Vector2.Normalize(d) : dir;
        }
    }

    /// <summary>A place on the edge of a polygon or star with a corner at the top.</summary>
    private Vector2 OnPolygon(float r)
    {
        int corners = Math.Clamp(s.Corners, 3, 64), sides = s.StarDepth > 0 ? corners * 2 : corners;
        float at = r * sides;
        int side = Math.Min((int)at, sides - 1);
        Vector2 Corner(int k)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI / 2 + k * MathF.Tau / sides);
            return new Vector2(cos, sin) * (s.StarDepth > 0 && k % 2 == 1 ? s.Radius * MathF.Cos(MathF.PI / corners) * (1 - s.StarDepth) : s.Radius);
        }
        return Vector2.Lerp(Corner(side), Corner(side + 1), at - side);
    }

    private Vector2 OnEdge(float r)
    {
        float w = MathF.Max(0, s.Size.X), h = MathF.Max(0, s.Size.Y), d = r * 2 * (w + h);
        if (d < w) return new Vector2(d - w / 2, h / 2);
        if ((d -= w) < h) return new Vector2(w / 2, h / 2 - d);
        if ((d -= h) < w) return new Vector2(w / 2 - d, -h / 2);
        return new Vector2(-w / 2, d - w - h / 2);
    }
}

/// <summary>Lifetime, speed, size, angle and color of new particles.</summary>
internal sealed class StartStep(MainModule m) : IParticleStep
{
    private readonly Sampler _life = new(m.Lifetime), _speed = new(m.Speed), _size = new(m.Size), _rotation = new(m.Rotation);
    private readonly Color[]? _colors = m.ColorMode == StartColorMode.Gradient ? m.Colors.Bake() : null;

    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        for (int i = from; i < to; i++)
        {
            p.Age[i] = 0;
            p.Lifetime[i] = MathF.Max(0.01f, _life.At(c.Round, p.Random(i, 10)) * c.Tuning.Lifetime);
            p.Velocity[i] = p.Velocity[i] * (_speed.At(c.Round, p.Random(i, 11)) * c.Tuning.Speed * c.Scale) + c.Inherited + c.EmitterVelocity * m.InheritSpeed;
            p.Motion[i] = p.Velocity[i];
            p.Size[i] = _size.At(c.Round, p.Random(i, 12)) * c.Tuning.Size * c.Scale;
            p.Rotation[i] = _rotation.At(c.Round, p.Random(i, 13)) * (MathF.PI / 180);
            if (m.StartForward && p.Motion[i].LengthSquared() > 1e-10f) p.Rotation[i] += MathF.Atan2(p.Motion[i].Y, p.Motion[i].X) - c.Turn;
            var color = m.Color;
            float r = p.Random(i, 14);
            if (_colors is not null) color = _colors[(int)(r * ParticleGradient.Samples)];
            else if (m.ColorMode == StartColorMode.TwoColors)
                color = new Color(color.R + (m.Color2.R - color.R) * r, color.G + (m.Color2.G - color.G) * r, color.B + (m.Color2.B - color.B) * r, color.A + (m.Color2.A - color.A) * r);
            var t = c.InheritedColor;
            p.StartColor[i] = new Color(color.R * t.R, color.G * t.G, color.B * t.B, color.A * t.A);
        }
    }
}

internal sealed class GravityStep(Sampler gravity) : IParticleStep
{
    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        var pull = c.Down * (ParticleProgram.GravityStrength * c.Delta * c.Units);
        for (int i = from; i < to; i++) p.Velocity[i] += pull * gravity.At(p.Age[i] / p.Lifetime[i], p.Random(i, 20));
    }
}

internal sealed class WindStep(Sampler x, Sampler y) : IParticleStep
{
    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        for (int i = from; i < to; i++)
        {
            float t = p.Age[i] / p.Lifetime[i];
            p.Velocity[i] += new Vector2(x.At(t, p.Random(i, 21)), y.At(t, p.Random(i, 22))) * (c.Delta * c.Units);
        }
    }
}

internal sealed class MagnetStep(ForceModule f) : IParticleStep
{
    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        var at = Vector2.Transform(f.MagnetPosition, c.Emitter);
        float reach = f.MagnetRadius * c.Scale;
        for (int i = from; i < to; i++)
        {
            var d = at - p.Position[i];
            float length = d.Length();
            if (length < f.Swallow * c.Scale) { p.Age[i] = p.Lifetime[i]; continue; }
            if (length < 1e-4f || (reach > 0 && length > reach)) continue;
            float strength = (reach > 0 ? 1 - length / reach : 1) * c.Delta * c.Units / length;
            p.Velocity[i] += (d * f.Magnet + new Vector2(d.Y, -d.X) * f.Whirl) * strength;
        }
    }
}

/// <summary>Turbulence: pushes along the contour lines of a noise field, so particles swirl instead of bunching up.</summary>
internal sealed class NoiseStep(Sampler strength, ForceModule f) : IParticleStep
{
    public void Run(ParticleContext c, int from, int to)
    {
        const float e = 0.15f;
        var p = c.Particles;
        float k = 1 / (f.NoiseSize * c.Units), drift = c.Time * f.NoiseSpeed;
        for (int i = from; i < to; i++)
        {
            float x = p.Position[i].X * k + 31.7f, y = p.Position[i].Y * k + drift;
            var push = Vector2.Zero;
            for (int layer = 0; layer < f.NoiseDetail; layer++)
            {
                float n = ParticleShapes.Noise(x, y), nx = ParticleShapes.Noise(x + e, y), ny = ParticleShapes.Noise(x, y + e);
                push += new Vector2(ny - n, n - nx) / (1 << layer);
                (x, y) = (x * 2 + 17.3f, y * 2 + 5.1f);
            }
            p.Velocity[i] += push * (c.Units * strength.At(p.Age[i] / p.Lifetime[i], p.Random(i, 23)) * c.Delta * (1.2f / e));
        }
    }
}

internal sealed class DragStep(Sampler drag) : IParticleStep
{
    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        for (int i = from; i < to; i++) p.Velocity[i] *= MathF.Exp(-MathF.Max(0, drag.At(p.Age[i] / p.Lifetime[i], p.Random(i, 24))) * c.Delta);
    }
}

internal sealed class SpinStep(Sampler spin, float roll) : IParticleStep
{
    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        for (int i = from; i < to; i++) p.Rotation[i] += spin.At(p.Age[i] / p.Lifetime[i], p.Random(i, 25)) * (MathF.PI / 180) * c.Delta;
        if (roll == 0) return;
        float turn = roll / c.Units * (MathF.PI / 180) * c.Delta;
        for (int i = from; i < to; i++) p.Rotation[i] -= MathF.CopySign(p.Motion[i].Length(), p.Motion[i].X) * turn; // to the right is clockwise
    }
}

/// <summary>Moves particles by their velocity and the extra movement of "Velocity over lifetime".</summary>
internal sealed class MoveStep(VelocityModule? v) : IParticleStep
{
    private readonly Sampler _x = new(v?.X ?? 0), _y = new(v?.Y ?? 0), _radial = new(v?.Radial ?? 0), _orbit = new(v?.Orbital ?? 0), _factor = new(v?.SpeedFactor ?? 1), _limit = new(v?.MaxSpeed ?? 0);

    public void Run(ParticleContext c, int from, int to)
    {
        var p = c.Particles;
        if (v is null)
        {
            for (int i = from; i < to; i++) { p.Motion[i] = p.Velocity[i]; p.Position[i] += p.Velocity[i] * c.Delta; }
            return;
        }
        bool around = !_radial.IsZero || !_orbit.IsZero;
        var middle = v.Middle == Vector2.Zero ? c.Center : Vector2.Transform(v.Middle, c.Emitter);
        for (int i = from; i < to; i++)
        {
            float t = p.Age[i] / p.Lifetime[i];
            var speed = p.Velocity[i] + new Vector2(_x.At(t, p.Random(i, 26)), _y.At(t, p.Random(i, 27))) * c.Units;
            float factor = _factor.At(t, p.Random(i, 30));
            if (around)
            {
                var d = p.Position[i] - middle;
                if (d.LengthSquared() > 1e-8f) speed += Vector2.Normalize(d) * (_radial.At(t, p.Random(i, 28)) * c.Units);
                speed *= factor;
                // Straight to the next place on the circle. Moving along the tangent would spiral outwards when it is fast.
                var (sin, cos) = MathF.SinCos(_orbit.At(t, p.Random(i, 29)) * factor * c.Delta * (MathF.PI / 180));
                speed += new Vector2(d.X * (cos - 1) - d.Y * sin, d.X * sin + d.Y * (cos - 1)) / c.Delta;
            }
            else speed *= factor;
            if (v.Limit && MathF.Max(0, _limit.At(t, p.Random(i, 35))) * c.Units is var most && speed.LengthSquared() > most * most) speed *= most / speed.Length();
            p.Motion[i] = speed;
            p.Position[i] += speed * c.Delta;
        }
    }
}

internal sealed class CollisionStep(CollisionModule m) : IParticleStep
{
    public void Run(ParticleContext c, int from, int to)
    {
        if (m.With == CollideWith.SceneObjects && c.Physics is null) return;
        var p = c.Particles;
        bool local = !c.ToWorld.IsIdentity;
        Matrix3x2 back = Matrix3x2.Identity;
        if (local && !Matrix3x2.Invert(c.ToWorld, out back)) return;
        float floor = m.GroundHeight * c.Scale + c.Center.Y;
        for (int i = from; i < to; i++)
        {
            var moved = p.Motion[i] * c.Delta;
            float radius = p.Size[i] * m.Radius;
            Vector2 normal, stop;
            if (m.With == CollideWith.Ground)
            {
                if (p.Position[i].Y - radius >= floor || p.Motion[i].Y >= 0) continue;
                (normal, stop) = (Vector2.UnitY, new Vector2(p.Position[i].X, floor + radius));
            }
            else
            {
                var end = p.Position[i];
                var start = end - moved;
                if (local) (start, end) = (Vector2.Transform(start, c.ToWorld), Vector2.Transform(end, c.ToWorld));
                var way = end - start;
                float length = way.Length();
                if (length < 1e-6f) continue;
                // Distance 0 means it started inside something: let it out instead of holding it there.
                if (c.Physics!.Raycast(start, way, length + radius, m.Layers, c.Owner) is not { Distance: > 0 } hit) continue;
                normal = hit.Normal;
                stop = hit.Point + normal * MathF.Max(radius, 0.001f);
                if (local) (normal, stop) = (Vector2.Normalize(Vector2.TransformNormal(normal, back)), Vector2.Transform(stop, back));
            }
            var speed = p.Velocity[i];
            float into = Vector2.Dot(speed, normal);
            if (into < 0)
            {
                var along = speed - normal * into;
                float up = -into * m.Bounce;
                p.Velocity[i] = along * (1 - m.Friction) + normal * (up < 0.15f ? 0 : up); // tiny bounces end, or particles would tremble
                if (m.Roughness > 0 && up >= 0.15f)
                {
                    // Every hit needs another random direction, which still leads away from the surface.
                    var (sin, cos) = MathF.SinCos((ParticleStore.Hash(p.Seed[i] ^ (uint)BitConverter.SingleToInt32Bits(p.Age[i])) - 0.5f) * MathF.PI);
                    var away = new Vector2(normal.X * cos - normal.Y * sin, normal.X * sin + normal.Y * cos) * p.Velocity[i].Length();
                    p.Velocity[i] = Vector2.Lerp(p.Velocity[i], away, m.Roughness);
                }
            }
            p.Position[i] = stop;
            p.Motion[i] = p.Velocity[i];
            if (into > -0.2f) continue; // resting on the surface is not a hit
            c.Events.Hit = true;
            if (c.Events.WantHit) c.Events.Add(SubEffectWhen.Hit, stop, p.Velocity[i], p.StartColor[i]);
            p.Age[i] = m.Kill ? p.Lifetime[i] : p.Age[i] + p.Lifetime[i] * m.LifeLost;
        }
    }
}
