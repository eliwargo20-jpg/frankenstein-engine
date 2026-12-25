using System.Numerics;
using Tessera.Core;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks that move, turn, resize and color an object bit by bit.</summary>
internal static class BuiltInTweenBlocks
{
    private const string Wait = "and wait";
    private static readonly string[] Then = [Wait, "and go on"];
    private const string Help = " \"And go on\" runs the next blocks at once, so several changes can happen together.";

    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));

    /// <summary>A block that starts a change and, if its last input says so, waits for the end.</summary>
    private static BlockDefinition Block(string id, string category, string label, TweenKind kind, BlockInput[] inputs, string description, Func<BlockContext, BlockValue[], Action<float>?> make)
    {
        int seconds = inputs.Length;
        return new(id, category, BlockShape.Stack, label + " in {seconds} seconds {easing} {then}")
        {
            Inputs = [.. inputs, Num("seconds", 1),
                new("easing", BlockType.Text, BlockValue.Text(Easing.Smoothly), InputKind.Dropdown, Easing.Names),
                new("then", BlockType.Text, BlockValue.Text(Wait), InputKind.Dropdown, Then)],
            Description = description + Help,
            Code = $"yield return Tween.{char.ToUpperInvariant(id[id.IndexOf('.') + 1])}{id[(id.IndexOf('.') + 2)..]}({string.Join(", ", inputs.Select(i => "{" + i.Name + "}"))}, {{seconds}}, {{easing}}, {{then}});",
            Execute = (c, a) =>
            {
                if (make(c, a) is { } set) c.Component.StartTween(kind, a[seconds].AsNumber(), a[seconds + 1].AsText(), c.Thread, set);
            },
            WaitWhile = (c, a) => !a[seconds + 2].AsText().Equals(Then[1], StringComparison.OrdinalIgnoreCase) && c.Component.Tweens.IsRunning(kind, c.Thread),
        };
    }

    /// <summary>Glides to a place in the world. An object inside another one glides along with it.</summary>
    private static Action<float>? Glide(BlockContext c, Vector3 to)
    {
        if (c.Transform is not { } t || !Finite(to)) return null;
        var delta = to - BuiltInBlocksExtra.Position3(c);
        if (c.Scene.Find(c.Self.ParentId) is { } parent && Matrix4x4.Invert(c.Scene.GetWorldMatrix(parent), out var inv)) delta = Vector3.TransformNormal(delta, inv);
        return Change(t.Position, t.Position + delta, p => t.Position = p);
    }

    private static Action<float>? Change(Vector3 from, Vector3 to, Action<Vector3> set) => Finite(to) ? k => set(k == 1 ? to : from + (to - from) * k) : null;
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static float F(BlockValue v) => (float)v.AsNumber();

    /// <summary>The color of the object's picture, 3D shape or text, to read and to change.</summary>
    private static (Color Now, Action<Color> Set)? Paint(BlockContext c, bool fade = false)
    {
        if (c.Sprite is { } s) return (s.Color, x => s.Color = x);
        if (c.Mesh is { } m)
        {
            if (!fade) return (m.Color, x => m.Color = x);
            c.WarnOnce("tween-fade", $"'{c.Self.Name}' is a 3D shape. Those can't be see-through, so it can't fade. Use \"hide\" or make it smaller instead.");
            return null;
        }
        if (c.Text is { } t) return (t.Color, x => t.Color = x);
        c.WarnOnce("tween-color", $"'{c.Self.Name}' has no picture or text, so it can't fade or change its color.");
        return null;
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return Block("movement.glideTo", Movement, "glide to x {x} y {y}", TweenKind.Position, [Num("x"), Num("y")], "Moves this object to a place bit by bit.",
            (c, a) => Glide(c, new Vector3(F(a[0]), F(a[1]), BuiltInBlocksExtra.Position3(c).Z)));
        yield return Block("movement.glideToObject", Movement, "glide to {object}", TweenKind.Position, [new("object", BlockType.Object, BlockValue.Text("Player"))],
            "Moves this object to where another one is now, bit by bit.",
            (c, a) =>
            {
                if (c.Resolve(a[0]) is not { Scene: { } scene } o) return null;
                var to = scene.GetWorldMatrix(o).Translation;
                return Glide(c, c.Is3D ? to : to with { Z = BuiltInBlocksExtra.Position3(c).Z });
            });
        yield return new("movement.stopChanges", Movement, BlockShape.Stack, "stop gliding and changing")
        { Code = "Tween.StopAll();", Description = "Ends every glide, turn, resize and fade of this object where it is now.", Execute = (c, _) => c.Component.StopTweens() };
        yield return new("movement.isChanging", Movement, BlockShape.Boolean, "gliding or changing?")
        { ReturnType = BlockType.Boolean, Code = "Tween.IsRunning", Description = "Yes while this object glides, turns, resizes or fades.", Evaluate = (c, _) => BlockValue.Boolean(c.Component.HasTweens) };

        yield return Block("transform.turnBy", Transform, "turn by {degrees} degrees", TweenKind.Rotation, [Num("degrees", 90)], "Turns this object bit by bit.",
            (c, a) => c.Transform is { } t ? Change(t.Rotation, t.Rotation + new Vector3(0, 0, F(a[0])), r => t.Rotation = r) : null);
        yield return Block("transform.turnTo", Transform, "turn to {degrees} degrees", TweenKind.Rotation, [Num("degrees")], "Turns this object the shorter way round until it points there.",
            (c, a) => c.Transform is { } t ? Change(t.Rotation, t.Rotation with { Z = t.Rotation.Z + MathF.IEEERemainder(F(a[0]) - t.Rotation.Z, 360) }, r => t.Rotation = r) : null);
        yield return Block("transform.scaleTo", Transform, "grow or shrink to scale {scale}", TweenKind.Scale, [Num("scale", 2)], "Changes the size of this object bit by bit. 1 is its normal size.",
            (c, a) => c.Transform is { } t ? Change(t.Scale, new Vector3(F(a[0]), F(a[0]), c.Is3D ? F(a[0]) : t.Scale.Z), s => t.Scale = s) : null);

        yield return Block("motion3d.glideTo", Motion3D, "glide to x {x} y {y} z {z}", TweenKind.Position, [Num("x"), Num("y"), Num("z")], "Moves this object to a place bit by bit.",
            (c, a) => Glide(c, new Vector3(F(a[0]), F(a[1]), F(a[2]))));
        yield return Block("motion3d.turnBy", Motion3D, "turn by x {x} y {y} z {z} degrees", TweenKind.Rotation, [Num("x"), Num("y", 90), Num("z")], "Turns this object bit by bit.",
            (c, a) => c.Transform is { } t ? Change(t.Rotation, t.Rotation + new Vector3(F(a[0]), F(a[1]), F(a[2])), r => t.Rotation = r) : null);

        yield return Block("graphics.fadeTo", Graphics2D, "fade to opacity {percent} %", TweenKind.Opacity, [Num("percent")], "Fades this object's picture or text in or out. 0 is invisible, 100 is solid.",
            (c, a) =>
            {
                if (Paint(c, fade: true) is not { } p || !double.IsFinite(a[0].AsNumber())) return null;
                float from = p.Now.A, to = (float)Math.Clamp(a[0].AsNumber() / 100, 0, 1);
                return k => { if (Paint(c, fade: true) is { } x) x.Set(x.Now with { A = Math.Clamp(from + (to - from) * k, 0, 1) }); };
            });
        yield return Block("graphics.colorTo", Graphics2D, "change color to {color}", TweenKind.Color, [new("color", BlockType.Text, BlockValue.Text("#FF0000"))],
            "Changes the color of this object's picture, 3D shape or text bit by bit. It keeps its opacity.",
            (c, a) =>
            {
                if (Paint(c) is not { } p) return null;
                if (!Color.TryParse(a[0].AsText(), out var to)) { c.WarnOnce("color:" + a[0].AsText(), $"\"{a[0].AsText()}\" is not a color; use \"#RRGGBB\"."); return null; }
                var from = p.Now;
                float Mix(float x, float y, float k) => Math.Clamp(x + (y - x) * k, 0, 1);
                return k => { if (Paint(c) is { } x) x.Set(new Color(Mix(from.R, to.R, k), Mix(from.G, to.G, k), Mix(from.B, to.B, k), x.Now.A)); };
            });
    }
}
