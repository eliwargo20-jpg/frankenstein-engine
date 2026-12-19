using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Particles;

/// <summary>Validation codes of particle effects (TS1680-TS1689).</summary>
public static class ParticleIssueCodes
{
    /// <summary>The effect file cannot be read.</summary>
    public const string InvalidEffect = "TS1680";
    /// <summary>Two effects have the same id.</summary>
    public const string DuplicateEffect = "TS1681";
    /// <summary>A setting has a value it cannot have.</summary>
    public const string InvalidSetting = "TS1682";
    /// <summary>A module or setting this version does not know; it is kept.</summary>
    public const string UnknownSetting = "TS1683";
    /// <summary>An effect uses an asset that does not exist or has the wrong type.</summary>
    public const string EffectReference = "TS1684";
    /// <summary>Effects that start each other in a circle or too deep.</summary>
    public const string EffectDepth = "TS1685";
    /// <summary>The effect never makes a particle.</summary>
    public const string EmitsNothing = "TS1686";
    /// <summary>A ParticleSystem2D has no effect.</summary>
    public const string NoEffect = "TS1687";
}

/// <summary>Describes one setting of an effect: what the Inspector calls it, what it does and which numbers make sense.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class EffectSettingAttribute(string label, string help) : Attribute
{
    public string Label { get; } = label;
    public string Help { get; } = help;
    public double Min { get; init; } = double.NaN;
    public double Max { get; init; } = double.NaN;
    /// <summary>For asset references.</summary>
    public AssetType AssetType { get; init; } = AssetType.Any;
    /// <summary>Only shown while another setting has one of these values, e.g. "Kind=Cone,Line". A leading "!" turns it around.</summary>
    public string? ShowWhen { get; init; }
}

/// <summary>A setting found on a module or list entry. The file format, the Inspector and the checks all use this list.</summary>
public sealed class EffectSetting
{
    private static readonly Dictionary<Type, IReadOnlyList<EffectSetting>> Cache = new();

    public required PropertyInfo Property { get; init; }
    public required EffectSettingAttribute Info { get; init; }
    /// <summary>Name in the file.</summary>
    public required string Key { get; init; }
    public Type Type => Property.PropertyType;
    public object? Get(object owner) => Property.GetValue(owner);
    public void Set(object owner, object? value) => Property.SetValue(owner, value);

    public bool IsShown(object owner)
    {
        if (Info.ShowWhen is not { } rule) return true;
        bool not = rule.StartsWith('!');
        var parts = rule.TrimStart('!').Split('=');
        var value = Convert.ToString(owner.GetType().GetProperty(parts[0])!.GetValue(owner), System.Globalization.CultureInfo.InvariantCulture) ?? "";
        return parts[1].Split(',').Contains(value, StringComparer.OrdinalIgnoreCase) != not;
    }

    public static IReadOnlyList<EffectSetting> Of(Type type)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(type, out var known)) return known;
            return Cache[type] = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => (p, a: p.GetCustomAttribute<EffectSettingAttribute>())).Where(x => x.a is not null).OrderBy(x => x.p.MetadataToken)
                .Select(x => new EffectSetting { Property = x.p, Info = x.a!, Key = char.ToLowerInvariant(x.p.Name[0]) + x.p.Name[1..] }).ToList();
        }
    }
}

/// <summary>Anything with settings: a module, a burst or an added effect.</summary>
public abstract class EffectPart
{
    /// <summary>Settings from the file this version does not know. They are written back unchanged.</summary>
    private JsonObject? _unknown;

    public JsonObject ToJson()
    {
        var o = new JsonObject();
        WriteHead(o);
        foreach (var s in EffectSetting.Of(GetType())) o[s.Key] = Write(s.Get(this));
        if (_unknown is not null) foreach (var (k, v) in _unknown) o.TryAdd(k, v?.DeepClone());
        return o;
    }

    /// <summary>Takes over all settings of another part of the same kind, also whether a module is switched on.</summary>
    public void CopyFrom(EffectPart other)
    {
        if (other.GetType() != GetType()) throw new ArgumentException("Both parts must be of the same kind.", nameof(other));
        Read(other.ToJson(), "", new IssueList());
    }

    private protected virtual void WriteHead(JsonObject o) { }
    private protected virtual bool ReadHead(string key, JsonNode? node, string path, IssueList issues) => false;

    private static JsonNode? Write(object? value) => value switch
    {
        null => null,
        bool b => b,
        int i => i,
        float f => Json.R(f),
        string s => s,
        Enum e => e.ToString(),
        Vector2 v => Json.Vec(v),
        Color c => c.ToHex(),
        AssetRef a => a.IsEmpty ? null : a.Id,
        ParticleValue v => v.ToJson(),
        ParticleGradient g => g.ToJson(),
        IList list => new JsonArray(list.Cast<EffectPart>().Select(p => (JsonNode)p.ToJson()).ToArray()),
        _ => throw new NotSupportedException(value.GetType().Name),
    };

