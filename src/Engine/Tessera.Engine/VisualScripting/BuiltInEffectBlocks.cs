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
        { Inputs = [new("effect", BlockType.Text, BlockValue.Text("Explosion")), Num("x"), Num("y")], Code = "ParticleSystem2D.Spawn(Scene, {effect}, {x}, {y});",
          Description = "Plays an effect from your project once at this place, such as an explosion. Write its name.",
          Execute = (c, a) =>
          {
              if (ParticleSystem2D.Spawn(c.Scene, a[0].AsText(), (float)a[1].AsNumber(), (float)a[2].AsNumber()) is null)
                  c.WarnOnce("spawn:" + a[0].AsText(), $"There is no effect named '{a[0].AsText()}'. Check the name in the Effects workspace.");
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
