namespace CrimsonCircle;

/// <summary>Random numbers that are the same for the same seed on every computer. The whole state is one number, so a run can save it.</summary>
public struct Dice
{
    public uint State;

    public Dice(int seed)
    {
        unchecked
        {
            uint h = (uint)seed * 2654435769u + 0x9E3779B9u;
            h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13;
            State = h == 0 ? 1u : h;
        }
    }

    public uint Next()
    {
        uint s = State;
        s ^= s << 13; s ^= s >> 17; s ^= s << 5;
        return State = s;
    }

    /// <summary>From 0 up to, but not including, 1.</summary>
    public float Float() => (Next() >> 8) / 16777216f;
    public float Range(float from, float to) => from + (to - from) * Float();
    /// <summary>From 0 up to, but not including, <paramref name="count"/>.</summary>
    public int Int(int count) => count <= 1 ? 0 : (int)(Next() % (uint)count);
    public int Between(int from, int to) => from + Int(to - from + 1);
    public bool Chance(float p) => Float() < p;
    public Vector2 Direction() => Aim.Of(Float() * MathF.Tau);

    public void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--) { int j = Int(i + 1); (list[i], list[j]) = (list[j], list[i]); }
    }
}

/// <summary>Angles and directions.</summary>
public static class Aim
{
    public static Vector2 Of(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
    public static float Angle(Vector2 v) => MathF.Atan2(v.Y, v.X);
    public static Vector2 Turn(Vector2 v, float angle)
    {
        var (s, c) = MathF.SinCos(angle);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }
    public static Vector2 Side(Vector2 v) => new(-v.Y, v.X);
    public static Vector2 Unit(Vector2 v, Vector2 fallback = default) => v.LengthSquared() > 1e-10f ? Vector2.Normalize(v) : fallback;

    /// <summary>The shortest way from one angle to another, from -π to π.</summary>
    public static float Difference(float from, float to)
    {
        float d = (to - from) % MathF.Tau;
        return d > MathF.PI ? d - MathF.Tau : d < -MathF.PI ? d + MathF.Tau : d;
    }

    /// <summary>Turns a direction to another one by at most <paramref name="step"/> radians.</summary>
    public static Vector2 Towards(Vector2 from, Vector2 to, float step)
    {
        float a = Angle(from), d = Difference(a, Angle(to));
        return Of(a + Math.Clamp(d, -step, step));
    }

    /// <summary>A value that closes in on a target equally fast at any frame rate.</summary>
    public static float Ease(float now, float target, float speed, float dt) => target + (now - target) * MathF.Exp(-speed * dt);

    /// <summary>Distance from a point to the line from a to b.</summary>
    public static float ToLine(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a;
        float t = d.LengthSquared() < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + d * t);
    }
}
