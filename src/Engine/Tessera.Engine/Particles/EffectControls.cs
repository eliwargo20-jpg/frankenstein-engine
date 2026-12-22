using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Particles;

/// <summary>What a control of an effect holds.</summary>
public enum EffectValueType { Number, Color, Switch }

/// <summary>A number, a color or on/off.</summary>
public readonly record struct EffectValue
{
    private EffectValue(EffectValueType type, float number, Color color) => (Type, Number, Color) = (type, number, color);

    public EffectValueType Type { get; }
    public float Number { get; }
    public Color Color { get; }
    public bool On => Number != 0;

    public static EffectValue Of(float number) => new(EffectValueType.Number, float.IsFinite(number) ? Math.Clamp(number, -1e7f, 1e7f) : 0, default);
    public static EffectValue Of(Color color) => new(EffectValueType.Color, 0, color);
    public static EffectValue Of(bool on) => new(EffectValueType.Switch, on ? 1 : 0, default);

    public JsonNode ToJson() => Type switch
    {
        EffectValueType.Number => JsonValue.Create(Json.R(Number)),
        EffectValueType.Color => JsonValue.Create(Color.ToHex()),
        _ => JsonValue.Create(On),
    };

    /// <summary>The kind of JSON value tells the type. Null when it is none of the three.</summary>
    public static EffectValue? FromJson(JsonNode? node)
    {
        if (ParticleCurve.Number(node, out var f)) return Of(f);
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<bool>(out var b)) return Of(b);
        return v.TryGetValue<string>(out var text) && Color.TryParse(text, out var c) ? Of(c) : null;
    }

    public override string ToString() => Type switch { EffectValueType.Number => Number.ToString(CultureInfo.InvariantCulture), EffectValueType.Color => Color.ToHex(), _ => On ? "on" : "off" };
}

/// <summary>Values for the controls of an effect, by the id of the control. Immutable. Controls that are not in it keep the value of the effect.</summary>
public sealed class EffectValues : IEnumerable<KeyValuePair<string, EffectValue>>, IEquatable<EffectValues>
{
    public const int MaxCount = 64;
    public static readonly EffectValues None = new(new SortedDictionary<string, EffectValue>(StringComparer.Ordinal));

    private readonly SortedDictionary<string, EffectValue> _values;
    private string? _key;

    private EffectValues(SortedDictionary<string, EffectValue> values) => _values = values;

    public int Count => _values.Count;
    public EffectValue? Get(string id) => _values.TryGetValue(id, out var v) ? v : null;

    public EffectValues With(string id, EffectValue value) => Get(id) == value ? this : new(new SortedDictionary<string, EffectValue>(_values, StringComparer.Ordinal) { [id] = value });

    public EffectValues Without(string id)
    {
        if (!_values.ContainsKey(id)) return this;
        var left = new SortedDictionary<string, EffectValue>(_values, StringComparer.Ordinal);
        left.Remove(id);
        return left.Count == 0 ? None : new(left);
    }

    /// <summary>The same text for the same values.</summary>
    internal string Key
    {
        get
        {
            if (_key is not null) return _key;
            var b = new StringBuilder();
            foreach (var (id, v) in _values) b.Append(id.Length).Append(':').Append(id).Append('=').Append(v.Type switch { EffectValueType.Number => v.Number.ToString("R", CultureInfo.InvariantCulture), EffectValueType.Color => v.Color.ToHex(), _ => v.On ? "y" : "n" }).Append(';');
            return _key = b.ToString();
        }
    }

    public JsonObject ToJson() => new(_values.Select(v => KeyValuePair.Create(v.Key, (JsonNode?)v.Value.ToJson())));

    /// <summary>Reads <c>{ "size": 2, "color": "#FF0000", "sparks": true }</c>. Null when it is something else.</summary>
    public static EffectValues? FromJson(JsonNode? node)
    {
        if (node is null) return None;
        if (node is not JsonObject o || o.Count > MaxCount) return null;
        var values = new SortedDictionary<string, EffectValue>(StringComparer.Ordinal);
        foreach (var (id, n) in o)
        {
            if (EffectValue.FromJson(n) is not { } v) return null;
            values[id] = v;
        }
        return values.Count == 0 ? None : new(values);
    }

