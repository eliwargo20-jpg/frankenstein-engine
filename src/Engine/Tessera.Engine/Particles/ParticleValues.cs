using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;

namespace Tessera.Particles;

/// <summary>How a curve continues from one key to the next.</summary>
public enum CurveShape { Smooth, Straight, Step }

/// <summary>
/// One point of a <see cref="ParticleCurve"/>. <see cref="In"/> and <see cref="Out"/> are slopes (value per time) used by
/// smooth segments; null means automatic.
/// </summary>
public sealed record CurveKey(float Time, float Value, CurveShape Shape = CurveShape.Smooth, float? In = null, float? Out = null);

/// <summary>A curve over 0..1, made of keys sorted by time. Before the first and after the last key the value stays the same.</summary>
public sealed class ParticleCurve
{
    public const int MaxKeys = 32;
    /// <summary>Samples in a baked curve.</summary>
    public const int Samples = 256;

    private readonly List<CurveKey> _keys;

    public ParticleCurve(params CurveKey[] keys) : this((IEnumerable<CurveKey>)keys) { }
    public ParticleCurve(IEnumerable<CurveKey> keys)
    {
        _keys = keys.OrderBy(k => k.Time).Take(MaxKeys).ToList();
        if (_keys.Count == 0) _keys.Add(new CurveKey(0, 1));
    }

    public IReadOnlyList<CurveKey> Keys => _keys;

    /// <summary>A smooth curve through evenly spaced values.</summary>
    public static ParticleCurve Through(params float[] values) =>
        new(values.Select((v, i) => new CurveKey(values.Length < 2 ? 0 : (float)i / (values.Length - 1), v)));

    /// <summary>A straight line from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static ParticleCurve Line(float from, float to) => new(new CurveKey(0, from, CurveShape.Straight), new CurveKey(1, to, CurveShape.Straight));

    public float Evaluate(float t)
    {
        if (t <= _keys[0].Time) return _keys[0].Value;
        if (t >= _keys[^1].Time) return _keys[^1].Value;
        int i = 0;
        while (i < _keys.Count - 2 && t >= _keys[i + 1].Time) i++;
        var (a, b) = (_keys[i], _keys[i + 1]);
        float span = b.Time - a.Time;
        if (span <= 1e-6f) return b.Value;
        float u = (t - a.Time) / span;
        switch (a.Shape)
        {
            case CurveShape.Step: return a.Value;
            case CurveShape.Straight: return a.Value + (b.Value - a.Value) * u;
        }
        // Hermite: the same curve as a cubic Bezier whose handles follow the slopes.
        float m0 = SlopeOut(i) * span, m1 = SlopeIn(i + 1) * span, u2 = u * u, u3 = u2 * u;
        return (2 * u3 - 3 * u2 + 1) * a.Value + (u3 - 2 * u2 + u) * m0 + (-2 * u3 + 3 * u2) * b.Value + (u3 - u2) * m1;
    }

    /// <summary>The slope with which the curve leaves key <paramref name="i"/>.</summary>
    public float SlopeOut(int i) => _keys[i].Out ?? AutoSlope(i);
    /// <summary>The slope with which the curve arrives at key <paramref name="i"/>.</summary>
    public float SlopeIn(int i) => _keys[i].In ?? AutoSlope(i);

    private float AutoSlope(int i)
    {
        if (i == 0 || i == _keys.Count - 1) return 0;
        var (p, k, n) = (_keys[i - 1], _keys[i], _keys[i + 1]);
        // Flat at peaks and valleys, so a smooth curve never shoots past its keys.
        if ((k.Value - p.Value) * (n.Value - k.Value) <= 0) return 0;
        float left = (k.Value - p.Value) / Math.Max(1e-4f, k.Time - p.Time), right = (n.Value - k.Value) / Math.Max(1e-4f, n.Time - k.Time);
        return 2 * left * right / (left + right);
    }

    private float[]? _baked;
    /// <summary>The result of <see cref="Bake"/>, made once. Do not change it.</summary>
    internal float[] Baked => _baked ??= Bake();

    public float[] Bake()
    {
        var r = new float[Samples + 1];
        for (int i = 0; i <= Samples; i++) r[i] = Evaluate((float)i / Samples);
        return r;
    }

