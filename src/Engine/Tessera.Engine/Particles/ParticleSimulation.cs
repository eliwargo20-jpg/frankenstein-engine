using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.Particles;

/// <summary>Where an effect is and what it can hit.</summary>
public readonly record struct EmitterPose(Matrix3x2 World, IPhysicsWorld2D? Physics = null, GameObject? Owner = null)
{
    /// <summary>The 2D part of an object's world matrix.</summary>
    public static Matrix3x2 From(in Matrix4x4 m) => new(m.M11, m.M12, m.M21, m.M22, m.M41, m.M42);
}

/// <summary>Keeps all effects of a game together below a limit, so no effect can use up the computer. New particles above it are skipped.</summary>
public sealed class ParticleBudget
{
    public const int DefaultLimit = 50000;
    public int Limit { get; set; } = DefaultLimit;
    /// <summary>Particles of the last frame, plus those made since.</summary>
    public int Alive { get; internal set; }
    private readonly HashSet<ParticleSimulation> _seen = new();
    private long _frame = -1;

    internal void Track(ParticleSimulation effect) => _seen.Add(effect);

    /// <summary>Every effect calls this once per frame, before it moves on. Effects whose object left the scene stop doing so, which frees their share.</summary>
    internal void Track(ParticleSimulation effect, long frame)
    {
        if (frame != _frame)
        {
            _frame = frame;
            int n = 0;
            foreach (var s in _seen) n += s.AliveCount;
            Alive = n;
            _seen.Clear();
        }
        _seen.Add(effect);
    }

    public static ParticleBudget For(GameServices game)
    {
        if (game.Get<ParticleBudget>() is { } b) return b;
        game.Register(b = new ParticleBudget());
        return b;
    }
}

/// <summary>
/// Runs a <see cref="ParticleProgram"/> on the processor (CPU), in fixed steps of 1/60 second. The same seed gives the same
/// result. Games, the effect preview and the scene view all use this class.
/// </summary>
public sealed class ParticleSimulation
{
    public const float StepTime = 1f / 60;
    /// <summary>Most steps in one call of <see cref="Advance"/>; when the computer is too slow the effect slows down instead.</summary>
    public const int MaxSteps = 15;

    private readonly ParticleContext _c = new();
    private readonly ParticleEvents _events = new();
    private readonly (SubEffect Settings, ParticleSimulation Simulation, Sampler Count)[] _added;
    private readonly ParticleBudget? _budget;
    private uint _rng;
    private float _carry, _distanceCarry, _round, _delay, _left, _trailTime;
    private Vector2 _last;
    private bool _placed, _emitting, _held;

    public ParticleSimulation(ParticleProgram program, int seed = 1, ParticleTuning? tuning = null, ParticleBudget? budget = null)
    {
        Program = program;
        Seed = seed;
        _budget = budget;
        Particles = new ParticleStore(program.Effect.Main.MaxParticles, program.Effect.Trail.Enabled);
        (_c.Particles, _c.Events) = (Particles, _events);
        if (tuning is not null) _c.Tuning = tuning;
        _added = program.Added.Select((a, i) => (a.Settings, new ParticleSimulation(a.Program, seed + 7919 * (i + 1), tuning, budget), a.Count)).ToArray();
        _events.WantBirth = _added.Any(a => a.Settings.When == SubEffectWhen.Birth);
        _events.WantDeath = _added.Any(a => a.Settings.When == SubEffectWhen.Death);
        _events.WantHit = _added.Any(a => a.Settings.When == SubEffectWhen.Hit);
        _rng = Scramble(seed);
    }

