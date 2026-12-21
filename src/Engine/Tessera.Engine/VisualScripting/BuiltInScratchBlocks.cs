using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks known from Scratch: think bubbles, questions, "touching color", graphic effects, and showing variables on the screen.</summary>
internal static class BuiltInScratchBlocks
{
    private static BlockInput Any(string name, string d) => new(name, BlockType.Any, BlockValue.Text(d));
    private static BlockInput Num(string name, double d) => new(name, BlockType.Number, BlockValue.Number(d));
    private static readonly BlockInput Effect = new("effect", BlockType.Text, BlockValue.Text("color"), InputKind.Dropdown, SpriteEffects.Names);

    private static SpriteRenderer? Sprite(BlockContext c)
    {
        if (c.Sprite is null) c.WarnOnce("effect-sprite", $"'{c.Self.Name}' has no SpriteRenderer, so color and effect blocks do nothing.");
        return c.Sprite;
    }

    private static bool TouchesColor(BlockContext c, string text)
    {
        if (!Color.TryParse(text, out var color))
        {
            c.WarnOnce("color:" + text, $"\"{text}\" is not a color; use \"#RRGGBB\".");
            return false;
        }
        return Sprite(c) is not null && c.Game is { } game && ColorTouch.For(game).IsTouching(game, c.Scene, c.Self, color);
    }

    public static IEnumerable<BlockDefinition> All()
    {
        // ---- thinking and asking
        yield return new("text.think", Text, BlockShape.Stack, "think {text}")
        { Inputs = [Any("text", "Hmm…")], Code = "Think({text});", Description = "Shows a thought bubble above this object until it says or thinks something else. Empty text removes the bubble.",
          Execute = (c, a) => c.Component.Think(a[0].AsText()) };
        yield return new("text.thinkFor", Text, BlockShape.Stack, "think {text} for {seconds} seconds")
        { Inputs = [Any("text", "Hmm…"), Num("seconds", 2)], WaitInput = "seconds", Code = "yield return ThinkFor({text}, {seconds});",
          Description = "Shows a thought bubble and waits until it is gone.", Execute = (c, a) => c.Component.Think(a[0].AsText(), a[1].AsNumber()) };
        yield return new("input.ask", BlockCategories.Input, BlockShape.Stack, "ask {question} and wait")
        { Inputs = [Any("question", "What's your name?")], Code = "yield return Ask({question});",
          Description = "Shows a question with a box to type in, and waits until the player presses Enter. The \"answer\" block then holds what was typed.",
          Execute = (c, a) => { if (c is { Game: { } game, Thread: { } thread }) AskPrompt.For(game).Ask(c.Component, thread, a[0].AsText()); },
          WaitWhile = (c, _) => c.Game is { } game && AskPrompt.For(game).IsWaiting(c.Thread) };
        yield return new("input.answer", BlockCategories.Input, BlockShape.Reporter, "answer")
        { ReturnType = BlockType.Any, Code = "Answer", Description = "What the player typed for the last \"ask\" of any script.",
          Evaluate = (c, _) => BlockValue.Text(c.Game is { } game ? AskPrompt.For(game).Answer : "") };

        // ---- colors and effects
        yield return new("graphics.isTouchingColor", Graphics2D, BlockShape.Boolean, "touching color {color}?")
        { Inputs = [new BlockInput("color", BlockType.Text, BlockValue.Text("#FF0000"))], ReturnType = BlockType.Boolean, Code = "IsTouchingColor({color})",
          Description = "True when this object's picture is over something of this color: another sprite, a tilemap or the background. Write the color as \"#RRGGBB\".",
          Evaluate = (c, a) => BlockValue.Boolean(TouchesColor(c, a[0].AsText())) };
        yield return new("graphics.changeEffect", Graphics2D, BlockShape.Stack, "change {effect} effect by {amount}")
        { Inputs = [Effect, Num("amount", 25)], Code = "Sprite.Effects = Sprite.Effects.With({effect}, Sprite.Effects.Get({effect}) + {amount});",
          Description = "color turns the colors (200 is a full turn), brightness goes from -100 to 100, ghost makes see-through (100 is invisible).",
          Execute = (c, a) => { if (Sprite(c) is { } s) s.Effects = s.Effects.With(a[0].AsText(), s.Effects.Get(a[0].AsText()) + a[1].AsNumber()); } };
        yield return new("graphics.setEffect", Graphics2D, BlockShape.Stack, "set {effect} effect to {amount}")
        { Inputs = [Effect, Num("amount", 0)], Code = "Sprite.Effects = Sprite.Effects.With({effect}, {amount});",
          Description = "0 turns the effect off. Fisheye, whirl, pixelate and mosaic need a sprite with a picture.",
          Execute = (c, a) => { if (Sprite(c) is { } s) s.Effects = s.Effects.With(a[0].AsText(), a[1].AsNumber()); } };
        yield return new("graphics.clearEffects", Graphics2D, BlockShape.Stack, "clear graphic effects")
        { Code = "Sprite.Effects = SpriteEffects.None;", Description = "Turns all graphic effects of this object off.",
          Execute = (c, _) => { if (Sprite(c) is { } s) s.Effects = SpriteEffects.None; } };

        // ---- variables on the screen
        foreach (var (prefix, category, what, input) in new[]
                 {
                     ("variables", Variables, "variable", new BlockInput("variable", BlockType.Any, BlockValue.EmptyText, InputKind.Variable)),
                     ("lists", Lists, "list", new BlockInput("list", BlockType.List, BlockValue.EmptyText, InputKind.List)),
                     ("dictionaries", Dictionaries, "dictionary", new BlockInput("dictionary", BlockType.Dictionary, BlockValue.EmptyText, InputKind.Dictionary)),
                 })
        {
            var slot = "{" + input.Name + "}";
            yield return new(prefix + ".show", category, BlockShape.Stack, $"show {what} {slot}")
            { Control = BlockControl.ShowVariable, Inputs = [input], Code = $"ShowOnScreen({slot});", Description = $"Shows the {what} in a box on the screen while the game runs." };
            yield return new(prefix + ".hide", category, BlockShape.Stack, $"hide {what} {slot}")
            { Control = BlockControl.HideVariable, Inputs = [input], Code = $"HideFromScreen({slot});", Description = $"Takes the {what}'s box off the screen." };
        }
    }
}
