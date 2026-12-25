using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks that read and change list variables. The compiler passes the list itself as the {list} argument.</summary>
internal static class BuiltInListBlocks
{
    private static readonly BlockInput List = new("list", BlockType.List, BlockValue.EmptyText, InputKind.List);
    private static BlockInput Item(string d = "thing") => new("item", BlockType.Any, BlockValue.Text(d));
    private static readonly BlockInput Index = new("index", BlockType.Number, BlockValue.Number(1));

    private static void Full(BlockContext c) =>
        c.WarnOnce("list-full", $"A list already has {BlockList.MaxItems} items; nothing more is added.");

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("lists.forEach", Lists, BlockShape.CBlock, "for each {variable} in {list}")
        { Control = BlockControl.ForEach, Branches = ["body"],
          Inputs = [new BlockInput("variable", BlockType.Any, BlockValue.EmptyText, InputKind.Variable), List],
          Description = "Runs the inner blocks once for every item, with the variable set to that item. The game draws a frame after every item, unless the blocks only calculate. Changing the list inside the loop doesn't change which items it visits." };
        yield return new("lists.add", Lists, BlockShape.Stack, "add {item} to {list}")
        { Inputs = [Item(), List], Code = "{list}.Add({item});", Description = "Adds an item at the end of the list.",
          Execute = (c, a) => { if (a[1].AsList() is { } l && !l.Add(a[0])) Full(c); } };
        yield return new("lists.insert", Lists, BlockShape.Stack, "insert {item} at {index} of {list}")
        { Inputs = [Item(), Index, List], Code = "{list}.Insert({index} - 1, {item});", Description = "Puts an item before the item with this number. Numbers start at 1.",
          Execute = (c, a) => { if (a[2].AsList() is { } l && !l.Insert(a[1].AsNumber(), a[0])) Full(c); } };
        yield return new("lists.replace", Lists, BlockShape.Stack, "replace item {index} of {list} with {item}")
        { Inputs = [Index, List, Item()], Code = "{list}[{index} - 1] = {item};", Description = "Changes one item. Does nothing when there is no item with this number.",
          Execute = (_, a) => a[1].AsList()?.Replace(a[0].AsNumber(), a[2]) };
        yield return new("lists.delete", Lists, BlockShape.Stack, "delete item {index} of {list}")
        { Inputs = [Index, List], Code = "{list}.RemoveAt({index} - 1);", Description = "Removes one item; the items after it move up.",
          Execute = (_, a) => a[1].AsList()?.Delete(a[0].AsNumber()) };
        yield return new("lists.clear", Lists, BlockShape.Stack, "delete all of {list}")
        { Inputs = [List], Code = "{list}.Clear();", Description = "Empties the list.", Execute = (_, a) => a[0].AsList()?.Clear() };
        yield return new("lists.item", Lists, BlockShape.Reporter, "item {index} of {list}")
        { Inputs = [Index, List], ReturnType = BlockType.Any, Code = "{list}[{index} - 1]", Description = "The item with this number (the first is 1). Empty when there is none.",
          Evaluate = (_, a) => a[1].AsList()?.Get(a[0].AsNumber()) ?? BlockValue.EmptyText };
        yield return new("lists.random", Lists, BlockShape.Reporter, "random item of {list}")
        { Inputs = [List], ReturnType = BlockType.Any, Code = "RandomItem({list})", Description = "Any item of the list. Empty when the list is empty.",
          Evaluate = (c, a) => a[0].AsList() is { Count: > 0 } l ? l.Get(c.RandomBetween(1, l.Count)) : BlockValue.EmptyText };
        yield return new("lists.numberOf", Lists, BlockShape.Reporter, "item number of {item} in {list}")
        { Inputs = [Item(), List], ReturnType = BlockType.Number, Code = "{list}.IndexOf({item}) + 1", Description = "Position of the first equal item, or 0 when it is not in the list.",
          Evaluate = (_, a) => BlockValue.Number(a[1].AsList()?.NumberOf(a[0]) ?? 0) };
        yield return new("lists.length", Lists, BlockShape.Reporter, "length of {list}")
        { Inputs = [List], ReturnType = BlockType.Number, Code = "{list}.Count", Description = "How many items the list has.",
          Evaluate = (_, a) => BlockValue.Number(a[0].AsList()?.Count ?? 0) };
        yield return new("lists.contains", Lists, BlockShape.Boolean, "{list} contains {item} ?")
        { Inputs = [List, Item()], ReturnType = BlockType.Boolean, Code = "{list}.Contains({item})",
          Evaluate = (_, a) => BlockValue.Boolean(a[0].AsList()?.NumberOf(a[1]) > 0) };
        yield return new("lists.split", Lists, BlockShape.Stack, "put the parts of {text} between {separator} in {list}")
        { Inputs = [new BlockInput("text", BlockType.Text, BlockValue.Text("red, green, blue")), new BlockInput("separator", BlockType.Text, BlockValue.Text(",")), List],
          Code = "{list} = Split({text}, {separator});", Description = "Cuts a text into pieces and fills the list with them. Spaces around the pieces are left out. An empty text gives an empty list.",
          Execute = (_, a) =>
          {
              if (a[2].AsList() is not { } l) return;
              l.Clear();
              if (a[0].AsText() is not { Length: > 0 } text) return;
              foreach (var part in text.Split(a[1].AsText() is { Length: > 0 } s ? s : ",", StringSplitOptions.TrimEntries)) l.Add(BlockValue.Text(part));
          } };
        yield return new("lists.join", Lists, BlockShape.Reporter, "join {list} with {separator}")
        { Inputs = [List, new BlockInput("separator", BlockType.Text, BlockValue.Text(", "))], ReturnType = BlockType.Text, Code = "string.Join({separator}, {list})",
          Description = "All items as one text.", Evaluate = (_, a) => BlockValue.Text(a[0].AsList()?.Join(a[1].AsText()) ?? "") };
    }
}
