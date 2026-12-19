using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks that show text: speech bubbles, and the text of objects with a TextRenderer.</summary>
internal static class BuiltInTextBlocks
{
    private static BlockInput Any(string name, string d) => new(name, BlockType.Any, BlockValue.Text(d));
    private static BlockInput Num(string name, double d) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Obj(string d) => new("object", BlockType.Object, BlockValue.Text(d));

    private static TextRenderer? Find(BlockContext c, GameObject? o)
    {
        var t = o?.GetComponent<TextRenderer>();
        if (o is not null && t is null) c.WarnOnce("text:" + o.Id, $"'{o.Name}' has no TextRenderer, so its text can't be used. Add a TextRenderer, or use \"say\".");
        return t;
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("text.say", Text, BlockShape.Stack, "say {text}")
        { Inputs = [Any("text", "Hello!")], Code = "Say({text});", Description = "Shows a speech bubble above this object until it says something else. Empty text removes the bubble.",
          Execute = (c, a) => c.Component.Say(a[0].AsText()) };
        yield return new("text.sayFor", Text, BlockShape.Stack, "say {text} for {seconds} seconds")
        { Inputs = [Any("text", "Hello!"), Num("seconds", 2)], WaitInput = "seconds", Code = "yield return SayFor({text}, {seconds});",
          Description = "Shows a speech bubble and waits until it is gone.", Execute = (c, a) => c.Component.Say(a[0].AsText(), a[1].AsNumber()) };
        yield return new("text.set", Text, BlockShape.Stack, "set my text to {text}")
        { Inputs = [Any("text", "Hello!")], Code = "Text.Text = {text};", Description = "Changes the text of this object's TextRenderer.",
          Execute = (c, a) => { if (Find(c, c.Self) is { } t) t.Text = a[0].AsText(); } };
        yield return new("text.setOf", Text, BlockShape.Stack, "set text of {object} to {text}")
        { Inputs = [Obj("Text"), Any("text", "Hello!")], Code = "Find({object}).Text = {text};", Description = "Changes the text of another object that has a TextRenderer.",
          Execute = (c, a) => { if (Find(c, c.Resolve(a[0])) is { } t) t.Text = a[1].AsText(); } };
        yield return new("text.setSize", Text, BlockShape.Stack, "set my text size to {size}")
        { Inputs = [Num("size", 0.5)], Code = "Text.Size = {size};", Description = "Letter size of this object's TextRenderer.",
          Execute = (c, a) => { if (Find(c, c.Self) is { } t) t.Size = (float)Math.Clamp(a[0].AsNumber(), 0.01, 1000); } };
        yield return new("text.setColor", Text, BlockShape.Stack, "set my text color to {color}")
        { Inputs = [new BlockInput("color", BlockType.Text, BlockValue.Text("#FFFFFF"))], Code = "Text.Color = Color.Parse({color});", Description = "\"#RRGGBB\" or \"#RRGGBBAA\".",
          Execute = (c, a) =>
          {
              if (Find(c, c.Self) is not { } t) return;
              if (Color.TryParse(a[0].AsText(), out var color)) t.Color = color;
              else c.WarnOnce("color:" + a[0].AsText(), $"\"{a[0].AsText()}\" is not a color; use \"#RRGGBB\".");
          } };
        yield return new("text.get", Text, BlockShape.Reporter, "text of {object}")
        { Inputs = [Obj("Text")], ReturnType = BlockType.Text, Code = "Find({object}).Text", Description = "The text an object shows, with its variables filled in.",
          Evaluate = (c, a) => BlockValue.Text(Find(c, c.Resolve(a[0]))?.DisplayText ?? "") };
    }
}
