using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>
/// Blocks that read and change dictionary variables: values found by a name (key), such as how many of each item a
/// player carries. The compiler passes the dictionary itself as the {dictionary} argument.
/// </summary>
internal static class BuiltInDictionaryBlocks
{
    private static readonly BlockInput Dict = new("dictionary", BlockType.Dictionary, BlockValue.EmptyText, InputKind.Dictionary);
    private static BlockInput Key(string d = "coins") => new("key", BlockType.Text, BlockValue.Text(d));

    private static void Full(BlockContext c) =>
        c.WarnOnce("dictionary-full", $"A dictionary already has {BlockDictionary.MaxItems} keys; no more are added.");

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("dictionaries.set", Dictionaries, BlockShape.Stack, "set {key} to {value} in {dictionary}")
        { Inputs = [Key(), new BlockInput("value", BlockType.Any, BlockValue.Number(0)), Dict], Code = "{dictionary}[{key}] = {value};",
          Description = "Stores a value under a key. The key is added when it is new.",
          Execute = (c, a) => { if (a[2].AsDictionary() is { } d && !d.Set(a[0].AsText(), a[1])) Full(c); } };
        yield return new("dictionaries.change", Dictionaries, BlockShape.Stack, "change {key} by {amount} in {dictionary}")
        { Inputs = [Key(), new BlockInput("amount", BlockType.Number, BlockValue.Number(1)), Dict], Code = "{dictionary}[{key}] += {amount};",
          Description = "Adds to the number stored under a key. A missing key counts as 0.",
          Execute = (c, a) => { if (a[2].AsDictionary() is { } d && !d.Set(a[0].AsText(), BlockValue.Number(d.Get(a[0].AsText()).AsNumber() + a[1].AsNumber()))) Full(c); } };
        yield return new("dictionaries.get", Dictionaries, BlockShape.Reporter, "{key} in {dictionary}")
        { Inputs = [Key(), Dict], ReturnType = BlockType.Any, Code = "{dictionary}[{key}]", Description = "The value stored under a key. Empty when the key isn't there.",
          Evaluate = (_, a) => a[1].AsDictionary()?.Get(a[0].AsText()) ?? BlockValue.EmptyText };
        yield return new("dictionaries.has", Dictionaries, BlockShape.Boolean, "{dictionary} has {key} ?")
        { Inputs = [Dict, Key()], ReturnType = BlockType.Boolean, Code = "{dictionary}.ContainsKey({key})", Description = "True when the key is in the dictionary.",
          Evaluate = (_, a) => BlockValue.Boolean(a[0].AsDictionary()?.Has(a[1].AsText()) == true) };
        yield return new("dictionaries.remove", Dictionaries, BlockShape.Stack, "remove {key} from {dictionary}")
        { Inputs = [Key(), Dict], Code = "{dictionary}.Remove({key});", Description = "Removes a key and its value. Does nothing when the key isn't there.",
          Execute = (_, a) => a[1].AsDictionary()?.Remove(a[0].AsText()) };
        yield return new("dictionaries.clear", Dictionaries, BlockShape.Stack, "delete all of {dictionary}")
        { Inputs = [Dict], Code = "{dictionary}.Clear();", Description = "Empties the dictionary.", Execute = (_, a) => a[0].AsDictionary()?.Clear() };
        yield return new("dictionaries.size", Dictionaries, BlockShape.Reporter, "number of keys in {dictionary}")
        { Inputs = [Dict], ReturnType = BlockType.Number, Code = "{dictionary}.Count", Description = "How many keys the dictionary has.",
          Evaluate = (_, a) => BlockValue.Number(a[0].AsDictionary()?.Count ?? 0) };
        yield return new("dictionaries.keys", Dictionaries, BlockShape.Stack, "put the keys of {dictionary} in {list}")
        { Inputs = [Dict, new BlockInput("list", BlockType.List, BlockValue.EmptyText, InputKind.List)], Code = "{list} = {dictionary}.Keys.ToList();",
          Description = "Replaces everything in a list with the dictionary's keys, in the order they were added. Use \"for each\" on the list to visit every key.",
          Execute = (c, a) =>
          {
              if (a[0].AsDictionary() is not { } d || a[1].AsList() is not { } l) return;
              l.Clear();
              foreach (var k in d.Keys) if (!l.Add(BlockValue.Text(k))) { c.WarnOnce("list-full", $"A list already has {BlockList.MaxItems} items; nothing more is added."); break; }
          } };
    }
}