    public ParticleProgram Program { get; }
    public ParticleStore Particles { get; }
    public int Seed { get; private set; }
    /// <summary>Seconds since <see cref="Play"/>.</summary>
    public float Time => _c.Time;
    public bool IsPaused { get; set; }
    /// <summary>Makes no new particles for now, while the time of the effect goes on.</summary>
    public bool IsHeld
    {
        get => _held;
        set
        {
            _held = value;
            foreach (var a in _added) if (a.Settings.When == SubEffectWhen.Together) a.Simulation.IsHeld = value;
        }
    }
    /// <summary>Still making new particles, here or in effects that run together with this one.</summary>
    public bool IsEmitting
    {
        get
        {
            if (_emitting) return true;
            foreach (var a in _added) if (a.Settings.When == SubEffectWhen.Together && a.Simulation.IsEmitting) return true;
            return false;
        }
    }
    /// <summary>Making particles, or some are still visible.</summary>
    public bool IsPlaying => IsEmitting || AliveCount > 0;

    /// <summary>Live particles, with those of added effects.</summary>
    public int AliveCount
    {
        get
        {
            int n = Particles.Count;
            foreach (var a in _added) n += a.Simulation.AliveCount;
            return n;
        }
    }

    /// <summary>Starts from the beginning. Particles that are still alive stay.</summary>
    public void Play()
    {
        IsHeld = false;
        (_emitting, _round, _carry, _distanceCarry, _placed, IsPaused) = (true, 0, 0, 0, false, false);
        _c.Time = 0;
        _delay = Program.StartDelay.At(0, Next());
        foreach (var a in _added) if (a.Settings.When == SubEffectWhen.Together) a.Simulation.Play();
        _prewarm = Program.Effect.Main is { Prewarm: true, Loop: true };
    }

    private bool _prewarm;

    /// <summary>Stops making particles. The existing ones finish, or disappear at once with <paramref name="clear"/>.</summary>
    public void Stop(bool clear = false)
    {
        _emitting = false;
        _left = 0;
        foreach (var a in _added) a.Simulation.Stop(clear);
        if (!clear) return;
        Particles.Count = 0;
    }

    /// <summary>Clears everything and plays again. The same seed repeats exactly what happened before.</summary>
    public void Restart(int? seed = null)
    {
        Stop(clear: true);
        Reseed(seed ?? Seed);
        Play();
    }

    private void Reseed(int seed)
    {
        Seed = seed;
        _rng = Scramble(seed);
        _trailTime = 0;
        for (int i = 0; i < _added.Length; i++) _added[i].Simulation.Reseed(seed + 7919 * (i + 1));
    }

    /// <summary>Makes <paramref name="count"/> particles now, also while the effect is stopped.</summary>
    public void Burst(int count, in EmitterPose pose)
    {
        Place(pose);
        _c.EmitterMoved = Vector2.Zero;
        Spawn(count);
        RunEvents();
    }

    /// <summary>Moves the effect on by <paramref name="seconds"/>. Time that does not fill a step is kept for the next call.</summary>
    public void Advance(float seconds, in EmitterPose pose)
    {
        if (IsPaused || !float.IsFinite(seconds) || seconds < 0) return;
        _left += seconds;
        for (int i = 0; i < MaxSteps && _left >= StepTime - 1e-5f; i++)
        {
            _left -= StepTime;
            Step(pose);
        }
        _left = Math.Clamp(_left, 0, StepTime);
        foreach (var a in _added) a.Simulation.SetLeft(_left);
    }

    private void SetLeft(float left)
    {
        _left = left;
        foreach (var a in _added) a.Simulation.SetLeft(left);
    }

