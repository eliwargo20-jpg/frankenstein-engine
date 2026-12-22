using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks that play and change particle effects. An empty object name means "this object".</summary>
internal static class BuiltInEffectBlocks
{
    private static readonly BlockInput Target = new("object", BlockType.Object, BlockValue.Text(""));
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));

    private static IEnumerable<ParticleSystem2D> Systems(BlockContext c, BlockValue v)
    {
        var o = v.AsObject() is null && v.AsText().Length == 0 ? c.Self : c.Resolve(v);
        if (o is null) return [];
        var found = o.Components.OfType<ParticleSystem2D>().ToArray();
        if (found.Length == 0) c.WarnOnce("effect:" + o.Id, $"'{o.Name}' has no ParticleSystem2D, so VFX blocks do nothing. Add one in the Inspector and pick an effect.");
        return found;
    }

    private static BlockDefinition Do(string id, string label, string call, string description, Action<ParticleSystem2D> act) => new("vfx." + id, Vfx, BlockShape.Stack, label)
    {
        Inputs = [Target], Code = Code(call), Description = description + " Leave the name empty for this object.",
        Execute = (c, a) => { foreach (var s in Systems(c, a[0])) act(s); },
    };

    private static BlockDefinition Set(string id, string label, double start, string assign, string description, Action<ParticleSystem2D, BlockValue> act) => new("vfx." + id, Vfx, BlockShape.Stack, label)
    {
        Inputs = [Target, Num("percent", start)], Code = Code(assign), Description = description + " 100 % is how the effect was made. Other objects with the same effect don't change.",
        Execute = (c, a) => { foreach (var s in Systems(c, a[0])) act(s, a[1]); },
    };

    private static readonly BlockInput EffectName = new("effect", BlockType.Text, BlockValue.Text("Explosion"), Suggest: BlockSuggestion.Effect);
    private static readonly BlockInput Control = new("control", BlockType.Text, BlockValue.Text("Color"), Suggest: BlockSuggestion.EffectControl);

    /// <summary>What a block gives, in the form the control holds. Null for text that is no color.</summary>
    private static EffectValue? As(EffectValueType type, BlockValue v) => type switch
    {
        EffectValueType.Number => EffectValue.Of((float)Math.Clamp(v.AsNumber(), -1e7, 1e7)),
        EffectValueType.Switch => EffectValue.Of(v.AsBool()),
        _ => Color.TryParse(v.AsText(), out var c) ? EffectValue.Of(c) : null,
    };

    /// <summary>Finds a control of an effect and the value for it. Explains once what is wrong when there is none.</summary>
    private static (EffectControl Control, EffectValue Value)? Find(BlockContext c, ParticleEffect? effect, string name, BlockValue v)
    {
        if (effect is null) return null;
        if (effect.FindControl(name) is not { } control)
        {
            c.WarnOnce($"control:{effect.Id}:{name}", effect.Controls.Count == 0
                ? $"The effect '{effect.Name}' has no controls yet. Add some in the Effects workspace."
                : $"The effect '{effect.Name}' has no control named '{name}'. It has: {string.Join(", ", effect.Controls.Select(x => x.Name))}.");
            return null;
        }
        if (As(control.Type, v) is { } value) return (control, value);
        c.WarnOnce($"control-color:{effect.Id}:{name}", $"'{v.AsText()}' is not a color. Write it like #FF5050.");
        return null;
    }

    private static ParticleEffect? EffectOf(BlockContext c, ParticleSystem2D s) => s.Effect.Id is { } id ? ParticleSystem2D.FindEffect(c.Scene, id) : null;

    private static string Code(string call) => $"Find({{object}}).GetComponent<ParticleSystem2D>().{call};";
    private static float Factor(BlockValue percent) => (float)Math.Clamp(percent.AsNumber() / 100, 0, 100);

    public static IEnumerable<BlockDefinition> All()
    {
        yield return Do("play", "play effect of {object}", "Play()", "Starts the effect, or goes on after a pause.", s => s.Play());
        yield return Do("stop", "stop effect of {object}", "Stop()", "Makes no new particles. Those already there finish.", s => s.Stop());
        yield return Do("clear", "remove effect of {object} at once", "Stop(true)", "Stops and removes all its particles.", s => s.Stop(clear: true));
        yield return Do("pause", "pause effect of {object}", "Pause()", "Freezes the particles until you play the effect again.", s => s.Pause());
        yield return Do("restart", "restart effect of {object}", "Restart()", "Removes all particles and plays from the beginning.", s => s.Restart());
        yield return new("vfx.burst", Vfx, BlockShape.Stack, "burst {count} particles from {object}")
        { Inputs = [Num("count", 20), Target], Code = Code("Emit({count})"), Description = "Makes this many particles now, also when the effect is stopped. Leave the name empty for this object.",
          Execute = (c, a) => { foreach (var s in Systems(c, a[1])) s.Emit((int)Math.Clamp(a[0].AsNumber(), 0, ParticleEffect.MaxParticles)); } };
        yield return new("vfx.spawn", Vfx, BlockShape.Stack, "show effect {effect} at x {x} y {y}")
        { Inputs = [EffectName, Num("x"), Num("y")], Code = "ParticleSystem2D.Spawn(Scene, {effect}, {x}, {y});",
          Description = "Plays an effect from your project once at this place, such as an explosion. Write its name.",
          Execute = (c, a) =>
          {
              if (ParticleSystem2D.Spawn(c.Scene, a[0].AsText(), (float)a[1].AsNumber(), (float)a[2].AsNumber()) is null)
                  c.WarnOnce("spawn:" + a[0].AsText(), $"There is no effect named '{a[0].AsText()}'. Check the name in the Effects workspace.");
          } };
        yield return new("vfx.spawnWith", Vfx, BlockShape.Stack, "show effect {effect} at x {x} y {y} with {control} {value}")
        { Inputs = [EffectName, Num("x"), Num("y"), Control, new("value", BlockType.Any, BlockValue.Text("#FF5050"))],
          Code = "ParticleSystem2D.Spawn(Scene, {effect}, {x}, {y})?.SetControl({control}, {value});",
          Description = "Plays an effect once at this place, with another value for one of its controls. That way one effect can be a red and a blue slash.",
          Execute = (c, a) =>
          {
              if (ParticleSystem2D.FindEffect(c.Scene, a[0].AsText()) is not { } effect) { c.WarnOnce("spawn:" + a[0].AsText(), $"There is no effect named '{a[0].AsText()}'. Check the name in the Effects workspace."); return; }
              var values = Find(c, effect, a[3].AsText(), a[4]) is var (control, value) ? EffectValues.None.With(control.Id, value) : null;
              ParticleSystem2D.Spawn(c.Scene, effect.Id, (float)a[1].AsNumber(), (float)a[2].AsNumber(), values);
          } };
        yield return new("vfx.setControl", Vfx, BlockShape.Stack, "set {control} of effect of {object} to {value}")
        { Inputs = [Control, Target, new("value", BlockType.Any, BlockValue.Text("#FF5050"))], Code = Code("SetControl({control}, {value})"),
          Description = "Changes a control of the effect while it plays. A control holds a number, a color like #FF5050, or true and false. Other objects with the same effect don't change.",
          Execute = (c, a) => { foreach (var s in Systems(c, a[1])) if (Find(c, EffectOf(c, s), a[0].AsText(), a[2]) is var (control, value)) s.SetControl(control.Id, value); } };
        yield return new("vfx.changeControl", Vfx, BlockShape.Stack, "change {control} of effect of {object} by {amount}")
        { Inputs = [Control with { Default = BlockValue.Text("Size") }, Target, Num("amount", 0.1)], Code = Code("SetControl({control}, Find({object}).GetComponent<ParticleSystem2D>().GetControl({control}).Value.Number + {amount})"),
          Description = "Adds to a control that holds a number. It stops at the lowest and highest number of the control.",
          Execute = (c, a) =>
          {
              foreach (var s in Systems(c, a[1]))
                  if (Find(c, EffectOf(c, s), a[0].AsText(), a[2]) is var (control, _) && s.GetControl(control.Id) is { Type: EffectValueType.Number } now) s.SetControl(control.Id, now.Number + (float)a[2].AsNumber());
          } };
        yield return new("vfx.control", Vfx, BlockShape.Reporter, "{control} of effect of {object}")
        { Inputs = [Control with { Default = BlockValue.Text("Size") }, Target], ReturnType = BlockType.Any, Code = "Find({object}).GetComponent<ParticleSystem2D>().GetControl({control})",
          Description = "The value a control of the effect has now.",
          Evaluate = (c, a) => Systems(c, a[1]).Select(s => s.GetControl(a[0].AsText())).FirstOrDefault(v => v is not null) switch
          {
              { Type: EffectValueType.Number } v => BlockValue.Number(v.Number),
              { Type: EffectValueType.Color } v => BlockValue.Text(v.Color.ToHex()),
              { } v => BlockValue.Boolean(v.On),
              _ => BlockValue.EmptyText,
          } };
        yield return new("vfx.enabled", Vfx, BlockShape.Stack, "let {object} make particles {on}")
        { Inputs = [Target, new("on", BlockType.Boolean, BlockValue.Boolean(true))], Code = Code("Emitting = {on}"), Description = "Turns new particles on or off without starting over.",
          Execute = (c, a) => { foreach (var s in Systems(c, a[0])) s.Emitting = a[1].AsBool(); } };
        yield return Set("rate", "set particle rate of {object} to {percent} %", 100, "RateFactor = {percent} / 100f", "How many particles appear.", (s, v) => s.RateFactor = Factor(v));
        yield return Set("size", "set particle size of {object} to {percent} %", 100, "SizeFactor = {percent} / 100f", "How big new particles are.", (s, v) => s.SizeFactor = Factor(v));
        yield return Set("speed", "set particle speed of {object} to {percent} %", 100, "SpeedFactor = {percent} / 100f", "How fast new particles start.", (s, v) => s.SpeedFactor = Factor(v));
        yield return Set("lifetime", "set particle lifetime of {object} to {percent} %", 100, "LifetimeFactor = {percent} / 100f", "How long new particles live.", (s, v) => s.LifetimeFactor = Factor(v));
        yield return new("vfx.color", Vfx, BlockShape.Stack, "tint effect of {object} with color {color}")
        { Inputs = [Target, new("color", BlockType.Text, BlockValue.Text("#FF5050"))], Code = Code("Tint = Color.Parse({color})"), Description = "Colors all particles of this object. #FFFFFF is how the effect was made.",
          Execute = (c, a) =>
          {
              if (Color.TryParse(a[1].AsText(), out var color)) foreach (var s in Systems(c, a[0])) s.Tint = color;
              else c.WarnOnce("tint", $"'{a[1].AsText()}' is not a color. Write it like #FF5050.");
          } };
        yield return new("vfx.position", Vfx, BlockShape.Stack, "move effect of {object} to x {x} y {y}")
        { Inputs = [Target, Num("x"), Num("y")], Code = "Find({object}).GetComponent<ParticleSystem2D>().MoveTo({x}, {y});", Description = "Puts the object with the effect at this place.",
          Execute = (c, a) => { foreach (var s in Systems(c, a[0])) s.MoveTo((float)a[1].AsNumber(), (float)a[2].AsNumber()); } };
        yield return new("vfx.waitDone", Vfx, BlockShape.Stack, "wait until effect of {object} is over")
        { Inputs = [Target], Code = "yield return WaitUntil(() => !Find({object}).GetComponent<ParticleSystem2D>().IsPlaying);",
          Description = "Waits until no particle is left. An effect that loops is only over after you stop it.", Execute = (_, _) => { },
          WaitWhile = (c, a) => Systems(c, a[0]).Any(s => s.IsActive) };
        yield return new("vfx.count", Vfx, BlockShape.Reporter, "particles of {object}")
        { Inputs = [Target], ReturnType = BlockType.Number, Code = "Find({object}).GetComponent<ParticleSystem2D>().AliveCount", Description = "How many particles there are now.",
          Evaluate = (c, a) => BlockValue.Number(Systems(c, a[0]).Sum(s => s.AliveCount)) };
        yield return new("vfx.isPlaying", Vfx, BlockShape.Boolean, "effect of {object} playing?")
        { Inputs = [Target], ReturnType = BlockType.Boolean, Code = "Find({object}).GetComponent<ParticleSystem2D>().IsPlaying", Evaluate = (c, a) => BlockValue.Boolean(Systems(c, a[0]).Any(s => s.IsPlaying)) };
    }
}
