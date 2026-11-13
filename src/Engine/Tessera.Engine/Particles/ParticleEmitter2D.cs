using System.Numerics;
using System.Runtime.CompilerServices;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.Particles;

/// <summary>State of one live particle. Position/velocity are world space when the emitter's <see cref="ParticleEmitter2D.WorldSpace"/> is true, else local.</summary>
public struct Particle2D
{
    /// <summary>Position (world or emitter-local units).</summary>
    public Vector2 Position;
    /// <summary>Velocity in units per second.</summary>
    public Vector2 Velocity;
    /// <summary>Seconds since the particle was emitted.</summary>
    public float Age;
    /// <summary>Total lifetime in seconds; the particle dies when <see cref="Age"/> reaches it.</summary>
    public float Lifetime;
}

/// <summary>
/// Simple 2D particle emitter with a fixed-capacity pool (no allocations after the pool is created). Particles are
/// simulated in <see cref="OnUpdate"/> with the scaled frame delta time (so <c>Game.Time.TimeScale</c> and pause apply)
/// and drawn as camera-independent quads. In edit mode (no <see cref="Component.Game"/>) nothing is simulated or drawn.
/// </summary>
/// <remarks>
/// Emission runs in cycles of <see cref="Duration"/> seconds: <see cref="Burst"/> particles at the start of each cycle,
/// plus <see cref="EmissionRate"/> particles per second during it. With <see cref="Loop"/> the cycle repeats, otherwise
/// emission stops after one cycle and the emitter stays idle once all particles died. When the pool is full new
/// particles are dropped (never recycled early), so <see cref="AliveCount"/> never exceeds <see cref="MaxParticles"/>.
/// </remarks>
[ComponentInfo("ParticleEmitter2D", Category = "Effects",
    Description = "Emits 2D particles (sparks, smoke, dust) from a fixed-size pool. Particles move with speed/direction/spread and gravity, and fade from startColor/startSize to endColor/endSize over their lifetime. Simulated only while the game runs.")]
public sealed class ParticleEmitter2D : Component, ISpriteSource2D
{
    /// <summary>Largest allowed pool size.</summary>
    public const int MaxPoolSize = 10000;

    private Particle2D[] _pool = [];
    private int _alive;
    private bool _emitting;
    private double _cycleTime;
    private double _emitAccumulator;
    private uint _rng;

    // ------------------------------------------------------------------------------------------------ properties

    /// <summary>Particle texture; null draws solid squares.</summary>
    [Property("Particle texture. Null draws solid squares tinted by the colors.", AssetType = AssetType.Texture)]
    public AssetRef Texture { get; set; }

    /// <summary>Sprite-sheet frame of <see cref="Texture"/>; -1 = whole texture.</summary>
    [Property("Sprite-sheet frame of the texture (needs 'slice' in its .meta). -1 = whole texture.", Min = -1)]
    public int Frame { get; set; } = -1;

    /// <summary>Start emitting automatically when the scene starts.</summary>
    [Property("Start emitting when the scene starts.")]
    public bool PlayOnStart { get; set; } = true;

    /// <summary>Repeat the emission cycle forever.</summary>
    [Property("Repeat the emission cycle (burst + rate for 'duration' seconds) forever.")]
    public bool Loop { get; set; } = true;

    /// <summary>Length of one emission cycle in seconds.</summary>
    [Property("Seconds of emission per cycle.", Min = 0.01, Max = 3600)]
    public float Duration { get; set; } = 5f;

    /// <summary>Particles emitted per second while emitting.</summary>
    [Property("Particles emitted per second while emitting.", Min = 0, Max = 100000)]
    public float EmissionRate { get; set; } = 10f;

    /// <summary>Particles emitted at once at the start of every cycle.</summary>
    [Property("Particles emitted at once at the start of every cycle.", Min = 0, Max = 10000)]
    public int Burst { get; set; }