    /// <summary>Puts the simulation where the object is.</summary>
    private void Place(in EmitterPose pose)
    {
        var main = Program.Effect.Main;
        var w = pose.World;
        float scale = MathF.Sqrt(MathF.Abs(w.M11 * w.M22 - w.M12 * w.M21));
        if (main.Scaling == ParticleScaling.Ignore && scale > 1e-6f)
        {
            var x = Safe(new Vector2(w.M11, w.M12), Vector2.UnitX);
            var y = Safe(new Vector2(w.M21, w.M22), Vector2.UnitY);
            w = new Matrix3x2(x.X, x.Y, y.X, y.Y, w.M31, w.M32);
        }
        if (main.Scaling != ParticleScaling.WithObject) scale = 1;
        (_c.Physics, _c.Owner) = (pose.Physics, pose.Owner);
        if (main.Space == ParticleSpace.World)
        {
            (_c.Emitter, _c.ToWorld, _c.Scale, _c.Center, _c.Down) = (w, Matrix3x2.Identity, scale, w.Translation, -Vector2.UnitY);
        }
        else
        {
            (_c.Emitter, _c.ToWorld, _c.Scale, _c.Center) = (Matrix3x2.Identity, w, 1, Vector2.Zero);
            // "Down" seen from the object, so rain still falls down when the cloud is turned.
            _c.Down = Matrix3x2.Invert(w, out var inverse) ? Safe(Vector2.TransformNormal(-Vector2.UnitY, inverse), -Vector2.UnitY) : -Vector2.UnitY;
        }
    }

    private static Vector2 Safe(Vector2 v, Vector2 fallback) => v.LengthSquared() > 1e-12f ? Vector2.Normalize(v) : fallback;

    /// <summary>One fixed step.</summary>
    public void Step(in EmitterPose pose)
    {
        if (_prewarm)
        {
            _prewarm = false;
            var still = pose with { Physics = null };
            int steps = (int)MathF.Min(600, Program.Effect.Main.Duration / StepTime);
            for (int i = 0; i < steps; i++) Step(still);
        }
        Place(pose);
        var at = pose.World.Translation;
        var moved = _placed ? at - _last : Vector2.Zero;
        (_last, _placed) = (at, true);
        Live(StepTime);
        if (_emitting) Emit(moved);
        RunEvents();
        foreach (var a in _added)
        {
            if (a.Settings.When == SubEffectWhen.Together) a.Simulation.Step(pose);
            else { a.Simulation.PlaceLike(this); a.Simulation.Live(StepTime); a.Simulation.RunEvents(); }
        }
    }

    private void PlaceLike(ParticleSimulation parent)
    {
        var (c, p) = (_c, parent._c);
        (c.Physics, c.Owner, c.Emitter, c.ToWorld, c.Scale, c.Center, c.Down) = (p.Physics, p.Owner, p.Emitter, p.ToWorld, p.Scale, p.Center, p.Down);
        foreach (var a in _added) if (a.Settings.When != SubEffectWhen.Together) a.Simulation.PlaceLike(this);
    }

    /// <summary>Ages, removes and moves the existing particles.</summary>
    private void Live(float dt)
    {
        var p = Particles;
        (_c.Delta, _c.Time) = (dt, _c.Time + dt);
        int keep = 0;
        for (int i = 0; i < p.Count; i++)
        {
            p.Age[i] += dt;
            if (p.Age[i] >= p.Lifetime[i])
            {
                if (_events.WantDeath) _events.Add(SubEffectWhen.Death, p.Position[i], p.Motion[i], p.StartColor[i]);
                continue;
            }
            if (keep != i) p.Move(i, keep);
            keep++;
        }
        p.Count = keep;
        if (keep == 0) return;
        var steps = Program.Update;
        for (int i = 0; i < steps.Count; i++) steps[i].Run(_c, 0, keep);
        if (p.HasTrails) Remember(dt);
    }

    /// <summary>Adds a point to every ribbon at even intervals.</summary>
    private void Remember(float dt)
    {
        const int n = ParticleStore.TrailPoints;
        _trailTime += dt;
        float every = Program.Effect.Trail.Time / (n - 1);
        if (_trailTime < every) return;
        _trailTime = every < dt ? 0 : _trailTime - every;
        var p = Particles;
        for (int i = 0; i < p.Count; i++)
        {
            Array.Copy(p.Trail, i * n, p.Trail, i * n + 1, n - 1);
            p.Trail[i * n] = p.Position[i];
            if (p.TrailCount[i] < n) p.TrailCount[i]++;
        }
    }