    public bool Equals(EffectValues? other) => other is not null && Key == other.Key;
    public override bool Equals(object? obj) => Equals(obj as EffectValues);
    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
    public IEnumerator<KeyValuePair<string, EffectValue>> GetEnumerator() => _values.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>What a connection does with the setting it goes to.</summary>
public enum EffectLinkHow
{
    /// <summary>The setting gets exactly this value.</summary>
    Set,
    /// <summary>The setting keeps its form (random range, curve, gradient) and is multiplied.</summary>
    Multiply,
    /// <summary>Colors only: light stays light and white stays white, but everything colored gets this color. White changes nothing.</summary>
    Recolor,
}

/// <summary>A connection to a setting, from a control or calculation of the same effect.</summary>
public sealed record EffectLink(string From, EffectLinkHow How = EffectLinkHow.Set)
{
    public JsonNode ToJson() => How == EffectLinkHow.Set ? JsonValue.Create(From) : new JsonObject { ["from"] = From, ["how"] = How.ToString() };

    public static EffectLink? FromJson(JsonNode? node)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var id)) return id.Length is > 0 and <= 64 ? new(id) : null;
        if (node is not JsonObject o || o["from"] is not JsonValue f || !f.TryGetValue<string>(out var from) || from.Length is 0 or > 64) return null;
        if (o["how"] is null) return new(from);
        return o["how"] is JsonValue h && h.TryGetValue<string>(out var how) && Enum.TryParse<EffectLinkHow>(how, true, out var kind) && Enum.IsDefined(kind) ? new(from, kind) : null;
    }

    /// <summary>The way that suits a setting: replace simple values, and keep the form of ranges, curves and gradients.</summary>
    public static EffectLinkHow Suits(object? value) => value switch
    {
        ParticleValue { Mode: not ValueMode.Fixed } => EffectLinkHow.Multiply,
        ParticleGradient g => g.Colors.Any(k => EffectColors.IsColored(k.Color)) ? EffectLinkHow.Recolor : EffectLinkHow.Multiply,
        _ => EffectLinkHow.Set,
    };
}

/// <summary>A named value of an effect that objects, layers and blocks can change. Everything connected to it follows.</summary>
public sealed class EffectControl : EffectPart
{
    /// <summary>Stays the same when the control gets another name.</summary>
    public string Id { get; set; } = "";
    /// <summary>The value unless an object, a layer or a block sets another one. Its type is the type of the control.</summary>
    public EffectValue Value { get; set; } = EffectValue.Of(1);
    public EffectValueType Type => Value.Type;

    [EffectSetting("Name", "What it is called in the Inspector and in blocks.")] public string Name { get; set; } = "";
    [EffectSetting("Hint", "A short explanation for the Inspector.")] public string Help { get; set; } = "";
    [EffectSetting("Lowest", "The left end of the slider. Lower numbers are raised to it.", Min = -10000, Max = 10000)] public float Min { get; set; }
    [EffectSetting("Highest", "The right end of the slider. Higher numbers are lowered to it.", Min = -10000, Max = 10000)] public float Max { get; set; } = 10;

    /// <summary>A value as this control accepts it: numbers inside the range. Null when it has another type.</summary>
    public EffectValue? Accept(EffectValue? value) => value is not { } v || v.Type != Type ? null
        : Type == EffectValueType.Number ? EffectValue.Of(Math.Clamp(v.Number, MathF.Min(Min, Max), MathF.Max(Min, Max))) : v;

    private protected override void WriteHead(JsonObject o) => (o["id"], o["value"]) = (Id, Value.ToJson());
    private protected override void CopyHead(EffectPart to) => (((EffectControl)to).Id, ((EffectControl)to).Value) = (Id, Value);

    private protected override bool ReadHead(string key, JsonNode? node, string path, IssueList issues)
    {
        if (key == "id") { Id = EffectIds.Read(node, Json.Join(path, key), issues) ?? ""; return true; }
        if (key != "value") return false;
        if (EffectValue.FromJson(node) is { } v) Value = v;
        else issues.Error(ParticleIssueCodes.InvalidSetting, "\"value\" must be a number, a color \"#RRGGBB\", or true or false.", Json.Join(path, key));
        return true;
    }
}

public enum EffectMath { Add, Subtract, Multiply, Divide, Smaller, Bigger, Between, Choose, MixColors, ChooseColor }