    /// <summary>The same curve with all values multiplied.</summary>
    public ParticleCurve Times(float factor) => new(_keys.Select(k => k with { Value = k.Value * factor, In = k.In * factor, Out = k.Out * factor }));

    /// <summary>
    /// This curve, or a tamer one that never leaves <paramref name="min"/>..<paramref name="max"/>. Steep handles can push a
    /// curve past its keys, and a file with such a curve would be refused.
    /// </summary>
    public ParticleCurve Within(float min, float max)
    {
        var keys = _keys.Select(k => k with { Value = Math.Clamp(k.Value, min, max) }).ToList();
        var curve = new ParticleCurve(keys);
        for (int i = 0; i < 8 && Leaves(curve); i++)
        {
            keys = keys.Select(k => k with { In = k.In / 2, Out = k.Out / 2 }).ToList();
            curve = new ParticleCurve(keys);
        }
        return Leaves(curve) ? new ParticleCurve(keys.Select(k => k with { In = null, Out = null })) : curve;

        bool Leaves(ParticleCurve c) => c.Bake().Any(v => v < min - Slack(min) || v > max + Slack(max));
    }

    /// <summary>How far past a limit a curve may be because of rounding.</summary>
    internal static double Slack(double limit) => 1e-4 + Math.Abs(limit) * 1e-6;

    public JsonArray ToJson()
    {
        var a = new JsonArray();
        foreach (var k in _keys)
        {
            var o = new JsonObject { ["time"] = Json.R(k.Time), ["value"] = Json.R(k.Value) };
            if (k.Shape != CurveShape.Smooth) o["shape"] = k.Shape.ToString();
            if (k.In is { } i) o["in"] = Json.R(i);
            if (k.Out is { } u) o["out"] = Json.R(u);
            a.Add(o);
        }
        return a;
    }

    /// <summary>Reads a curve. Returns null and a reason when it is not one.</summary>
    public static ParticleCurve? FromJson(JsonNode? node, out string problem)
    {
        problem = $"must be a list of 1 to {MaxKeys} keys such as {{ \"time\": 0, \"value\": 1 }}";
        if (node is not JsonArray { Count: >= 1 and <= MaxKeys } a) return null;
        var keys = new List<CurveKey>();
        foreach (var n in a)
        {
            if (n is not JsonObject o || !Number(o["time"], out var t) || !Number(o["value"], out var v)) return null;
            if (t is < 0 or > 1) { problem = "has a key outside time 0 to 1"; return null; }
            var shape = CurveShape.Smooth;
            if (o["shape"] is { } s && !(s is JsonValue sv && sv.TryGetValue<string>(out var text) && Enum.TryParse(text, true, out shape) && Enum.IsDefined(shape)))
            { problem = "has a key with an unknown \"shape\" (use Smooth, Straight or Step)"; return null; }
            keys.Add(new CurveKey(t, v, shape, Number(o["in"], out var si) ? si : null, Number(o["out"], out var so) ? so : null));
        }
        return new ParticleCurve(keys);
    }

    internal static bool Number(JsonNode? n, out float f)
    {
        f = 0;
        if (!Json.TryNumber(n, out var d) || !double.IsFinite(d) || Math.Abs(d) > 1e7) return false;
        f = (float)d;
        return true;
    }
}

/// <summary>Where a <see cref="ParticleValue"/> gets its number from.</summary>
public enum ValueMode
{
    /// <summary>Always the same number.</summary>
    Fixed,
    /// <summary>A random number between two numbers, picked once per particle.</summary>
    Random,
    /// <summary>A curve over time.</summary>
    Curve,
    /// <summary>Every particle follows its own line between two curves.</summary>
    RandomCurve,
}

/// <summary>A number that can be fixed, random, or change over time. Immutable.</summary>
public sealed class ParticleValue
{
    public ValueMode Mode { get; }
    /// <summary>The fixed number, or the lower end of the random range.</summary>
    public float Min { get; }
    /// <summary>The upper end of the random range (the same as <see cref="Min"/> for a fixed number).</summary>
    public float Max { get; }
    public ParticleCurve? Curve { get; }
    public ParticleCurve? Curve2 { get; }