    private void Emit(Vector2 moved)
    {
        if (_delay > 0) { _delay -= StepTime; return; }
        var main = Program.Effect.Main;
        _c.EmitterMoved = main.Space == ParticleSpace.World ? moved : Vector2.Zero;
        _c.Round = Math.Clamp(_round / main.Duration, 0, 1);
        _carry += Program.Rate.At(_c.Round, Next()) * _c.Tuning.Rate * StepTime;
        _distanceCarry += Program.RateOverDistance.At(_c.Round, Next()) * _c.Tuning.Rate * moved.Length();
        int n = (int)MathF.Min(_carry, main.MaxParticles) + (int)MathF.Min(_distanceCarry, main.MaxParticles);
        _carry -= MathF.Floor(_carry);
        _distanceCarry -= MathF.Floor(_distanceCarry);
        float to = _round + StepTime;
        n += Bursts(_round, MathF.Min(to, main.Duration));
        if (to >= main.Duration - 1e-4f)
        {
            if (main.Loop) { to = 0; }
            else _emitting = false;
        }
        _round = to;
        if (!_held) Spawn(n);
    }

    private int Bursts(float from, float to)
    {
        int n = 0;
        var bursts = Program.Effect.Emission.Bursts;
        for (int b = 0; b < Program.BurstCounts.Length; b++)
        {
            var burst = bursts[b];
            // Which repeats fall into this step? They are at Time, Time + Interval, …
            for (int k = Math.Max(0, (int)MathF.Ceiling((from - burst.Time) / burst.Interval - 1e-4f)); k < burst.Repeat; k++)
            {
                float at = burst.Time + k * burst.Interval;
                if (at >= to - 1e-5f) break;
                if (at < from - 1e-5f) continue;
                if (burst.Chance >= 1 || Next() < burst.Chance) n += (int)MathF.Round(Program.BurstCounts[b].At(_c.Round, Next()));
            }
        }
        return n;
    }

    /// <summary>Makes new particles at the current place, as many as there is room for.</summary>
    private void Spawn(int count)
    {
        var p = Particles;
        count = Math.Min(count, p.Capacity - p.Count);
        if (_budget is not null) count = Math.Min(count, _budget.Limit - _budget.Alive);
        if (count <= 0) return;
        int from = p.Count, to = from + count;
        p.Reserve(to);
        for (int i = from; i < to; i++) p.Seed[i] = NextSeed();
        if (p.HasTrails) Array.Clear(p.TrailCount, from, count);
        p.Count = to;
        if (_budget is not null) _budget.Alive += count;
        var steps = Program.Birth;
        for (int i = 0; i < steps.Count; i++) steps[i].Run(_c, from, to);
        if (_events.WantBirth) for (int i = from; i < to; i++) _events.Add(SubEffectWhen.Birth, p.Position[i], p.Velocity[i], p.StartColor[i]);
    }

    private void RunEvents()
    {
        for (int e = 0; e < _events.Count; e++)
        {
            var (when, position, velocity, color) = _events.Items[e];
            foreach (var a in _added)
            {
                if (a.Settings.When != when || (a.Settings.Chance < 1 && Next() >= a.Settings.Chance)) continue;
                var s = a.Simulation;
                s.PlaceLike(this);
                var home = s._c.Emitter;
                (s._c.Emitter, s._c.EmitterMoved, s._c.Round) = (new Matrix3x2(home.M11, home.M12, home.M21, home.M22, position.X, position.Y), Vector2.Zero, 0);
                s._c.Inherited = velocity * a.Settings.InheritVelocity;
                s._c.InheritedColor = a.Settings.InheritColor ? color : Color.White;
                s.Spawn((int)MathF.Round(a.Count.At(0, Next())));
                (s._c.Emitter, s._c.Inherited, s._c.InheritedColor) = (home, Vector2.Zero, Color.White);
            }
        }
        _events.Count = 0;
    }