/// <summary>Works out a new value from others, so that one control can do several things at once.</summary>
public sealed class EffectCalculation : EffectPart
{
    public string Id { get; set; } = "";
    public EffectValueType Type => Kind is EffectMath.MixColors or EffectMath.ChooseColor ? EffectValueType.Color : EffectValueType.Number;

    [EffectSetting("Does", "Between: Mix 0 gives A, 1 gives B, 0.5 the middle. Choose: A when the switch is on, B when it is off.")] public EffectMath Kind { get; set; } = EffectMath.Multiply;
    [EffectSetting("A", "The first number.", Min = -1000000, Max = 1000000, ShowWhen = "!Kind=MixColors,ChooseColor")] public float A { get; set; } = 1;
    [EffectSetting("B", "The second number.", Min = -1000000, Max = 1000000, ShowWhen = "!Kind=MixColors,ChooseColor")] public float B { get; set; } = 1;
    [EffectSetting("Color A", "The first color.", ShowWhen = "Kind=MixColors,ChooseColor")] public Color ColorA { get; set; } = Color.White;
    [EffectSetting("Color B", "The second color.", ShowWhen = "Kind=MixColors,ChooseColor")] public Color ColorB { get; set; } = Color.White;
    [EffectSetting("Mix", "0 is A, 1 is B.", Min = 0, Max = 1, ShowWhen = "Kind=Between,MixColors")] public float Mix { get; set; } = 0.5f;
    [EffectSetting("Switch", "On is A, off is B.", ShowWhen = "Kind=Choose,ChooseColor")] public bool On { get; set; } = true;

    private protected override void WriteHead(JsonObject o) => o["id"] = Id;
    private protected override void CopyHead(EffectPart to) => ((EffectCalculation)to).Id = Id;

    private protected override bool ReadHead(string key, JsonNode? node, string path, IssueList issues)
    {
        if (key != "id") return false;
        Id = EffectIds.Read(node, Json.Join(path, key), issues) ?? "";
        return true;
    }

    /// <summary>The result of the current settings.</summary>
    internal EffectValue Result() => Kind switch
    {
        EffectMath.Add => EffectValue.Of(A + B),
        EffectMath.Subtract => EffectValue.Of(A - B),
        EffectMath.Multiply => EffectValue.Of(A * B),
        EffectMath.Divide => EffectValue.Of(B == 0 ? 0 : A / B),
        EffectMath.Smaller => EffectValue.Of(MathF.Min(A, B)),
        EffectMath.Bigger => EffectValue.Of(MathF.Max(A, B)),
        EffectMath.Between => EffectValue.Of(A + (B - A) * Mix),
        EffectMath.Choose => EffectValue.Of(On ? A : B),
        EffectMath.ChooseColor => EffectValue.Of(On ? ColorA : ColorB),
        _ => EffectValue.Of(new Color(ColorA.R + (ColorB.R - ColorA.R) * Mix, ColorA.G + (ColorB.G - ColorA.G) * Mix, ColorA.B + (ColorB.B - ColorA.B) * Mix, ColorA.A + (ColorB.A - ColorA.A) * Mix)),
    };
}

/// <summary>Ids of controls and calculations. They are unique within one effect.</summary>
public static class EffectIds
{
    internal static string? Read(JsonNode? node, string path, IssueList issues)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var id) && Ids.IsValid(id)) return id;
        issues.Error(ParticleIssueCodes.InvalidSetting, "\"id\" must be 1 to 64 letters, digits, _, - or a dot.", path);
        return null;
    }

    /// <summary>A free id that looks like the name: "Blade size" → "blade-size".</summary>
    public static string New(ParticleEffect effect, string name)
    {
        var b = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) b.Append(c);
            else if (b.Length > 0 && b[^1] != '-') b.Append('-');
        var stem = b.ToString().Trim('-');
        stem = stem.Length == 0 ? "control" : stem.Length > 48 ? stem[..48].Trim('-') : stem;
        var id = stem;
        for (int n = 2; effect.TypeOf(id) is not null; n++) id = $"{stem}-{n}";
        return id;
    }
}

/// <summary>Color calculations of effects.</summary>
internal static class EffectColors
{
    public static bool IsColored(Color c) => ToHsv(c).S > 0.12f;

    public static Color Multiply(Color a, Color b) => new(a.R * b.R, a.G * b.G, a.B * b.B, a.A * b.A);