    public ParticleValue(float value) => (Mode, Min, Max) = (ValueMode.Fixed, value, value);
    public ParticleValue(float min, float max) => (Mode, Min, Max) = (ValueMode.Random, min, max);
    public ParticleValue(ParticleCurve curve) => (Mode, Curve, Min, Max) = (ValueMode.Curve, curve, curve.Evaluate(0), curve.Evaluate(1));
    public ParticleValue(ParticleCurve a, ParticleCurve b) => (Mode, Curve, Curve2, Min, Max) = (ValueMode.RandomCurve, a, b, a.Evaluate(0), b.Evaluate(0));

    public static implicit operator ParticleValue(float value) => new(value);
    public static implicit operator ParticleValue((float Min, float Max) range) => new(range.Min, range.Max);
    public static implicit operator ParticleValue(ParticleCurve curve) => new(curve);

    /// <summary>The value at <paramref name="t"/> (0..1); <paramref name="random"/> (0..1) picks within a range.</summary>
    public float Evaluate(float t, float random) => Mode switch
    {
        ValueMode.Fixed => Min,
        ValueMode.Random => Min + (Max - Min) * random,
        ValueMode.Curve => Curve!.Evaluate(t),
        _ => Curve!.Evaluate(t) + (Curve2!.Evaluate(t) - Curve.Evaluate(t)) * random,
    };

    /// <summary>The same kind of value with another mode, keeping what it looked like as far as possible.</summary>
    public ParticleValue As(ValueMode mode) => mode == Mode ? this : mode switch
    {
        ValueMode.Fixed => new(Max),
        ValueMode.Random => new(Math.Min(Min, Max), Math.Max(Min, Max)),
        ValueMode.Curve => new(Curve ?? ParticleCurve.Line(Min, Max)),
        _ => new(Curve ?? ParticleCurve.Line(Min, Min), ParticleCurve.Line(Max, Max)),
    };

    /// <summary>Smallest and largest value it can give.</summary>
    public (float Low, float High) Range()
    {
        if (Curve is null) return (Math.Min(Min, Max), Math.Max(Min, Max));
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var c in new[] { Curve, Curve2 ?? Curve })
            for (int i = 0; i <= 64; i++) { var v = c.Evaluate(i / 64f); lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
        return (lo, hi);
    }

    public JsonNode ToJson() => Mode switch
    {
        ValueMode.Fixed => JsonValue.Create(Json.R(Min)),
        ValueMode.Random => new JsonObject { ["random"] = new JsonArray(Json.R(Min), Json.R(Max)) },
        ValueMode.Curve => new JsonObject { ["curve"] = Curve!.ToJson() },
        _ => new JsonObject { ["curves"] = new JsonArray(Curve!.ToJson(), Curve2!.ToJson()) },
    };

    public static ParticleValue? FromJson(JsonNode? node, out string problem)
    {
        problem = "must be a number, { \"random\": [min, max] }, { \"curve\": [keys] } or { \"curves\": [[keys], [keys]] }";
        if (ParticleCurve.Number(node, out var f)) return new ParticleValue(f);
        if (node is not JsonObject { Count: 1 } o) return null;
        if (o["random"] is JsonArray { Count: 2 } r && ParticleCurve.Number(r[0], out var a) && ParticleCurve.Number(r[1], out var b)) return new ParticleValue(a, b);
        if (o["curve"] is { } c) return ParticleCurve.FromJson(c, out problem) is { } curve ? new ParticleValue(curve) : null;
        if (o["curves"] is JsonArray { Count: 2 } two)
            return ParticleCurve.FromJson(two[0], out problem) is { } c1 && ParticleCurve.FromJson(two[1], out problem) is { } c2 ? new ParticleValue(c1, c2) : null;
        return null;
    }
}

/// <summary>Colors over 0..1 with separate color and opacity keys. Immutable.</summary>
public sealed class ParticleGradient
{
    public const int MaxKeys = 16;
    public const int Samples = 128;

    public IReadOnlyList<(float Time, Color Color)> Colors { get; }
    public IReadOnlyList<(float Time, float Alpha)> Alphas { get; }

