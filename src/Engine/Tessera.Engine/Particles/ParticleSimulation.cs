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
public sealed class ParticleBudget : SceneManagement.ISceneService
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
    private (SubEffect Settings, ParticleSimulation Simulation, Sampler Count, int Index)[] _added;
    private readonly ParticleBudget? _budget;
    private uint _rng;
    private float _carry, _distanceCarry, _round, _delay, _left, _trailTime;
    private Vector2 _last;
    private bool _placed, _emitting, _held;

    // What "Whole effect" and the settings of this layer change: here alone, and together with everything above.
    private ParticleStyle _own, _style;
    private float _layerDelay;
    private float _drawScale = 1, _delta;
    /// <summary>Seconds of the effect since the last step.</summary>
    private float Ahead => _left * _style.Speed;

    public ParticleSimulation(ParticleProgram program, int seed = 1, ParticleTuning? tuning = null, ParticleBudget? budget = null)
        : this(program, seed, tuning, budget, ParticleStyle.None, null) { }

    private ParticleSimulation(ParticleProgram program, int seed, ParticleTuning? tuning, ParticleBudget? budget, in ParticleStyle outer, SubEffect? layer)
    {
        Program = program;
        Seed = seed;
        _budget = budget;
        SetStyle(outer, layer);
        Particles = NewStore();
        (_c.Particles, _c.Events) = (Particles, _events);
        if (tuning is not null) _c.Tuning = tuning;
        var style = _style;
        _added = program.Added.Select((a, i) => (a.Settings, new ParticleSimulation(a.Program, seed + 7919 * (i + 1), tuning, budget, style, a.Settings), a.Count, a.Index)).ToArray();
        WantEvents();
        _rng = Scramble(seed);
    }

    private void SetStyle(in ParticleStyle outer, SubEffect? layer)
    {
        _own = layer is null ? ParticleStyle.Of(Program.Effect.Whole) : ParticleStyle.Of(Program.Effect.Whole).In(ParticleStyle.Of(layer));
        _style = _own.In(outer);
        // More particles above already start more of these.
        if (layer is { When: not SubEffectWhen.Together }) _style = _style with { Amount = _own.Amount };
        _layerDelay = layer is { When: SubEffectWhen.Together } ? layer.Delay * _own.Speed : 0;
    }

    private ParticleStore NewStore() => new((int)Math.Clamp(Program.Effect.Main.MaxParticles * MathF.Max(1, _style.Amount), 1, ParticleEffect.MaxParticles),
        Program.Effect.Trail is { Enabled: true, Connect: false }, Program.Effect.Trail.Detail);

    /// <summary>
    /// Goes on with another version of the same effect, for example with other values for its controls. Particles that are alive
    /// stay. What they got at their start, such as their speed and start color, does not change any more; the rest does at once.
    /// </summary>
    public void Change(ParticleProgram program)
    {
        if (!ReferenceEquals(program, Program)) Change(program, ParticleStyle.None, null);
    }

    private void Change(ParticleProgram program, in ParticleStyle outer, SubEffect? layer)
    {
        Program = program;
        SetStyle(outer, layer);
        var store = NewStore();
        store.TakeOver(Particles);
        _c.Particles = Particles = store;
        var (before, style) = (_added, _style);
        bool playing = IsEmitting;
        _added = new (SubEffect, ParticleSimulation, Sampler, int)[program.Added.Count];
        for (int i = 0; i < _added.Length; i++)
        {
            var a = program.Added[i];
            var same = Array.Find(before, b => b.Index == a.Index && b.Simulation.Program.Effect.Id == a.Program.Effect.Id).Simulation;
            if (same is not null) same.Change(a.Program, style, a.Settings);
            else
            {
                same = new ParticleSimulation(a.Program, Seed + 7919 * (a.Index + 1), _c.Tuning, _budget, style, a.Settings);
                if (a.Settings.When == SubEffectWhen.Together && playing) { same.Play(); same.IsHeld = _held; }
            }
            _added[i] = (a.Settings, same, a.Count, a.Index);
        }
        WantEvents();
    }

    private void WantEvents()
    {
        _events.WantBirth = _added.Any(a => a.Settings.When == SubEffectWhen.Birth);
        _events.WantDeath = _added.Any(a => a.Settings.When == SubEffectWhen.Death);
        _events.WantHit = _added.Any(a => a.Settings.When == SubEffectWhen.Hit);
        _events.WantAlive = _added.Any(a => a.Settings.When == SubEffectWhen.WhileAlive);
    }

    public ParticleProgram Program { get; private set; }
    public ParticleStore Particles { get; private set; }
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
        (_c.Time, _c.Born) = (0, 0);
        _delay = Program.StartDelay.At(0, Next()) + _layerDelay;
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
        w = _style.Place * w;
        scale *= _style.Size;
        if (main.Space == ParticleSpace.World)
        {
            (_c.Emitter, _c.ToWorld, _c.Scale, _c.Center, _c.Down) = (w, Matrix3x2.Identity, scale, w.Translation, -Vector2.UnitY);
            (_c.Units, _drawScale, _c.Turn) = (_style.Size, 1, _style.Turn);
        }
        else
        {
            (_c.Emitter, _c.ToWorld, _c.Scale, _c.Center) = (Matrix3x2.Identity, w, 1, Vector2.Zero);
            (_c.Units, _drawScale, _c.Turn) = (1, w.IsIdentity ? 1 : scale, 0);
            // "Down" seen from the object, so rain still falls down when the cloud is turned.
            _c.Down = Matrix3x2.Invert(w, out var inverse) ? Safe(Vector2.TransformNormal(-Vector2.UnitY, inverse), -Vector2.UnitY) : -Vector2.UnitY;
        }
    }

    private static float Enlarges(in Matrix3x2 m) => MathF.Sqrt(MathF.Abs(m.M11 * m.M22 - m.M12 * m.M21));

    private static Vector2 Safe(Vector2 v, Vector2 fallback) => v.LengthSquared() > 1e-12f ? Vector2.Normalize(v) : fallback;

    /// <summary>One fixed step.</summary>
    public void Step(in EmitterPose pose)
    {
        if (_prewarm)
        {
            _prewarm = false;
            var still = pose with { Physics = null };
            int steps = (int)MathF.Min(600, Program.Effect.Main.Duration / (StepTime * _style.Speed));
            for (int i = 0; i < steps; i++) Step(still);
        }
        Place(pose);
        var at = pose.World.Translation;
        var moved = _placed ? at - _last : Vector2.Zero;
        (_last, _placed) = (at, true);
        _c.EmitterVelocity = Program.Effect.Main.Space == ParticleSpace.World ? moved / (StepTime * _style.Speed) : Vector2.Zero;
        // A fast effect takes several steps at once, so it looks the same as a slow one.
        int parts = Math.Max(1, (int)MathF.Ceiling(MathF.Min(_style.Speed, MaxSteps * 2) - 1e-4f));
        float dt = StepTime * _style.Speed / parts;
        for (int k = 0; k < parts; k++)
        {
            Live(dt);
            if (_emitting) Emit(moved, moved.Length() / parts, dt);
            RunEvents();
            LiveAdded(dt);
        }
        foreach (var a in _added) if (a.Settings.When == SubEffectWhen.Together) a.Simulation.Step(pose);
    }

    /// <summary>Moves on the effects that are started by particles of this one, and those started by theirs.</summary>
    private void LiveAdded(float dt)
    {
        foreach (var a in _added)
        {
            if (a.Settings.When == SubEffectWhen.Together) continue;
            var s = a.Simulation;
            s.PlaceLike(this);
            float own = dt * s._own.Speed;
            s.Live(own);
            s.RunEvents();
            s.LiveAdded(own);
        }
    }

    private void PlaceLike(ParticleSimulation parent)
    {
        var (c, p) = (_c, parent._c);
        (c.Physics, c.Owner, c.Emitter, c.ToWorld, c.Scale, c.Center, c.Down) = (p.Physics, p.Owner, p.Emitter, p.ToWorld, p.Scale * _own.Size, p.Center, p.Down);
        (c.Units, c.EmitterVelocity, c.Turn) = (p.Units * _own.Size, Vector2.Zero, p.ToWorld.IsIdentity ? _style.Turn : 0);
        _drawScale = p.ToWorld.IsIdentity ? 1 : Program.Effect.Main.Scaling == ParticleScaling.WithObject ? Enlarges(p.ToWorld) : parent._style.Size;
        foreach (var a in _added) if (a.Settings.When != SubEffectWhen.Together) a.Simulation.PlaceLike(this);
    }

    /// <summary>Ages, removes and moves the existing particles.</summary>
    private void Live(float dt)
    {
        var p = Particles;
        (_c.Delta, _c.Time, _delta) = (dt, _c.Time + dt, dt);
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
        if (!_events.WantAlive) return;
        // There is room for a part of them only, so every step begins with another one.
        int first = (int)(Next() * keep), many = Math.Min(keep, _events.Items.Length * 3 / 4 - _events.Count);
        for (int k = 0; k < many; k++)
        {
            int i = (first + k) % keep;
            _events.Add(SubEffectWhen.WhileAlive, p.Position[i], p.Motion[i], p.StartColor[i]);
        }
    }

    /// <summary>Adds a point to every ribbon at even intervals.</summary>
    private void Remember(float dt)
    {
        int n = Particles.Points;
        _trailTime += dt;
        float every = Program.Effect.Trail.Time / (n - 1);
        if (_trailTime < every) return;
        var p = Particles;
        if (every < dt)
        {
            // More points than steps: several of them lie between the last step and this one.
            int many = Math.Min(n, (int)(_trailTime / every));
            _trailTime = MathF.Min(every, _trailTime - many * every);
            for (int i = 0; i < p.Count; i++)
            {
                Array.Copy(p.Trail, i * n, p.Trail, i * n + many, n - many);
                for (int k = 0; k < many; k++) p.Trail[i * n + k] = p.Position[i] - p.Motion[i] * MathF.Min(_trailTime + k * every, p.Age[i]);
                p.TrailCount[i] = (byte)Math.Min(n, p.TrailCount[i] + many);
            }
            return;
        }
        _trailTime -= every;
        for (int i = 0; i < p.Count; i++)
        {
            Array.Copy(p.Trail, i * n, p.Trail, i * n + 1, n - 1);
            p.Trail[i * n] = p.Position[i];
            if (p.TrailCount[i] < n) p.TrailCount[i]++;
        }
    }

    private void Emit(Vector2 moved, float distance, float dt)
    {
        if (_delay > 0) { _delay -= dt; return; }
        var main = Program.Effect.Main;
        _c.EmitterMoved = main.Space == ParticleSpace.World ? moved : Vector2.Zero;
        _c.Round = Math.Clamp(_round / main.Duration, 0, 1);
        _carry += Program.Rate.At(_c.Round, Next()) * _c.Tuning.Rate * _style.Amount * dt;
        _distanceCarry += Program.RateOverDistance.At(_c.Round, Next()) * _c.Tuning.Rate * _style.Amount * distance;
        int n = (int)MathF.Min(_carry, Particles.Capacity) + (int)MathF.Min(_distanceCarry, Particles.Capacity);
        _carry -= MathF.Floor(_carry);
        _distanceCarry -= MathF.Floor(_distanceCarry);
        float to = _round + dt;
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
                if (burst.Chance >= 1 || Next() < burst.Chance) n += (int)MathF.Round(Program.BurstCounts[b].At(_c.Round, Next()) * _style.Amount);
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
                (s._c.Emitter, s._c.EmitterMoved, s._c.Round) = (s._own.Place * new Matrix3x2(home.M11, home.M12, home.M21, home.M22, position.X, position.Y), Vector2.Zero, 0);
                s._c.Inherited = velocity * a.Settings.InheritVelocity;
                s._c.InheritedColor = a.Settings.InheritColor ? color : Color.White;
                float count = a.Count.At(0, Next()) * s._style.Amount;
                s.Spawn(when == SubEffectWhen.WhileAlive ? (int)(count * _delta + Next()) : (int)MathF.Round(count));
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
        if (!(Program.Effect.Trail is { Enabled: true, HideParticles: true }))
        {
            var look = Program.Effect.Look;
            if (look.Shadow > 0) DrawParticles(queue, layer, order, owner, Picture.Shadow);
            if (look.Glow > 0) DrawParticles(queue, layer, order, owner, Picture.Glow);
            DrawParticles(queue, layer, order, owner, Picture.Particle);
        }
        foreach (var a in _added) if (!a.Settings.Behind) a.Simulation.Draw(queue, layer, order, owner);
    }

    private enum Picture { Shadow, Glow, Particle }

    /// <summary>The color of a particle, before <see cref="ParticleStyle.Color"/>.</summary>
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
            var o = speeds[(int)(Math.Clamp((p.Motion[i].Length() / _c.Units - m.SpeedMin) / MathF.Max(0.001f, m.SpeedMax - m.SpeedMin), 0, 1) * ParticleGradient.Samples)];
            r *= o.R; g *= o.G; b *= o.B; a *= o.A;
        }
        if (Program.Effect.Color is { Enabled: true, Flicker: > 0 } f)
        {
            float own = p.Random(i, 39);
            a *= 1 - f.Flicker * ParticleShapes.Noise(p.Age[i] * f.FlickerSpeed + own * 97, own * 311);
        }
        return new Color(r, g, b, a);
    }

    /// <summary>How much bigger than at its start a particle is, in width and height.</summary>
    private Vector2 Growth(int i, float t)
    {
        var (p, m) = (Particles, Program.Effect.Size);
        float r = p.Random(i, 31);
        var size = new Vector2(Program.SizeX.At(t, r), Program.SizeY.At(t, r));
        if (!m.Enabled) return size;
        if (m.BySpeed) size *= 1 + (m.FastSize - 1) * Math.Clamp((p.Motion[i].Length() / _c.Units - m.SpeedMin) / MathF.Max(0.001f, m.SpeedMax - m.SpeedMin), 0, 1);
        if (m.Pulse > 0) size *= 1 + m.Pulse * MathF.Sin((p.Age[i] * m.PulseSpeed + p.Random(i, 40)) * MathF.Tau);
        return size;
    }

    private Color Tint()
    {
        var (look, t) = (Program.Effect.Look, _c.Tuning.Tint);
        return new Color(look.Tint.R * t.R, look.Tint.G * t.G, look.Tint.B * t.B, look.Tint.A * t.A * look.Opacity);
    }

    private void DrawParticles(RenderQueue2D queue, int layer, int order, GameObject? owner, Picture picture)
    {
        var (p, look, effect) = (Particles, Program.Effect.Look, Program.Effect);
        var tint = Tint();
        var world = _c.ToWorld;
        bool glow = picture == Picture.Glow, own = !look.Texture.IsEmpty && !glow, local = !world.IsIdentity;
        float turn = local ? MathF.Atan2(world.M12, world.M11) : _style.Turn;
        float scale = _drawScale, wobble = effect.Rotation is { Enabled: true } spin ? spin.Wobble * MathF.PI / 180 : 0;
        var draw = new SpriteDraw
        {
            TextureId = own ? look.Texture.Id : ParticleShapes.TextureId, Frame = look.FirstFrame, Source = own ? null : ParticleShapes.RectOf(glow ? ParticleShape.SoftCircle : look.Shape),
            Layer = layer, Order = order, Owner = owner, Batched = true,
            Blend = picture switch { Picture.Shadow => SpriteBlend.Alpha, Picture.Glow => look.Blend == SpriteBlend.Screen ? SpriteBlend.Screen : SpriteBlend.Additive, _ => look.Blend },
        };
        for (int k = 0; k < p.Count; k++)
        {
            int i = look.Sort == ParticleSort.NewestInFront ? k : p.Count - 1 - k;
            float t = p.Age[i] / p.Lifetime[i];
            var color = ColorOf(i, t, tint);
            if (glow) color = new Color(color.R * look.GlowColor.R, color.G * look.GlowColor.G, color.B * look.GlowColor.B, color.A * look.GlowColor.A * look.Glow);
            else if (picture == Picture.Shadow) color = look.ShadowColor with { A = look.ShadowColor.A * look.Shadow * color.A };
            draw.Color = _style.Color.Apply(color);
            if (draw.Color.A < 0.002f) continue;
            var size = Growth(i, t) * (p.Size[i] * scale);
            float w = size.X * Program.Aspect.At(t, p.Random(i, 34)), h = size.Y;
            if (w <= 1e-5f || h <= 1e-5f) continue;
            // Between two steps particles are drawn a little further along their way, so movement is smooth at any frame rate.
            var at = p.Position[i] + p.Motion[i] * Ahead;
            float angle = p.Rotation[i] + turn;
            if (wobble > 0) angle += wobble * MathF.Sin((p.Age[i] * effect.Rotation.WobbleSpeed + p.Random(i, 41)) * MathF.Tau);
            if (local) at = Vector2.Transform(at, world);
            if (look.Align && p.Motion[i].LengthSquared() > 1e-8f)
            {
                var m = local ? Vector2.TransformNormal(p.Motion[i], world) : p.Motion[i];
                angle += MathF.Atan2(m.Y, m.X) - turn;
                w *= 1 + look.Stretch * 0.25f * m.Length();
            }
            if (glow) w = h = MathF.Max(w, h) * look.GlowSize;
            else if (picture == Picture.Shadow)
            {
                (w, h) = (w * look.ShadowSize, h * look.ShadowSize);
                at += look.ShadowOffset * _c.Scale * scale;
            }
            if (queue.IsOutsideView(at, (w + h) * (0.75f + MathF.Abs(look.Pivot.X) + MathF.Abs(look.Pivot.Y)))) continue;
            var (sin, cos) = MathF.SinCos(angle);
            Vector2 x = new(cos * w * 0.5f, sin * w * 0.5f), y = new(-sin * h * 0.5f, cos * h * 0.5f);
            if (!glow) at += (x * look.Pivot.X + y * look.Pivot.Y) * 2;
            draw.FlipX = look.FlipX > 0 && p.Random(i, 36) < look.FlipX;
            draw.FlipY = look.FlipY > 0 && p.Random(i, 37) < look.FlipY;
            draw.C0 = at - x - y; draw.C1 = at + x - y; draw.C2 = at + x + y; draw.C3 = at - x + y;
            if (own && look.Frames != FrameMode.One)
            {
                int start = look.RandomStart && look.Frames != FrameMode.Random ? (int)(p.Random(i, 32) * look.FrameCount) : 0;
                draw.Frame = look.FirstFrame + (start + look.Frames switch
                {
                    FrameMode.Random => (int)(p.Random(i, 32) * look.FrameCount),
                    FrameMode.OverLifetime => (int)(MathF.Min(t, 0.99999f) * look.FrameCycles * look.FrameCount),
                    _ => (int)(p.Age[i] * look.FramesPerSecond),
                }) % look.FrameCount;
            }
            queue.Add(draw);
        }
    }

    private const int RibbonSteps = 4;

    /// <summary>
    /// Rounds a ribbon where it turns, and leaves straight parts and sharp corners (bounces) as they are. X and Y are the place, Z is how
    /// far along the ribbon it is, from 0 to 1. A ribbon that is still growing also goes up to 1, so it always has its full shape.
    /// </summary>
    private static int Smooth(ReadOnlySpan<Vector2> points, int most, float along, Span<Vector3> result)
    {
        int last = points.Length - 1, n = 0;
        float length = MathF.Min(most - 1, last - 1 + along);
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

    private Vector3[] _ribbon = [], _bent = [];
    private Color[] _ribbonColors = [];

    private void DrawTrails(RenderQueue2D queue, int layer, int order, GameObject? owner)
    {
        var (p, trail) = (Particles, Program.Effect.Trail);
        int n = p.Points;
        var tint = Tint();
        var world = _c.ToWorld;
        bool local = !world.IsIdentity, own = !trail.Texture.IsEmpty;
        var draw = new SpriteDraw
        {
            TextureId = own ? trail.Texture.Id : null, Frame = -1, Layer = layer, Order = order, Owner = owner, Batched = true,
            Blend = trail.OwnBlend ? trail.Blend : Program.Effect.Look.Blend,
        };
        if (trail.Connect) { Connect(queue, draw, tint); return; }
        Span<Vector2> points = stackalloc Vector2[n + 1];
        if (_ribbon.Length < n * RibbonSteps + 1) _ribbon = new Vector3[n * RibbonSteps + 1];
        float every = trail.Time / (n - 1), along = Math.Clamp(_trailTime / every, 0, 1);
        for (int i = 0; i < p.Count; i++)
        {
            int count = p.TrailCount[i];
            if (count == 0 || (trail.Share < 1 && p.Random(i, 38) >= trail.Share)) continue;
            points[0] = p.Position[i] + p.Motion[i] * Ahead;
            for (int k = 0; k < count; k++) points[k + 1] = p.Trail[i * n + k];
            if (count == n) points[n] = Vector2.Lerp(points[n], points[n - 1], along); // the end glides instead of jumping
            if (local) for (int k = 0; k <= count; k++) points[k] = Vector2.Transform(points[k], world);
            float t = p.Age[i] / p.Lifetime[i];
            var color = trail.ParticleColor ? ColorOf(i, t, tint) : tint;
            if (color.A < 0.002f) continue;
            count = Smooth(points[..(count + 1)], n, along, _ribbon);
            float width = (trail.FollowSize ? p.Size[i] * Growth(i, t).X : _c.Scale) * _drawScale;
            DrawRibbon(queue, draw, _ribbon, count, color, null, width, p.Random(i, 33), p.Seed[i]);
        }
    }

    /// <summary>One ribbon through all particles, from the newest to the oldest.</summary>
    private void Connect(RenderQueue2D queue, SpriteDraw draw, in Color tint)
    {
        var (p, trail) = (Particles, Program.Effect.Trail);
        int count = p.Count;
        if (count < 2) return;
        if (_ribbon.Length < count) _ribbon = new Vector3[p.Position.Length];
        if (_ribbonColors.Length < count) _ribbonColors = new Color[p.Position.Length];
        bool local = !_c.ToWorld.IsIdentity;
        float size = 0;
        for (int k = 0; k < count; k++)
        {
            int i = count - 1 - k;
            float t = p.Age[i] / p.Lifetime[i];
            var at = p.Position[i] + p.Motion[i] * Ahead;
            if (local) at = Vector2.Transform(at, _c.ToWorld);
            _ribbon[k] = new Vector3(at, k / (float)(count - 1));
            _ribbonColors[k] = trail.ParticleColor ? ColorOf(i, t, tint) : tint;
            size += p.Size[i] * Growth(i, t).X / count;
        }
        DrawRibbon(queue, draw, _ribbon, count, tint, _ribbonColors, (trail.FollowSize ? size : _c.Scale) * _drawScale, 0.5f, (uint)Seed);
    }

    /// <summary>Draws a ribbon along points (X and Y the place, Z from 0 to 1 along the ribbon).</summary>
    private void DrawRibbon(RenderQueue2D queue, SpriteDraw draw, Vector3[] points, int count, in Color color, Color[]? colors, float scale, float random, uint seed)
    {
        var trail = Program.Effect.Trail;
        bool image = draw.TextureId is not null && trail.ImageFit == RibbonImage.WholeRibbon;
        if (trail.Wave > 0 || trail.Zigzag > 0)
        {
            count = Bend(points, count, seed); // may make _bent longer
            points = _bent;
        }
        // Ribbons of different widths on top of each other look like one with soft edges.
        int passes = trail.Softness > 0 ? 6 : 1;
        for (int pass = 0; pass < passes; pass++)
        {
            float part = 1 - trail.Softness * pass / passes;
            Vector2 left = default, right = default;
            for (int k = 0; k < count; k++)
            {
                // Neighbouring pieces share their corners, so the ribbon has no gaps.
                var d3 = points[Math.Max(0, k - 1)] - points[Math.Min(count - 1, k + 1)];
                var (d, at) = (new Vector2(d3.X, d3.Y), new Vector2(points[k].X, points[k].Y));
                var side = d.LengthSquared() > 1e-10f ? Vector2.Normalize(new Vector2(-d.Y, d.X)) : Vector2.Zero;
                float u = points[k].Z;
                side *= Program.TrailWidth.At(u, random) * 0.5f * scale * part;
                var (l, q) = (at + side, at - side);
                if (k > 0)
                {
                    var c = Program.TrailColors![(int)(u * ParticleGradient.Samples)];
                    var own = colors is null ? color : colors[Math.Min((int)(u * (Particles.Count - 1) + 0.5f), Particles.Count - 1)];
                    draw.Color = _style.Color.Apply(new Color(own.R * c.R, own.G * c.G, own.B * c.B, own.A * c.A));
                    if (passes > 1) draw.Color = draw.Color with { A = draw.Blend == SpriteBlend.Alpha ? 1 - MathF.Pow(1 - Math.Clamp(draw.Color.A, 0, 1), 1f / passes) : draw.Color.A / passes };
                    if (image) draw.Part = (points[k - 1].Z, u);
                    (draw.C0, draw.C1, draw.C2, draw.C3) = (right, q, l, left);
                    if (draw.Color.A >= 0.002f / passes) queue.Add(draw);
                }
                (left, right) = (l, q);
            }
        }
    }

    /// <summary>Adds waves and zigzag to a ribbon. The result is in <see cref="_bent"/>; returns its number of points.</summary>
    private int Bend(Vector3[] points, int count, uint seed)
    {
        var trail = Program.Effect.Trail;
        int knots = trail.Zigzag > 0 ? trail.Detail - 1 : 1; // the corners of the zigzag are always points of the ribbon
        int wanted = Math.Max(count - 1, trail.Wave > 0 ? (int)(trail.WaveCount * 12) : 1), pieces = knots * ((wanted + knots - 1) / knots), n = pieces + 1;
        if (_bent.Length < n) _bent = new Vector3[n];
        float scale = _c.Scale * _drawScale, phase = ParticleStore.Hash(seed) - trail.WaveSpeed * _c.Time;
        uint form = seed + (uint)(int)(_c.Time * trail.ZigzagSpeed) * 7919;
        for (int k = 0, at = 0; k < n; k++)
        {
            float u = k / (float)pieces;
            while (at < count - 2 && points[at + 1].Z < u) at++;
            Vector3 a = points[at], b = points[at + 1];
            var place = Vector3.Lerp(a, b, Math.Clamp((u - a.Z) / MathF.Max(1e-6f, b.Z - a.Z), 0, 1));
            var d = new Vector2(a.X - b.X, a.Y - b.Y);
            var side = d.LengthSquared() > 1e-10f ? Vector2.Normalize(new Vector2(-d.Y, d.X)) : Vector2.Zero;
            float off = trail.Wave > 0 ? trail.Wave * MathF.Sin((u * trail.WaveCount + phase) * MathF.Tau) : 0;
            if (trail.Zigzag > 0)
            {
                float x = u * knots;
                int knot = Math.Min((int)(x + 1e-3f), knots - 1);
                float from = ParticleStore.Hash(form + (uint)knot * 104729) * 2 - 1, to = ParticleStore.Hash(form + (uint)(knot + 1) * 104729) * 2 - 1;
                off += trail.Zigzag * (from + (to - from) * Math.Clamp(x - knot, 0, 1));
            }
            // The ribbon stays fixed to its particle, and a connected one to its last particle too.
            off *= Math.Clamp((trail.Connect ? MathF.Min(u, 1 - u) : u) * 6, 0, 1) * scale;
            _bent[k] = new Vector3(place.X + side.X * off, place.Y + side.Y * off, u);
        }
        return n;
    }
}