    /// <summary>Calls <paramref name="send"/> with the messages of effects whose particles hit something since the last call.</summary>
    public void TakeMessages(Action<string> send)
    {
        if (_events.Hit && Program.Effect.Collision.Message is { Length: > 0 } m) send(m);
        _events.Hit = false;
        foreach (var a in _added) a.Simulation.TakeMessages(send);
    }

    private static uint Scramble(int seed) => unchecked((uint)seed * 2654435761u + 1013904223u) | 1;

    private uint NextSeed()
    {
        uint x = _rng;
        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
        return _rng = x;
    }

    private float Next() => (NextSeed() >> 8) / (float)0x1000000;

    // ------------------------------------------------------------------------------------------------ drawing

    /// <summary>Adds the particles to the list of things to draw. Added effects are drawn in front, or behind if they say so.</summary>
    /// <param name="queue">Receives the quads.</param>
    /// <param name="layer">Render layer.</param>
    /// <param name="order">Order inside the layer.</param>
    /// <param name="owner">The object that plays the effect.</param>
    public void Draw(RenderQueue2D queue, int layer = 0, int order = 0, GameObject? owner = null)
    {
        foreach (var a in _added) if (a.Settings.Behind) a.Simulation.Draw(queue, layer, order, owner);
        if (Program.Effect.Trail.Enabled) DrawTrails(queue, layer, order, owner);
        if (!(Program.Effect.Trail is { Enabled: true, HideParticles: true })) DrawParticles(queue, layer, order, owner);
        foreach (var a in _added) if (!a.Settings.Behind) a.Simulation.Draw(queue, layer, order, owner);
    }

    private Color ColorOf(int i, float t, in Color tint)
    {
        var p = Particles;
        var c = p.StartColor[i];
        float r = c.R * tint.R, g = c.G * tint.G, b = c.B * tint.B, a = c.A * tint.A;
        if (Program.Colors is { } colors)
        {
            var o = colors[(int)(Math.Clamp(t, 0, 1) * ParticleGradient.Samples)];
            r *= o.R; g *= o.G; b *= o.B; a *= o.A;
        }
        if (Program.SpeedColors is { } speeds)
        {
            var m = Program.Effect.Color;
            var o = speeds[(int)(Math.Clamp((p.Motion[i].Length() - m.SpeedMin) / MathF.Max(0.001f, m.SpeedMax - m.SpeedMin), 0, 1) * ParticleGradient.Samples)];
            r *= o.R; g *= o.G; b *= o.B; a *= o.A;
        }
        return new Color(r, g, b, a);
    }

    private Color Tint()
    {
        var (look, t) = (Program.Effect.Look, _c.Tuning.Tint);
        return new Color(look.Tint.R * t.R, look.Tint.G * t.G, look.Tint.B * t.B, look.Tint.A * t.A * look.Opacity);
    }

