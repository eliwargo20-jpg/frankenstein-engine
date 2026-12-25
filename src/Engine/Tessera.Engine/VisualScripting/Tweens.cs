using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Physics3D;

namespace Tessera.VisualScripting;

/// <summary>How a smooth change spreads over its time.</summary>
public static class Easing
{
    public const string Smoothly = "smoothly";

    private static readonly (string Name, Func<double, double> Curve)[] Curves =
    [
        (Smoothly, t => t * t * (3 - 2 * t)),
        ("evenly", t => t),
        ("speeding up", t => t * t),
        ("slowing down", t => t * (2 - t)),
        ("past it and back", t => { const double s = 1.70158; t -= 1; return t * t * ((s + 1) * t + s) + 1; }),
        ("with a bounce", Bounce),
        ("like a spring", t => t is 0 or 1 ? t : Math.Pow(2, -10 * t) * Math.Sin((t - 0.075) * (2 * Math.PI) / 0.3) + 1),
    ];

    /// <summary>The names to choose from in a block.</summary>
    public static readonly IReadOnlyList<string> Names = Curves.Select(c => c.Name).ToArray();

    /// <summary>How far the change is (0 = start, 1 = end) when this part of its time (0 to 1) is over. Unknown names change smoothly.</summary>
    public static double At(string name, double time)
    {
        time = Math.Clamp(time, 0, 1);
        foreach (var (n, curve) in Curves)
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return curve(time);
        return Curves[0].Curve(time);
    }

    private static double Bounce(double t)
    {
        const double n = 7.5625, d = 2.75;
        if (t < 1 / d) return n * t * t;
        if (t < 2 / d) { t -= 1.5 / d; return n * t * t + 0.75; }
        if (t < 2.5 / d) { t -= 2.25 / d; return n * t * t + 0.9375; }
        t -= 2.625 / d;
        return n * t * t + 0.984375;
    }
}

/// <summary>What a smooth change changes. An object has at most one change of each kind: a new one takes the place of the one before.</summary>
internal enum TweenKind { Position, Rotation, Scale, Opacity, Color }

/// <summary>The smooth changes one script made on its object. They go on while the script does other things.</summary>
internal sealed class Tweens
{
    private sealed class Tween
    {
        public required TweenKind Kind;
        public required Action<float> Set;
        public required string Easing;
        public required double Seconds;
        public required ScriptThread? Owner;
        public double Time;
    }

    private readonly List<Tween> _running = new();

    public bool Any => _running.Count > 0;

    /// <summary>True while the change of this kind that this script stack started is still going on.</summary>
    public bool IsRunning(TweenKind kind, ScriptThread? owner) => _running.Any(t => t.Kind == kind && ReferenceEquals(t.Owner, owner));

    /// <summary>Starts a change. <paramref name="set"/> gets how far it is: 0 at the start, 1 at the end, and beyond for a spring.</summary>
    public void Start(TweenKind kind, double seconds, string easing, ScriptThread? owner, Action<float> set)
    {
        Stop(kind);
        if (!(seconds > 0)) { set(1); return; }
        _running.Add(new Tween { Kind = kind, Seconds = seconds, Easing = easing, Owner = owner, Set = set });
    }

    public void Stop(TweenKind kind) => _running.RemoveAll(t => t.Kind == kind);
    public void StopAll() => _running.Clear();

    public void Update(GameObject self, double dt)
    {
        for (int i = 0; i < _running.Count; i++)
        {
            var t = _running[i];
            t.Time += dt;
            bool done = t.Time >= t.Seconds - 1e-6; // sixty sixtieths of a second can add up to a hair less than one
            t.Set(done ? 1 : (float)Easing.At(t.Easing, t.Time / t.Seconds));
            // A body that glides doesn't gather speed from gravity meanwhile, or it would shoot off at the end.
            if (t.Kind == TweenKind.Position)
            {
                if (self.GetComponent<Rigidbody2D>() is { } body) body.Velocity = Vector2.Zero;
                if (self.GetComponent<Rigidbody3D>() is { } body3) body3.Velocity = Vector3.Zero;
            }
            else if (t.Kind == TweenKind.Rotation && self.GetComponent<Rigidbody2D>() is { } turning) turning.AngularVelocity = 0;
            if (done) _running.RemoveAt(i--);
        }
    }
}