    /// <summary>See <see cref="EffectLinkHow.Recolor"/>. A gray target has no color to give, so it only darkens.</summary>
    public static Color Recolor(Color design, Color to)
    {
        var (h, s, v) = ToHsv(to);
        if (s < 0.004f) return Multiply(design, to);
        var d = ToHsv(design);
        return FromHsv(h, d.S * s, d.V * v, design.A * to.A);
    }

    public static (float H, float S, float V) ToHsv(Color c)
    {
        float max = MathF.Max(c.R, MathF.Max(c.G, c.B)), min = MathF.Min(c.R, MathF.Min(c.G, c.B)), d = max - min;
        if (max <= 0 || d <= 0) return (0, 0, MathF.Max(0, max));
        float h = max == c.R ? (c.G - c.B) / d : max == c.G ? 2 + (c.B - c.R) / d : 4 + (c.R - c.G) / d;
        return ((h + 6) % 6, d / max, max);
    }

    private static Color FromHsv(float h, float s, float v, float a)
    {
        float Channel(float n)
        {
            float k = (n + h) % 6;
            return v - v * s * MathF.Max(0, MathF.Min(k, MathF.Min(4 - k, 1)));
        }
        return new Color(Channel(5), Channel(3), Channel(1), a);
    }
}

/// <summary>Works out the controls and calculations of one effect and puts the results into the connected settings.</summary>
internal sealed class EffectSolver(ParticleEffect effect, EffectValues given)
{
    private readonly Dictionary<string, EffectValue?> _known = new(StringComparer.Ordinal);

    /// <summary>The value of a control or calculation. Null when there is none, or when it depends on itself.</summary>
    public EffectValue? Of(string id)
    {
        if (_known.TryGetValue(id, out var known)) return known;
        _known[id] = null; // found again on the way: a circle
        EffectValue? value = null;
        if (effect.Controls.FirstOrDefault(c => c.Id == id) is { } control) value = control.Accept(given.Get(id)) ?? control.Accept(control.Value);
        else if (effect.Calculations.FirstOrDefault(c => c.Id == id) is { } calculation)
        {
            var now = (EffectCalculation)calculation.Snapshot();
            Fill(now);
            value = now.Result();
        }
        return _known[id] = value;
    }

    /// <summary>Changes the effect itself, so give this a copy.</summary>
    public void Apply()
    {
        foreach (var (part, _) in effect.Parts()) if (part.Links.Count > 0) Fill(part);
    }

    /// <summary>What a layer or added effect gets for its own controls.</summary>
    public EffectValues For(SubEffect added)
    {
        var values = added.ControlValues;
        foreach (var (id, from) in added.ControlLinks) if (Of(from) is { } v) values = values.With(id, v);
        return values;
    }

    private void Fill(EffectPart part)
    {
        foreach (var (key, link) in part.Links)
        {
            if (Of(link.From) is not { } value) continue;
            if (key == EffectModule.EnabledKey && part is EffectModule { Always: false } module)
            {
                if (value.Type == EffectValueType.Switch) module.Enabled = value.On;
                continue;
            }
            if (EffectSetting.Of(part.GetType()).FirstOrDefault(s => s.Key == key) is { } s && s.Takes(value.Type) && Changed(s, s.Get(part), value, link.How) is { } now) s.Set(part, now);
        }
    }

    private static object? Changed(EffectSetting s, object? design, EffectValue value, EffectLinkHow how)
    {
        float lo = (float)s.Info.Min, hi = (float)s.Info.Max;
        float Fit(float f) => Math.Clamp(f, float.IsNaN(lo) ? -1e7f : lo, float.IsNaN(hi) ? 1e7f : hi);
        bool times = how != EffectLinkHow.Set;
        Color Paint(Color c) => how switch { EffectLinkHow.Set => value.Color, EffectLinkHow.Multiply => EffectColors.Multiply(c, value.Color), _ => EffectColors.Recolor(c, value.Color) };
        switch (design)
        {
            case bool: return value.On;
            case float f: return Fit(times ? f * value.Number : value.Number);
            case int i: return (int)MathF.Round(Fit(times ? i * value.Number : value.Number));
            case Color c: return Paint(c);
            case ParticleValue v when !times: return (ParticleValue)Fit(value.Number);
            case ParticleValue v:
                if (value.Number == 1) return v;
                if (v.Curve is null) { float a = Fit(v.Min * value.Number), b = Fit(v.Max * value.Number); return v.Mode == ValueMode.Fixed ? new ParticleValue(a) : new ParticleValue(MathF.Min(a, b), MathF.Max(a, b)); }
                ParticleCurve Scale(ParticleCurve c) => c.Times(value.Number).Within(Fit(float.MinValue), Fit(float.MaxValue));
                return v.Curve2 is { } second ? new ParticleValue(Scale(v.Curve), Scale(second)) : new ParticleValue(Scale(v.Curve));
            case ParticleGradient g:
                if (times && value.Color == Color.White) return g;
                return new ParticleGradient(g.Colors.Select(k => (k.Time, Paint(k.Color))), g.Alphas.Select(k => (k.Time, Math.Clamp(k.Alpha * value.Color.A, 0, 1))));
            default: return null;
        }
    }
}

