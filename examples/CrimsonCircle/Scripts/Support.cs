using Tessera.Audio;
using Tessera.Gameplay;
using Tessera.Particles;

namespace CrimsonCircle;

/// <summary>
/// Plays the particle effects of the game. Every effect is one object under "Effects" with a Particle System, made with the
/// Effects workspace; many explosions at once share it, so nothing is created while playing.
/// </summary>
[ComponentInfo("Effects", Category = "Crimson Circle", Description = "Plays the particle effects of the objects that have a Particle System, by the object's name.")]
public sealed class Effects : GamePart
{
    [Property("1 = all particles, 0.5 = half of them, 0 = none. For slower computers.", Min = 0, Max = 2)] public float Quality { get; set; } = 1;
    [Property("Most particles that may start in one frame.", Min = 10, Max = 5000)] public int MaxPerFrame { get; set; } = 420;

    private readonly Dictionary<string, (Transform Place, ParticleSystem2D System)> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _played = new();
    private long _frame;
    private int _started;

    /// <summary>How often each effect was played.</summary>
    public IReadOnlyDictionary<string, int> Played => _played;
    /// <summary>Effects that were asked for but do not exist.</summary>
    public IReadOnlyCollection<string> Missing => _missing;
    public int Alive => _known.Values.Sum(k => k.System.AliveCount);

    public override void OnStart()
    {
        foreach (var o in GameObject!.Scene!.Objects)
            if (o.GetComponent<ParticleSystem2D>() is { } system && o.Transform is { } place) _known[o.Name] = (place, system);
    }

    /// <summary>Starts particles of an effect. Places outside the screen are skipped.</summary>
    public void Play(string effect, Vector2 at, Vector2 direction, int count, float size = 1)
    {
        if (!_known.TryGetValue(effect, out var known))
        {
            if (_missing.Add(effect)) Log.Warn("crimson", $"There is no effect object named '{effect}'.");
            return;
        }
        _played[effect] = _played.GetValueOrDefault(effect) + 1;
        if (!World.Camera.Sees(at, 2)) return;
        long frame = Game!.Time.FrameCount;
        if (frame != _frame) (_frame, _started) = (frame, 0);
        count = Math.Min((int)MathF.Ceiling(count * Quality), MaxPerFrame - _started);
        if (count <= 0) return;
        _started += count;
        known.Place.Position = new Vector3(at, 0);
        known.Place.Rotation = new Vector3(0, 0, Aim.Angle(direction) * 180 / MathF.PI);
        known.Place.Scale = new Vector3(size, size, 1);
        known.System.Emit(count);
    }
}

/// <summary>Looks ahead to the mouse, keeps inside the map and shakes. The following itself is the engine's CameraFollow2D.</summary>
[ComponentInfo("CameraRig", Category = "Crimson Circle", Description = "Adds looking toward the mouse, map limits and screen shake to a Camera with CameraFollow2D.")]
public sealed class CameraRig : GamePart
{
    [Property("How far the camera moves toward the mouse, in units.", Min = 0, Max = 10)] public float LookAhead { get; set; } = 1.6f;
    [Property("Strength of screen shake. 0 turns it off.", Min = 0, Max = 3)] public float ShakeStrength { get; set; } = 1;

    private float _shake;
    private CameraFollow2D? Follow => GameObject?.GetComponent<CameraFollow2D>();

    public Vector2 Center => GameObject?.Transform is { } t ? new Vector2(t.Position.X, t.Position.Y) : default;
    public Vector2 HalfView => Follow?.GetHalfViewSize() ?? new Vector2(14, 8);

    public bool Sees(Vector2 p, float margin = 0)
    {
        var (d, half) = (p - Center, HalfView);
        return MathF.Abs(d.X) < half.X + margin && MathF.Abs(d.Y) < half.Y + margin;
    }

    public void Shake(float power) => _shake = MathF.Min(1, MathF.Max(_shake, power));

    public override void Clear()
    {
        _shake = 0;
        if (Follow is not { } follow) return;
        follow.UseBounds = true;
        follow.BoundsMin = Vector2.Zero;
        follow.BoundsMax = new Vector2(World.Map.Data.Width, World.Map.Data.Height);
        follow.Offset = Vector2.Zero;
        follow.Snap();
    }

    public override void OnLateUpdate(float deltaTime)
    {
        if (Game is null || Follow is not { } follow) return;
        if (World.Run.IsPlaying)
        {
            var to = World.Hero.MouseWorld - World.Hero.Position;
            float far = to.Length();
            follow.Offset = far < 0.01f ? Vector2.Zero : to / far * LookAhead * Math.Clamp(far / 8, 0, 1);
        }
        follow.EnsureUpdated(deltaTime); // the shake comes after it, so it never adds up
        _shake = MathF.Max(0, _shake - deltaTime * 1.9f);
        if (_shake <= 0 || GameObject?.Transform is not { } t) return;
        float time = (float)Game.Time.Time, power = _shake * _shake * 0.55f * ShakeStrength;
        t.Position += new Vector3(MathF.Sin(time * 71) * power, MathF.Cos(time * 83) * power, 0);
    }
}

/// <summary>Plays the sounds in Assets/Audio and keeps a swarm from playing the same one fifty times at once.</summary>
[ComponentInfo("Sounds", Category = "Crimson Circle", Description = "Plays the sounds of the game.")]
public sealed class Sounds : GamePart
{
    [Property("Loudness of all sounds.", Min = 0, Max = 1)] public float Volume { get; set; } = 0.6f;
    private readonly Dictionary<string, double> _last = new();
    private Dice _dice = new(3);

    /// <summary>Plays "snd-" + name, at most once every <paramref name="gap"/> seconds.</summary>
    public void Play(string name, float volume = 1, float gap = 0.04f)
    {
        if (Game is not { Audio: { } audio } game || Volume <= 0) return;
        double now = game.Time.FrameCount / 60.0;
        if (_last.TryGetValue(name, out double last) && now - last < gap) return;
        _last[name] = now;
        audio.Play("snd-" + name, new AudioPlayOptions(volume * Volume, _dice.Range(0.92f, 1.08f)));
    }
}
