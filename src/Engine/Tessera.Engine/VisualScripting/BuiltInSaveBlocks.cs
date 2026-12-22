using Tessera.Saving;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks for what the game remembers after it is closed: best scores, coins, settings, a saved run.</summary>
internal static class BuiltInSaveBlocks
{
    private static BlockInput Name(string d = "best score") => new("name", BlockType.Text, BlockValue.Text(d));
    private static readonly BlockInput List = new("list", BlockType.List, BlockValue.EmptyText, InputKind.List);
    private static readonly BlockInput Dictionary = new("dictionary", BlockType.Dictionary, BlockValue.EmptyText, InputKind.Dictionary);

    private static SaveStore Store(BlockContext c)
    {
        if (c.Game is not { } game) return new SaveStore(null);
        if (game.Get<SaveStore>() is not { } store) game.Register(store = new SaveStore(null));
        return store;
    }

    private static void Save(BlockContext c, string name, BlockValue value)
    {
        if (name.Length == 0) c.WarnOnce("save-name", "Saving needs a name.");
        else if (!Store(c).Set(name, value)) c.WarnOnce("save-full", $"The game already remembers {SaveStore.MaxValues} values. \"{name}\" is not saved.");
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("saving.save", BlockCategories.Saving, BlockShape.Stack, "save {value} as {name}")
        { Inputs = [new BlockInput("value", BlockType.Any, BlockValue.Number(100)), Name()], Code = "Save.Set({name}, {value});",
          Description = "Remembers a value after the game is closed. It is kept on the player's computer, not in the project. Objects are saved as their name.", Execute = (c, a) => Save(c, a[1].AsText(), a[0]) };
        yield return new("saving.load", BlockCategories.Saving, BlockShape.Reporter, "saved {name} or {default}")
        { Inputs = [Name(), new BlockInput("default", BlockType.Any, BlockValue.Number(0))], ReturnType = BlockType.Any, Code = "Save.Get({name}, {default})",
          Description = "The saved value with this name, or the other one when nothing is saved yet.",
          Evaluate = (c, a) => Store(c).Get(a[0].AsText()) is { } v ? v.IsContainer ? BlockValue.Text(v.AsText()) : v : a[1] };
        yield return new("saving.exists", BlockCategories.Saving, BlockShape.Boolean, "{name} saved?")
        { Inputs = [Name()], ReturnType = BlockType.Boolean, Code = "Save.Has({name})", Description = "True when something is saved with this name.", Evaluate = (c, a) => BlockValue.Boolean(Store(c).Has(a[0].AsText())) };
        yield return new("saving.forget", BlockCategories.Saving, BlockShape.Stack, "forget saved {name}")
        { Inputs = [Name()], Code = "Save.Remove({name});", Description = "Removes a saved value.", Execute = (c, a) => Store(c).Remove(a[0].AsText()) };
        yield return new("saving.saveList", BlockCategories.Saving, BlockShape.Stack, "save list {list} as {name}")
        { Inputs = [List, Name("items")], Code = "Save.Set({name}, {list});", Description = "Remembers all items of a list after the game is closed.", Execute = (c, a) => { if (a[0].AsList() is not null) Save(c, a[1].AsText(), a[0]); } };
        yield return new("saving.loadList", BlockCategories.Saving, BlockShape.Stack, "load list {list} from {name}")
        { Inputs = [List, Name("items")], Code = "{list} = Save.GetList({name});", Description = "Fills the list with the saved items. The list stays as it is when no list is saved with this name.",
          Execute = (c, a) =>
          {
              if (a[0].AsList() is not { } list || Store(c).Get(a[1].AsText())?.AsList() is not { } saved) return;
              list.Clear();
              foreach (var item in saved.Items) list.Add(item);
          } };
        yield return new("saving.saveDictionary", BlockCategories.Saving, BlockShape.Stack, "save dictionary {dictionary} as {name}")
        { Inputs = [Dictionary, Name("inventory")], Code = "Save.Set({name}, {dictionary});", Description = "Remembers everything in a dictionary after the game is closed.",
          Execute = (c, a) => { if (a[0].AsDictionary() is not null) Save(c, a[1].AsText(), a[0]); } };
        yield return new("saving.loadDictionary", BlockCategories.Saving, BlockShape.Stack, "load dictionary {dictionary} from {name}")
        { Inputs = [Dictionary, Name("inventory")], Code = "{dictionary} = Save.GetDictionary({name});", Description = "Fills the dictionary with what was saved. It stays as it is when no dictionary is saved with this name.",
          Execute = (c, a) =>
          {
              if (a[0].AsDictionary() is not { } dict || Store(c).Get(a[1].AsText())?.AsDictionary() is not { } saved) return;
              dict.Clear();
              foreach (var (key, value) in saved.Items) dict.Set(key, value);
          } };
    }
}