/// <summary>Gives effects the three controls everybody needs first: color, size and speed.</summary>
public static class SimpleControls
{
    public const string Color = "color", Size = "size", Speed = "speed";

    /// <summary>
    /// Adds the controls to effects that belong together, the main one first. As long as nobody touches the controls, the effects
    /// look exactly as before. Effects that already have controls are left alone. Returns whether the main effect got them.
    /// </summary>
    public static bool Add(IReadOnlyList<ParticleEffect> effects)
    {
        if (effects.Count == 0 || effects[0].Controls.Count > 0) return false;
        var ids = effects.ToDictionary(e => e.Id);
        foreach (var e in effects) if (e.Controls.Count == 0) AddColor(e);
        foreach (var e in effects)
            foreach (var s in e.SubEffects.Effects)
                if (s.Effect.Id is { } id && ids.TryGetValue(id, out var added) && added.TypeOf(Color) == EffectValueType.Color && e.TypeOf(Color) == EffectValueType.Color
                    && s.ControlValues.Get(Color) is null) s.ControlLinks.TryAdd(Color, Color);
        var main = effects[0];
        Number(main, Size, "Size", "Makes the whole effect bigger or smaller.", main.Whole.Size);
        Number(main, Speed, "Speed", "Plays the whole effect faster or slower.", main.Whole.Speed);
        return true;
    }

    private static void Number(ParticleEffect e, string id, string name, string help, float value)
    {
        e.Controls.Add(new EffectControl { Id = id, Name = name, Help = help, Value = EffectValue.Of(value), Min = MathF.Min(0.1f, value), Max = MathF.Max(5, value) });
        e.Whole.Links[id] = new EffectLink(id);
    }

    private static void AddColor(ParticleEffect e)
    {
        if (e.TypeOf(Color) is not null) return;
        e.Controls.Insert(0, new EffectControl { Id = Color, Name = "Color", Help = "Gives everything colored in this effect another color. White is how it was made.", Value = EffectValue.Of(Core.Color.White) });
        var places = new List<(EffectPart Part, string Key, bool Colored)>();
        void Place(EffectPart part, string key, params Color[] colors) => places.Add((part, key, colors.Any(EffectColors.IsColored)));
        static Color[] Of(ParticleGradient g) => g.Colors.Select(k => k.Color).ToArray();
        if (e.Main.ColorMode == StartColorMode.Gradient) Place(e.Main, "colors", Of(e.Main.Colors));
        else
        {
            Place(e.Main, "color", e.Main.Color);
            if (e.Main.ColorMode == StartColorMode.TwoColors) Place(e.Main, "color2", e.Main.Color2);
        }
        Place(e.Color, "colors", Of(e.Color.Colors));
        if (e.Color.BySpeed) Place(e.Color, "speedColors", Of(e.Color.SpeedColors));
        Place(e.Trail, "colors", Of(e.Trail.Colors));
        Place(e.Look, "tint", e.Look.Tint);
        if (e.Look.Glow > 0) Place(e.Look, "glowColor", e.Look.GlowColor);
        foreach (var (part, key, colored) in places) if (colored) part.Links.TryAdd(key, new EffectLink(Color, EffectLinkHow.Recolor));
        // Without any color there is nothing to replace, so white and gray effects are tinted instead.
        if (!places.Any(p => p.Colored)) e.Look.Links.TryAdd("tint", new EffectLink(Color, EffectLinkHow.Multiply));
    }
}