    /// <summary>Pool size: the maximum number of live particles.</summary>
    [Property("Maximum number of live particles (pool size, allocated once).", Min = 1, Max = 10000)]
    public int MaxParticles { get; set; } = 100;

    /// <summary>Shortest particle lifetime in seconds.</summary>
    [Property("Shortest particle lifetime in seconds.", Min = 0.001)]
    public float LifetimeMin { get; set; } = 1f;

    /// <summary>Longest particle lifetime in seconds.</summary>
    [Property("Longest particle lifetime in seconds.", Min = 0.001)]
    public float LifetimeMax { get; set; } = 1.5f;

    /// <summary>Slowest start speed in units per second.</summary>
    [Property("Slowest start speed in units per second.", Min = 0)]
    public float SpeedMin { get; set; } = 1f;

    /// <summary>Fastest start speed in units per second.</summary>
    [Property("Fastest start speed in units per second.", Min = 0)]
    public float SpeedMax { get; set; } = 2f;

    /// <summary>Emission direction in degrees (0 = right, 90 = up), relative to the object's rotation.</summary>
    [Property("Emission direction in degrees: 0 = right, 90 = up (relative to the object's rotation).")]
    public float Direction { get; set; } = 90f;

    /// <summary>Total cone width in degrees around <see cref="Direction"/> (360 = all directions).</summary>
    [Property("Total cone width in degrees around 'direction'. 0 = a straight line, 360 = all directions.", Min = 0, Max = 360)]
    public float Spread { get; set; } = 30f;

    /// <summary>Acceleration applied to every particle (units/s²).</summary>
    [Property("Acceleration applied to particles in units/s², e.g. [0, -9.8]. World space when worldSpace is on, else local.")]
    public Vector2 Gravity { get; set; }

    /// <summary>Quad size at birth in world units.</summary>
    [Property("Particle size at birth (world units).", Min = 0)]
    public float StartSize { get; set; } = 0.2f;

    /// <summary>Quad size at death in world units.</summary>
    [Property("Particle size at death (world units).", Min = 0)]
    public float EndSize { get; set; } = 0.05f;

    /// <summary>Color at birth.</summary>
    [Property("Color at birth.")]
    public Color StartColor { get; set; } = Color.White;

    /// <summary>Color at death (lerped from <see cref="StartColor"/>, including alpha).</summary>
    [Property("Color at death; color and alpha are interpolated from startColor over the lifetime.")]
    public Color EndColor { get; set; } = new(1, 1, 1, 0);

    /// <summary>When true particles stay where they were emitted; when false they move with the object.</summary>
    [Property("On: particles stay in the world where they were emitted (trails). Off: they move, rotate and scale with the object.")]
    public bool WorldSpace { get; set; } = true;

    /// <summary>Random seed; 0 = different every run, other values are deterministic.</summary>
    [Property("Random seed. 0 = different every run; any other value gives the same particles every run.")]
    public int Seed { get; set; }

    /// <summary>Sorting layer.</summary>
    [Property("Sorting layer. Higher layers draw on top.")]
    public int Layer { get; set; }

    /// <summary>Order within the layer.</summary>
    [Property("Order within the layer. Higher draws on top.")]
    public int Order { get; set; }

    // ---------------------------------------------------------------------------------------------- runtime state

    /// <summary>Number of live particles.</summary>
    public int AliveCount => _alive;

    /// <summary>True while the emitter is emitting new particles (between <see cref="Play"/> and <see cref="Stop"/>/end of a non-looping cycle).</summary>
    public bool IsEmitting => _emitting;

    /// <summary>Current pool capacity (0 until the pool is created).</summary>
    public int Capacity => _pool.Length;

    /// <summary>Total particles emitted since creation (diagnostics).</summary>
    public long TotalEmitted { get; private set; }

    /// <summary>The live particles (valid until the next simulation step).</summary>
    public ReadOnlySpan<Particle2D> Particles => _pool.AsSpan(0, _alive);