    private void DrawParticles(RenderQueue2D queue, int layer, int order, GameObject? owner)
    {
        var (p, look, effect) = (Particles, Program.Effect.Look, Program.Effect);
        var tint = Tint();
        var world = _c.ToWorld;
        bool own = !look.Texture.IsEmpty, local = !world.IsIdentity;
        float turn = local ? MathF.Atan2(world.M12, world.M11) : 0;
        float scale = local && effect.Main.Scaling == ParticleScaling.WithObject ? MathF.Sqrt(MathF.Abs(world.M11 * world.M22 - world.M12 * world.M21)) : 1;
        var draw = new SpriteDraw
        {
            TextureId = own ? look.Texture.Id : ParticleShapes.TextureId, Frame = look.FirstFrame, Source = own ? null : ParticleShapes.RectOf(look.Shape),
            Layer = layer, Order = order, Owner = owner, Blend = look.Blend, Batched = true,
        };
        for (int k = 0; k < p.Count; k++)
        {
            int i = look.Sort == ParticleSort.NewestInFront ? k : p.Count - 1 - k;
            float t = p.Age[i] / p.Lifetime[i];
            draw.Color = ColorOf(i, t, tint);
            if (draw.Color.A < 0.002f) continue;
            float r = p.Random(i, 31), w = p.Size[i] * Program.SizeX.At(t, r) * look.Aspect * scale, h = p.Size[i] * Program.SizeY.At(t, r) * scale;
            if (w <= 1e-5f || h <= 1e-5f) continue;
            // Between two steps particles are drawn a little further along their way, so movement is smooth at any frame rate.
            var at = p.Position[i] + p.Motion[i] * _left;
            float angle = p.Rotation[i] + turn;
            if (local) at = Vector2.Transform(at, world);
            if (look.Align && p.Motion[i].LengthSquared() > 1e-8f)
            {
                var m = local ? Vector2.TransformNormal(p.Motion[i], world) : p.Motion[i];
                angle = p.Rotation[i] + MathF.Atan2(m.Y, m.X);
                w *= 1 + look.Stretch * 0.25f * m.Length();
            }
            if (queue.IsOutsideView(at, (w + h) * 0.75f)) continue;
            var (sin, cos) = MathF.SinCos(angle);
            Vector2 x = new(cos * w * 0.5f, sin * w * 0.5f), y = new(-sin * h * 0.5f, cos * h * 0.5f);
            draw.C0 = at - x - y; draw.C1 = at + x - y; draw.C2 = at + x + y; draw.C3 = at - x + y;
            if (own && look.Frames != FrameMode.One)
                draw.Frame = look.FirstFrame + look.Frames switch
                {
                    FrameMode.Random => (int)(p.Random(i, 32) * look.FrameCount),
                    FrameMode.OverLifetime => Math.Min(look.FrameCount - 1, (int)(t * look.FrameCount)),
                    _ => (int)(p.Age[i] * look.FramesPerSecond) % look.FrameCount,
                };
            queue.Add(draw);
        }
    }

    private const int RibbonSteps = 4;