    public ParticleGradient(IEnumerable<(float Time, Color Color)> colors, IEnumerable<(float Time, float Alpha)> alphas)
    {
        var c = colors.OrderBy(k => k.Time).Take(MaxKeys).Select(k => (k.Time, k.Color with { A = 1 })).ToList();
        var a = alphas.OrderBy(k => k.Time).Take(MaxKeys).ToList();
        Colors = c.Count > 0 ? c : [(0, Color.White)];
        Alphas = a.Count > 0 ? a : [(0, 1f)];
    }

    /// <summary>Evenly spaced colors, e.g. "#FFEE88", "#FF4400", "#00000000". Their opacity is used too.</summary>
    public static ParticleGradient Of(params string[] colors)
    {
        var parsed = colors.Select((c, i) => (Time: colors.Length < 2 ? 0f : (float)i / (colors.Length - 1), Color: Color.Parse(c))).ToList();
        return new ParticleGradient(parsed, parsed.Select(p => (p.Time, p.Color.A)));
    }

    /// <summary>White that fades out.</summary>
    public static ParticleGradient FadeOut => new([(0, Color.White)], [(0f, 1f), (0.6f, 0.8f), (1f, 0f)]);

    public Color Evaluate(float t)
    {
        var c = Colors[^1].Color;
        if (t <= Colors[0].Time) c = Colors[0].Color;
        else
            for (int i = 1; i < Colors.Count; i++)
                if (t < Colors[i].Time)
                {
                    var (a, b) = (Colors[i - 1], Colors[i]);
                    float u = (t - a.Time) / Math.Max(1e-6f, b.Time - a.Time);
                    c = new Color(a.Color.R + (b.Color.R - a.Color.R) * u, a.Color.G + (b.Color.G - a.Color.G) * u, a.Color.B + (b.Color.B - a.Color.B) * u);
                    break;
                }
        float alpha = Alphas[^1].Alpha;
        if (t <= Alphas[0].Time) alpha = Alphas[0].Alpha;
        else
            for (int i = 1; i < Alphas.Count; i++)
                if (t < Alphas[i].Time)
                {
                    var (a, b) = (Alphas[i - 1], Alphas[i]);
                    alpha = a.Alpha + (b.Alpha - a.Alpha) * ((t - a.Time) / Math.Max(1e-6f, b.Time - a.Time));
                    break;
                }
        return c with { A = alpha };
    }

    public Color[] Bake()
    {
        var r = new Color[Samples + 1];
        for (int i = 0; i <= Samples; i++) r[i] = Evaluate((float)i / Samples);
        return r;
    }

    public JsonObject ToJson() => new()
    {
        ["colors"] = new JsonArray(Colors.Select(k => (JsonNode)new JsonObject { ["time"] = Json.R(k.Time), ["color"] = k.Color.ToHex() }).ToArray()),
        ["opacity"] = new JsonArray(Alphas.Select(k => (JsonNode)new JsonObject { ["time"] = Json.R(k.Time), ["value"] = Json.R(k.Alpha) }).ToArray()),
    };

    public static ParticleGradient? FromJson(JsonNode? node, out string problem)
    {
        problem = "must look like { \"colors\": [{ \"time\": 0, \"color\": \"#FFFFFF\" }], \"opacity\": [{ \"time\": 0, \"value\": 1 }] }";
        if (node is not JsonObject o || o["colors"] is not JsonArray { Count: >= 1 and <= MaxKeys } cs || o["opacity"] is not JsonArray { Count: >= 1 and <= MaxKeys } os) return null;
        var colors = new List<(float, Color)>();
        var alphas = new List<(float, float)>();
        foreach (var n in cs)
        {
            if (n is not JsonObject k || !ParticleCurve.Number(k["time"], out var t) || t is < 0 or > 1
                || k["color"] is not JsonValue v || !v.TryGetValue<string>(out var text) || !Color.TryParse(text, out var c)) return null;
            colors.Add((t, c));
        }
        foreach (var n in os)
        {
            if (n is not JsonObject k || !ParticleCurve.Number(k["time"], out var t) || t is < 0 or > 1 || !ParticleCurve.Number(k["value"], out var a) || a is < 0 or > 1) return null;
            alphas.Add((t, a));
        }
        return new ParticleGradient(colors, alphas);
    }
}