    // ---------------------------------------------------------------------------------------------------- control

    /// <inheritdoc />
    public override void OnStart()
    {
        EnsurePool();
        if (PlayOnStart) Play();
    }

    /// <summary>
    /// Starts (or restarts) emission: resets the cycle, re-seeds the random generator when <see cref="Seed"/> is non-zero,
    /// and emits <see cref="Burst"/> particles immediately. Existing particles keep living.
    /// </summary>
    public void Play()
    {
        EnsurePool();
        _rng = Seed != 0 ? Mix((uint)Seed) : (_rng != 0 ? _rng : Mix((uint)Environment.TickCount ^ (uint)RuntimeHelpers.GetHashCode(this)));
        _emitting = true;
        _cycleTime = 0;
        _emitAccumulator = 0;
        EmitInternal(Burst);
    }

    /// <summary>Stops emitting. Existing particles finish their lifetime unless <paramref name="clear"/> is true.</summary>
    public void Stop(bool clear = false)
    {
        _emitting = false;
        _emitAccumulator = 0;
        if (clear) _alive = 0;
    }

    /// <summary>Emits up to <paramref name="count"/> particles now (works while stopped). Returns how many fit in the pool.</summary>
    public int Emit(int count)
    {
        EnsurePool();
        if (_rng == 0) _rng = Seed != 0 ? Mix((uint)Seed) : Mix((uint)Environment.TickCount ^ (uint)RuntimeHelpers.GetHashCode(this));
        return EmitInternal(count);
    }

    /// <inheritdoc />
    public override void OnUpdate(float deltaTime)
    {
        if (Game is null) return; // edit mode
        Simulate(deltaTime);
    }

    /// <summary>
    /// Advances the simulation by <paramref name="deltaTime"/> seconds: ages and moves particles, removes dead ones, then
    /// emits. Called by <see cref="OnUpdate"/>; public for tools and tests. Non-positive or non-finite values are ignored.
    /// </summary>
    public void Simulate(float deltaTime)
    {
        if (!(deltaTime > 0) || !float.IsFinite(deltaTime)) return;
        EnsurePool();

        var g = Gravity;
        if (!float.IsFinite(g.X) || !float.IsFinite(g.Y)) g = Vector2.Zero;
        var dv = g * deltaTime;
        var pool = _pool;
        int i = 0;
        while (i < _alive)
        {
            ref var p = ref pool[i];
            p.Age += deltaTime;
            if (p.Age >= p.Lifetime)
            {
                pool[i] = pool[--_alive]; // swap-remove; keeps the live range packed
                continue;
            }
            p.Velocity += dv;
            p.Position += p.Velocity * deltaTime;
            i++;
        }

        if (!_emitting) return;
        double duration = float.IsFinite(Duration) ? Math.Max(0.01, Duration) : 1.0;
        double rate = float.IsFinite(EmissionRate) ? Math.Clamp(EmissionRate, 0f, 100000f) : 0;
        double remaining = deltaTime;
        for (int guard = 0; remaining > 0 && _emitting && guard < 10000; guard++)
        {
            double step = Math.Min(remaining, duration - _cycleTime);
            if (step < 0) step = 0;
            _emitAccumulator += rate * step;
            int n = (int)(_emitAccumulator + 1e-9);
            if (n > 0)
            {
                _emitAccumulator -= n;
                EmitInternal(n);
            }
            _cycleTime += step;
            remaining -= step;
            if (_cycleTime >= duration - 1e-9)
            {
                if (Loop)
                {
                    _cycleTime = 0;
                    EmitInternal(Burst);
                }
                else _emitting = false;
            }
        }
    }

    private void EnsurePool()
    {
        int cap = Math.Clamp(MaxParticles, 1, MaxPoolSize);
        if (_pool.Length == cap) return;
        var next = new Particle2D[cap];
        int keep = Math.Min(_alive, cap);
        Array.Copy(_pool, next, keep);
        _pool = next;
        _alive = keep;
    }

