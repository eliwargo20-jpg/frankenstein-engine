using Tessera.Core;

namespace Tessera.Particles;

/// <summary>Makes connections in an effect, with one set of rules for every editor. Problems are explained in words for the user.</summary>
public static class EffectConnections
{
    /// <summary>What a setting takes, or null when it can't be connected.</summary>
    public static EffectValueType? TypeOf(EffectPart part, string key) => !part.CanLink(key) ? null
        : key == EffectModule.EnabledKey ? EffectValueType.Switch : EffectSetting.Of(part.GetType()).First(s => s.Key == key).Accepts;

    /// <summary>Why a control or calculation can't be connected to a setting. Null when it can.</summary>
    public static string? WhyNot(ParticleEffect effect, EffectPart part, string key, string from)
    {
        if (TypeOf(part, key) is not { } wants) return "This setting can't be connected.";
        if (Fitting(effect.TypeOf(from), wants) is { } problem) return problem;
        return part is EffectCalculation c && ParticleEffectLibrary.MakesCircle(effect, from, c.Id) ? "That would go around in a circle." : null;
    }

    /// <summary>Why a control or calculation can't be connected to a control of an added effect. Null when it can.</summary>
    public static string? WhyNot(ParticleEffect effect, EffectControl target, string from) => Fitting(effect.TypeOf(from), target.Type);

    private static string? Fitting(EffectValueType? gives, EffectValueType wants) =>
        gives is null ? "What you connect does not exist any more." : gives == wants ? null : $"This takes {Words(wants)}, not {Words(gives.Value)}.";

    public static string Words(EffectValueType type) => type switch { EffectValueType.Number => "a number", EffectValueType.Color => "a color", _ => "a switch" };

    /// <summary>Connects a setting. An earlier connection of it is replaced. Returns what kept it from working.</summary>
    public static string? Connect(ParticleEffect effect, EffectPart part, string key, string from)
    {
        if (WhyNot(effect, part, key, from) is { } problem) return problem;
        part.Links[key] = new EffectLink(from, EffectLink.Suits(Value(part, key)));
        return null;
    }

    private static object? Value(EffectPart part, string key) =>
        key == EffectModule.EnabledKey ? (part as EffectModule)?.Enabled : EffectSetting.Of(part.GetType()).First(s => s.Key == key).Get(part);

    /// <summary>
    /// Makes a new control for a setting and connects it, so that the effect looks the same until the control is changed.
    /// Returns null when the setting can't be connected or the effect has no room for more controls.
    /// </summary>
    public static EffectControl? Expose(ParticleEffect effect, EffectPart part, string key)
    {
        if (TypeOf(part, key) is not { } type || effect.Controls.Count >= ParticleEffect.MaxControls) return null;
        var setting = EffectSetting.Of(part.GetType()).FirstOrDefault(s => s.Key == key);
        var module = part as EffectModule ?? effect.Modules.FirstOrDefault(m => m == effect.Emission && part is ParticleBurst || m == effect.SubEffects && part is SubEffect);
        var value = Value(part, key);
        var how = EffectLink.Suits(value);
        var control = new EffectControl { Help = setting?.Info.Help ?? module?.Help ?? "" };
        if (type != EffectValueType.Number) control.Value = type == EffectValueType.Switch ? EffectValue.Of(value is true) : EffectValue.Of(how == EffectLinkHow.Set && value is Color c ? c : Color.White);
        else if (how != EffectLinkHow.Set) (control.Value, control.Min, control.Max, control.Help) = (EffectValue.Of(1), 0, 5, $"1 is as designed, 2 is twice as much. {control.Help}");
        else
        {
            float now = value switch { float f => f, int i => i, ParticleValue v => v.Min, _ => 0 };
            control.Value = EffectValue.Of(now);
            (control.Min, control.Max) = Range(now, (float)setting!.Info.Min, (float)setting.Info.Max);
        }
        control.Name = FreeName(effect, setting?.Info.Label ?? module?.Title ?? key, module?.Title);
        control.Id = EffectIds.New(effect, control.Name);
        effect.Controls.Add(control);
        part.Links[key] = new EffectLink(control.Id, how);
        return control;
    }

    /// <summary>Makes a new control that a control of an added effect follows.</summary>
    public static EffectControl? Expose(ParticleEffect effect, SubEffect added, EffectControl target, string addedName)
    {
        if (effect.Controls.Count >= ParticleEffect.MaxControls) return null;
        var name = FreeName(effect, target.Name, addedName);
        var control = new EffectControl { Id = EffectIds.New(effect, name), Name = name, Help = target.Help, Min = target.Min, Max = target.Max, Value = target.Accept(added.ControlValues.Get(target.Id)) ?? target.Value };
        effect.Controls.Add(control);
        added.ControlLinks[target.Id] = control.Id;
        return control;
    }

    /// <summary>A range for a slider: everything for small ranges, else about three times the value.</summary>
    private static (float Min, float Max) Range(float now, float low, float high)
    {
        if (high - low <= 2) return (low, high);
        float reach = 1;
        while (reach < MathF.Abs(now) * 2 && reach < 10000) reach *= reach.ToString("R", System.Globalization.CultureInfo.InvariantCulture)[0] == '2' ? 2.5f : 2;
        float lo = float.IsNaN(low) || low < 0 ? -reach : low;
        return (float.IsNaN(low) ? lo : MathF.Max(lo, low), float.IsNaN(high) ? reach : MathF.Min(reach, high));
    }

    private static string FreeName(ParticleEffect effect, string name, string? around)
    {
        bool Taken(string n) => effect.Controls.Any(c => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase));
        if (Taken(name) && around is not null) name = $"{around}: {name}";
        var free = name;
        for (int n = 2; Taken(free); n++) free = $"{name} {n}";
        return free;
    }
}
