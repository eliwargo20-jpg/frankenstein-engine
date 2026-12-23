using Tessera.EntityComponentSystem;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks for costumes: the pictures of one drawing, chosen by name or number like in Scratch. They also work with the frames of a cut picture.</summary>
internal static class BuiltInCostumeBlocks
{
    /// <summary>The object's sprite, how many costumes it has, and their names (none for pictures without a drawing).</summary>
    private static (SpriteRenderer? Sprite, int Count, IReadOnlyList<string> Names) Costumes(BlockContext c)
    {
        if (c.Sprite is not { } s) { c.WarnOnce("costume-sprite", $"'{c.Self.Name}' has no SpriteRenderer, so costume blocks do nothing."); return (null, 0, []); }
        return (s, Math.Max(1, c.Game?.Assets?.FrameCount(s.Sprite.Id) ?? 1), c.Game?.Assets?.Get(s.Sprite.Id)?.Meta.Costumes ?? []);
    }

    private static void Show(BlockContext c, SpriteRenderer sprite, int index)
    {
        c.Self.GetComponent<Animation.SpriteAnimator>()?.Stop(); // otherwise the animation would change the costume again at once
        sprite.Frame = index;
    }

    private static void Step(BlockContext c, int by)
    {
        var (s, count, _) = Costumes(c);
        if (s is not null && count > 1) Show(c, s, ((Math.Max(0, s.Frame) + by) % count + count) % count);
    }

    private static void Switch(BlockContext c, BlockValue wanted)
    {
        var (s, count, names) = Costumes(c);
        if (s is null) return;
        var text = wanted.AsText().Trim();
        for (int i = 0; i < names.Count; i++)
            if (string.Equals(names[i], text, StringComparison.OrdinalIgnoreCase)) { Show(c, s, i); return; }
        if (double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            // Like in Scratch, counting goes on from the first costume after the last one.
            Show(c, s, (int)(((Math.Round(number) - 1) % count + count) % count));
            return;
        }
        c.WarnOnce("costume:" + text, $"'{c.Self.Name}' has no costume named '{text}'." + (names.Count > 0 ? $" It has: {string.Join(", ", names.Take(10))}." : " Its picture was not made in Draw, so use a number."));
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("costume.switch", Graphics2D, BlockShape.Stack, "switch costume to {costume}")
        { Inputs = [new("costume", BlockType.Any, BlockValue.Text("costume1"), Suggest: BlockSuggestion.Costume)], Code = "SwitchCostume({costume});",
          Description = "Shows another costume of this object's drawing. Use its name, or its number: the first one is 1. It stops this object's animation.",
          Execute = (c, a) => Switch(c, a[0]) };
        yield return new("costume.next", Graphics2D, BlockShape.Stack, "next costume")
        { Code = "NextCostume();", Description = "Shows the costume after this one. After the last one comes the first.", Execute = (c, _) => Step(c, 1) };
        yield return new("costume.previous", Graphics2D, BlockShape.Stack, "previous costume")
        { Code = "PreviousCostume();", Description = "Shows the costume before this one. Before the first one comes the last.", Execute = (c, _) => Step(c, -1) };
        yield return new("costume.current", Graphics2D, BlockShape.Reporter, "costume {what}")
        { Inputs = [new BlockInput("what", BlockType.Text, BlockValue.Text("name"), InputKind.Dropdown, ["name", "number"])], ReturnType = BlockType.Any, Code = "Costume({what})",
          Description = "The name or number of the costume this object shows. The first number is 1.",
          Evaluate = (c, a) =>
          {
              var (s, _, names) = Costumes(c);
              int at = Math.Max(0, s?.Frame ?? 0);
              return a[0].AsText() == "number" ? BlockValue.Number(s is null ? 0 : at + 1) : BlockValue.Text(at < names.Count ? names[at] : "");
          } };
    }
}