    /// <summary>
    /// Rounds a ribbon where it turns, and leaves straight parts and sharp corners (bounces) as they are. X and Y are the place, Z is how
    /// far along the ribbon it is, from 0 to 1. A ribbon that is still growing also goes up to 1, so it always has its full shape.
    /// </summary>
    private static int Smooth(ReadOnlySpan<Vector2> points, float along, Span<Vector3> result)
    {
        int last = points.Length - 1, n = 0;
        float length = MathF.Min(ParticleStore.TrailPoints - 1, last - 1 + along);
        float Along(float k) => length < 1e-4f ? (k > 0 ? 1 : 0) : Math.Clamp((k < 1 ? k * along : k - 1 + along) / length, 0, 1);
        for (int k = 0; k < last; k++)
        {
            Vector2 a = points[k], b = points[k + 1], before = points[Math.Max(0, k - 1)], after = points[Math.Min(last, k + 2)];
            float turn = MathF.Max(k > 0 ? Turn(a - before, b - a) : 0, k + 1 < last ? Turn(b - a, after - b) : 0);
            int steps = turn > 1.3f ? 1 : Math.Clamp((int)MathF.Ceiling(turn / 0.12f), 1, RibbonSteps); // 1.3 is about 75 degrees
            result[n++] = new Vector3(a, Along(k));
            if (steps == 1) continue;
            // The direction at both ends, from the neighbours and how far away they are. At the ends of the ribbon the curve just goes on.
            var (from, to) = (Slope(a - before, b - a), Slope(after - b, b - a));
            if (before == a) from = 2 * (b - a) - to;
            if (after == b) to = 2 * (b - a) - from;
            for (int i = 1; i < steps; i++)
            {
                float t = i / (float)steps, t2 = t * t, t3 = t2 * t;
                result[n++] = new Vector3((2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * from + (3 * t2 - 2 * t3) * b + (t3 - t2) * to, Along(k + t));
            }
        }
        result[n++] = new Vector3(points[last], Along(last));
        return n;

        static float Turn(Vector2 a, Vector2 b)
        {
            float l = a.Length() * b.Length();
            return l < 1e-10f ? 0 : MathF.Acos(Math.Clamp(Vector2.Dot(a, b) / l, -1, 1));
        }

        static Vector2 Slope(Vector2 next, Vector2 piece)
        {
            float l = piece.Length(), other = next.Length();
            return other < 1e-6f ? piece : (next / other * l + piece / l * other) / (l + other) * l;
        }
    }

    private void DrawTrails(RenderQueue2D queue, int layer, int order, GameObject? owner)
    {
        const int n = ParticleStore.TrailPoints;
        var (p, trail) = (Particles, Program.Effect.Trail);
        var tint = Tint();
        var world = _c.ToWorld;
        bool local = !world.IsIdentity, own = !trail.Texture.IsEmpty;
        float scale = _c.Scale * (local && Program.Effect.Main.Scaling == ParticleScaling.WithObject ? MathF.Sqrt(MathF.Abs(world.M11 * world.M22 - world.M12 * world.M21)) : 1);
        var draw = new SpriteDraw { TextureId = own ? trail.Texture.Id : null, Frame = -1, Layer = layer, Order = order, Owner = owner, Blend = Program.Effect.Look.Blend, Batched = true };
        Span<Vector2> points = stackalloc Vector2[n + 1];
        Span<Vector3> smooth = stackalloc Vector3[n * RibbonSteps + 1];
        float every = trail.Time / (n - 1), along = Math.Clamp(_trailTime / every, 0, 1);
        for (int i = 0; i < p.Count; i++)
        {
            int count = p.TrailCount[i];
            if (count == 0) continue;
            points[0] = p.Position[i] + p.Motion[i] * _left;
            for (int k = 0; k < count; k++) points[k + 1] = p.Trail[i * n + k];
            if (count == n) points[n] = Vector2.Lerp(points[n], points[n - 1], along); // the end glides instead of jumping
            if (local) for (int k = 0; k <= count; k++) points[k] = Vector2.Transform(points[k], world);
            var own1 = trail.ParticleColor ? ColorOf(i, p.Age[i] / p.Lifetime[i], tint) : tint;
            if (own1.A < 0.002f) continue;
            float r = p.Random(i, 33);
            Vector2 left = default, right = default;
            count = Smooth(points[..(count + 1)], along, smooth) - 1;
            for (int k = 0; k <= count; k++)
            {
                // Neighbouring pieces share their corners, so the ribbon has no gaps.
                var d3 = smooth[Math.Max(0, k - 1)] - smooth[Math.Min(count, k + 1)];
                var (d, at) = (new Vector2(d3.X, d3.Y), new Vector2(smooth[k].X, smooth[k].Y));
                var side = d.LengthSquared() > 1e-10f ? Vector2.Normalize(new Vector2(-d.Y, d.X)) : Vector2.Zero;
                float u = smooth[k].Z;
                side *= Program.TrailWidth.At(u, r) * 0.5f * scale;
                var (l, q) = (at + side, at - side);
                if (k > 0)
                {
                    var c = Program.TrailColors![(int)(u * ParticleGradient.Samples)];
                    draw.Color = new Color(own1.R * c.R, own1.G * c.G, own1.B * c.B, own1.A * c.A);
                    (draw.C0, draw.C1, draw.C2, draw.C3) = (right, q, l, left);
                    if (draw.Color.A >= 0.002f) queue.Add(draw);
                }
                (left, right) = (l, q);
            }
        }
    }
}