    /// <summary>Reads settings from <paramref name="o"/>. Wrong values are errors: the effect is then not opened, so its file is never overwritten.</summary>
    internal void Read(JsonObject o, string path, IssueList issues)
    {
        var settings = EffectSetting.Of(GetType());
        foreach (var (key, node) in o)
        {
            if (ReadHead(key, node, path, issues)) continue;
            var s = settings.FirstOrDefault(x => x.Key == key);
            var at = Json.Join(path, key);
            if (s is not null) { ReadSetting(s, node, at, issues); continue; }
            (_unknown ??= new JsonObject())[key] = node?.DeepClone();
            issues.Warning(ParticleIssueCodes.UnknownSetting, $"This version doesn't know the setting \"{key}\". It is kept in the file but does nothing.", at);
        }
    }

    private void ReadSetting(EffectSetting s, JsonNode? node, string at, IssueList issues)
    {
        void Bad(string expected) => issues.Error(ParticleIssueCodes.InvalidSetting, $"\"{s.Key}\" {expected}.", at);
        string? text = node is JsonValue tv && tv.TryGetValue<string>(out var t0) ? t0 : null;
        if (s.Type == typeof(bool)) { if (node is JsonValue v && v.TryGetValue<bool>(out var b)) s.Set(this, b); else Bad("must be true or false"); }
        else if (s.Type == typeof(float) || s.Type == typeof(int))
        {
            if (!ParticleCurve.Number(node, out var f)) Bad("must be a number");
            else if (f < s.Info.Min || f > s.Info.Max) Bad(OutOfRange(s));
            else s.Set(this, s.Type == typeof(int) ? (object)(int)MathF.Round(f) : f);
        }
        else if (s.Type == typeof(string)) { if (text is null && node is not null) Bad("must be text"); else s.Set(this, text ?? ""); }
        else if (s.Type.IsEnum)
        {
            if (text is not null && Enum.TryParse(s.Type, text, true, out var e) && Enum.IsDefined(s.Type, e!)) s.Set(this, e);
            else Bad($"must be one of {string.Join(", ", Enum.GetNames(s.Type))}");
        }
        else if (s.Type == typeof(Vector2))
        {
            if (node is JsonArray { Count: 2 } a && ParticleCurve.Number(a[0], out var x) && ParticleCurve.Number(a[1], out var y)) s.Set(this, new Vector2(x, y));
            else Bad("must be [x, y]");
        }
        else if (s.Type == typeof(Color)) { if (Color.TryParse(text, out var c)) s.Set(this, c); else Bad("must be a color \"#RRGGBB\""); }
        else if (s.Type == typeof(AssetRef))
        {
            if (node is null || text == "") s.Set(this, AssetRef.None);
            else if (Ids.IsValid(text)) s.Set(this, new AssetRef(text));
            else Bad("must be an asset id or null");
        }
        else if (s.Type == typeof(ParticleValue))
        {
            if (ParticleValue.FromJson(node, out var why) is not { } pv) Bad(why);
            else if (pv.Range() is var (lo, hi) && (lo < s.Info.Min - ParticleCurve.Slack(s.Info.Min) || hi > s.Info.Max + ParticleCurve.Slack(s.Info.Max))) Bad(OutOfRange(s));
            else s.Set(this, pv);
        }
        else if (s.Type == typeof(ParticleGradient)) { if (ParticleGradient.FromJson(node, out var why) is { } g) s.Set(this, g); else Bad(why); }
        else if (typeof(IList).IsAssignableFrom(s.Type))
        {
            var list = (IList)s.Get(this)!;
            list.Clear();
            if (node is not JsonArray items || items.Count > ParticleEffect.MaxListItems) { Bad($"must be a list of at most {ParticleEffect.MaxListItems} entries"); return; }
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is not JsonObject io) { Bad("must be a list of { … } entries"); return; }
                var part = (EffectPart)Activator.CreateInstance(s.Type.GetGenericArguments()[0])!;
                part.Read(io, $"{at}[{i}]", issues);
                list.Add(part);
            }
        }
    }

    private static string OutOfRange(EffectSetting s) =>
        $"must be {(double.IsNaN(s.Info.Max) ? $"at least {s.Info.Min}" : double.IsNaN(s.Info.Min) ? $"at most {s.Info.Max}" : $"from {s.Info.Min} to {s.Info.Max}")}";
}

/// <summary>One section of an effect, shown as a card in the Inspector. Switched-off modules keep their settings.</summary>
public abstract class EffectModule(string key, string title, string help, bool always = false) : EffectPart
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    public string Help { get; } = help;
    /// <summary>The module is part of every effect and can't be switched off.</summary>
    public bool Always { get; } = always;
    public bool Enabled { get; set; } = always;

    private protected override void WriteHead(JsonObject o) { if (!Always) o["enabled"] = Enabled; }

    private protected override bool ReadHead(string key, JsonNode? node, string path, IssueList issues)
    {
        if (key != "enabled" || Always) return false;
        if (node is JsonValue v && v.TryGetValue<bool>(out var b)) Enabled = b;
        else issues.Error(ParticleIssueCodes.InvalidSetting, "\"enabled\" must be true or false.", Json.Join(path, key));
        return true;
    }
}