    private int EmitInternal(int count)
    {
        if (count <= 0) return 0;
        int free = _pool.Length - _alive;
        if (count > free) count = free;
        if (count <= 0) return 0;

        var origin = Vector2.Zero;
        float baseAngle = Direction;
        if (!float.IsFinite(baseAngle)) baseAngle = 90f;
        baseAngle *= MathF.PI / 180f;
        if (WorldSpace && GameObject is { Scene: { } scene } go)
        {
            var m = scene.GetWorldMatrix(go);
            origin = new Vector2(m.M41, m.M42);
            baseAngle += MathF.Atan2(m.M12, m.M11);
        }
        float spread = float.IsFinite(Spread) ? Math.Clamp(Spread, 0f, 360f) * MathF.PI / 180f : 0f;
        float sMin = Finite(SpeedMin, 0), sMax = Finite(SpeedMax, sMin);
        float lMin = MathF.Max(0.001f, Finite(LifetimeMin, 1)), lMax = MathF.Max(0.001f, Finite(LifetimeMax, lMin));

        for (int k = 0; k < count; k++)
        {
            float angle = baseAngle + (NextFloat() - 0.5f) * spread;
            float speed = sMin + (sMax - sMin) * NextFloat();
            float life = lMin + (lMax - lMin) * NextFloat();
            _pool[_alive++] = new Particle2D
            {
                Position = origin,
                Velocity = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * speed,
                Age = 0,
                Lifetime = MathF.Max(0.001f, life),
            };
        }
        TotalEmitted += count;
        return count;
    }

    private static float Finite(float v, float fallback) => float.IsFinite(v) ? v : fallback;

    /// <summary>xorshift32: tiny, allocation-free and identical on every platform (System.Random's sequence is not guaranteed).</summary>
    private float NextFloat()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x;
        return (x >> 8) * (1f / 16777216f);
    }

    private static uint Mix(uint seed)
    {
        uint z = seed * 2654435761u ^ 0x9E3779B9u;
        z ^= z >> 16;
        z *= 0x7FEB352Du;
        z ^= z >> 15;
        return z == 0 ? 1u : z;
    }

    // -------------------------------------------------------------------------------------------------- rendering

    /// <inheritdoc />
    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (_alive == 0 || scene.Services is null) return; // edit mode draws nothing
        var textureId = Texture.IsEmpty ? null : Texture.Id;
        bool world = WorldSpace;
        var m = world ? Matrix4x4.Identity : scene.GetWorldMatrix(owner);
        float s0 = Finite(StartSize, 0), s1 = Finite(EndSize, 0);
        var c0 = StartColor;
        var c1 = EndColor;
        for (int i = 0; i < _alive; i++)
        {
            ref readonly var p = ref _pool[i];
            float t = p.Lifetime > 0 ? Math.Clamp(p.Age / p.Lifetime, 0f, 1f) : 1f;
            float half = MathF.Max(0f, s0 + (s1 - s0) * t) * 0.5f;
            Vector2 center, ax, ay;
            if (world)
            {
                center = p.Position;
                ax = new Vector2(half, 0);
                ay = new Vector2(0, half);
            }
            else
            {
                center = Vector2.Transform(p.Position, m);
                ax = new Vector2(half * m.M11, half * m.M12);
                ay = new Vector2(half * m.M21, half * m.M22);
            }
            queue.Add(new SpriteDraw
            {
                TextureId = textureId, Frame = Frame,
                C0 = center - ax - ay, C1 = center + ax - ay, C2 = center + ax + ay, C3 = center - ax + ay,
                Color = new Color(c0.R + (c1.R - c0.R) * t, c0.G + (c1.G - c0.G) * t, c0.B + (c1.B - c0.B) * t, c0.A + (c1.A - c0.A) * t),
                Layer = Layer, Order = Order, Owner = owner,
            });
        }
    }
}
