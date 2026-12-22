using System.Numerics;
using Tessera.EntityComponentSystem;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>
/// Blocks about other objects: finding them, keeping them in variables, and reading or changing their variables. Together with
/// start values this lets one object hold the settings of many: a "Bat" with health and speed, a "Sword" with damage.
/// </summary>
internal static class BuiltInObjectBlocks
{
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Txt(string name, string d = "") => new(name, BlockType.Text, BlockValue.Text(d));
    private static BlockInput Obj(string d = "Player") => new("object", BlockType.Object, BlockValue.Text(d));
    private static readonly BlockInput Position = new("position", BlockType.Vector, BlockValue.Text("0, 0"));
    private static readonly BlockInput List = new("list", BlockType.List, BlockValue.EmptyText, InputKind.List);
    private const string Tag = "Only objects with this tag count, and only while they are switched on.";

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("objects.me", Objects, BlockShape.Reporter, "this object")
        { ReturnType = BlockType.Object, Code = "GameObject", Description = "The object this script is on. Keep it in a variable or send it with a message.", Evaluate = (c, _) => BlockValue.Object(c.Self) };
        yield return new("objects.touched", Objects, BlockShape.Reporter, "touched object")
        { ReturnType = BlockType.Object, Code = "Other", Description = "The object that started this script by a bump or touch.", Evaluate = (c, _) => BlockValue.Object(c.EventOther is { Scene: not null } o ? o : null) };
        yield return new("objects.lastCopy", Objects, BlockShape.Reporter, "last copy I made")
        { ReturnType = BlockType.Object, Code = "LastCopy", Description = "The copy or prefab this script added last. Set its variables right after making it, before it starts.",
          Evaluate = (c, _) => BlockValue.Object(c.LastCopy is { Scene: not null } o ? o : null) };
        yield return new("objects.named", Objects, BlockShape.Reporter, "object {object}")
        { Inputs = [Obj()], ReturnType = BlockType.Object, Code = "Find({object})", Description = "The object with this name, to keep in a variable or put in a list.", Evaluate = (c, a) => BlockValue.Object(c.Resolve(a[0])) };
        yield return new("objects.nearest", Objects, BlockShape.Reporter, "nearest {tag} to {position} within {distance}")
        { Inputs = [Txt("tag", "Enemy"), Position, Num("distance", 10)], ReturnType = BlockType.Object, Code = "Nearest({tag}, {position}, {distance})",
          Description = "The closest object with this tag, or nothing when none is that close. Check with \"exists?\". " + Tag,
          Evaluate = (c, a) =>
          {
              GameObject? best = null;
              float closest = Reach(a[2]);
              foreach (var (o, d) in Near(c, a[0].AsText(), BuiltInVectorBlocks.In(c, a[1]), closest))
                  if (d <= closest) (best, closest) = (o, d);
              return BlockValue.Object(best);
          } };
        yield return new("objects.findNear", Objects, BlockShape.Stack, "put every {tag} within {distance} of {position} in {list}")
        { Inputs = [Txt("tag", "Enemy"), Num("distance", 3), Position, List], Code = "{list} = Near({tag}, {position}, {distance});",
          Description = "Fills the list with all objects with this tag that are that close, e.g. everything an explosion reaches. Then use \"for each\". " + Tag,
          Execute = (c, a) =>
          {
              if (a[3].AsList() is not { } list) return;
              list.Clear();
              foreach (var (o, _) in Near(c, a[0].AsText(), BuiltInVectorBlocks.In(c, a[2]), Reach(a[1]))) list.Add(BlockValue.Object(o));
          } };
        yield return new("objects.findAll", Objects, BlockShape.Stack, "put every {tag} in {list}")
        { Inputs = [Txt("tag", "Enemy"), List], Code = "{list} = FindAll({tag});",
          Description = "Fills the list with all objects with this tag, in the order of the Hierarchy. Switched-off objects are in it too, so it also works for objects that only hold settings.",
          Execute = (c, a) =>
          {
              if (a[1].AsList() is not { } list) return;
              list.Clear();
              foreach (var o in c.Scene.FindByTag(a[0].AsText())) list.Add(BlockValue.Object(o));
          } };
        yield return new("objects.count", Objects, BlockShape.Reporter, "number of {tag} objects")
        { Inputs = [Txt("tag", "Enemy")], ReturnType = BlockType.Number, Code = "Count({tag})", Description = "How many there are. " + Tag,
          Evaluate = (c, a) =>
          {
              int n = 0;
              foreach (var o in c.Scene.FindByTag(a[0].AsText())) if (c.Scene.IsActiveInHierarchy(o)) n++;
              return BlockValue.Number(n);
          } };
        yield return new("objects.getVariable", Objects, BlockShape.Reporter, "{variable} of {object}")
        { Inputs = [Txt("variable", "health"), Obj()], ReturnType = BlockType.Any, Code = "Find({object}).Get({variable})", Description = "The value of a variable that belongs to another object. Write the variable's name.",
          Evaluate = (c, a) => Script(c, a[1], a[0].AsText()) is { } s ? Single(s.GetVariable(a[0].AsText())) : BlockValue.EmptyText };
        yield return new("objects.setVariable", Objects, BlockShape.Stack, "set {variable} of {object} to {value}")
        { Inputs = [Txt("variable", "health"), Obj(), new BlockInput("value", BlockType.Any, BlockValue.Number(0))], Code = "Find({object}).Set({variable}, {value});",
          Description = "Changes a variable that belongs to another object. Works at once, also for a copy that was just made.",
          Execute = (c, a) => Set(c, a[1], a[0].AsText(), _ => a[2]) };
        yield return new("objects.changeVariable", Objects, BlockShape.Stack, "change {variable} of {object} by {amount}")
        { Inputs = [Txt("variable", "health"), Obj(), Num("amount", -10)], Code = "Find({object}).Change({variable}, {amount});", Description = "Adds to a number that belongs to another object. Below 0 takes away.",
          Execute = (c, a) => Set(c, a[1], a[0].AsText(), old => BlockValue.Number(old.AsNumber() + a[2].AsNumber())) };
        yield return new("objects.getList", Objects, BlockShape.Stack, "copy list {variable} of {object} to {list}")
        { Inputs = [Txt("variable", "drops"), Obj(), List], Code = "{list} = Find({object}).GetList({variable});", Description = "Fills the list with the items of a list that belongs to another object.",
          Execute = (c, a) =>
          {
              if (a[2].AsList() is not { } list || Script(c, a[1], a[0].AsText()) is not { } s) return;
              var items = s.GetVariable(a[0].AsText()).AsList()?.Items.ToArray() ?? [];
              list.Clear();
              foreach (var item in items) list.Add(item);
          } };
        yield return new("objects.about", Objects, BlockShape.Reporter, "{part} of object {object}")
        { Inputs = [new BlockInput("part", BlockType.Text, BlockValue.Text("name"), InputKind.Dropdown, ["name", "tag", "rotation", "scale"]), Obj()], ReturnType = BlockType.Any, Code = "Find({object}).{part}",
          Description = "The name, tag, rotation in degrees or size of an object. Its place is \"position of\" under Vectors.",
          Evaluate = (c, a) => c.Resolve(a[1]) is not { } o ? BlockValue.EmptyText : a[0].AsText().ToLowerInvariant() switch
          {
              "tag" => BlockValue.Text(o.Tag),
              "rotation" => BlockValue.Number(Math.Round(o.Transform?.Rotation.Z ?? 0, 4)),
              "scale" => BlockValue.Number(Math.Round(o.Transform?.Scale.X ?? 1, 4)),
              _ => BlockValue.Text(o.Name),
          } };
        yield return new("objects.setTag", Objects, BlockShape.Stack, "set tag of {object} to {tag}")
        { Inputs = [Obj("Enemy"), Txt("tag", "Beaten")], Code = "Find({object}).Tag = {tag};", Description = "Gives an object another tag, so that other blocks do or don't find it any more.",
          Execute = (c, a) => { if (c.Resolve(a[0]) is { } o) o.Tag = a[1].AsText(); } };
        yield return new("objects.delete", Objects, BlockShape.Stack, "delete {object}")
        { Inputs = [Obj("Enemy")], Code = "Destroy(Find({object}));", Description = "Removes another object and everything in it from the game.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[0]) is not { } o) return;
              if (c.Scene.IsSelfOrAncestor(o.Id, c.Self.Id)) c.Thread?.Stop();
              c.Scene.Remove(o.Id);
          } };
        yield return new("objects.deleteAll", Objects, BlockShape.Stack, "delete every {tag}")
        { Inputs = [Txt("tag", "Enemy")], Code = "DestroyAll({tag});", Description = "Removes all objects with this tag. Objects that are switched off stay, because they are often there to be copied.",
          Execute = (c, a) =>
          {
              var scene = c.Scene;
              var self = c.Self;
              foreach (var o in scene.FindByTag(a[0].AsText()).Where(scene.IsActiveInHierarchy).ToList()) if (o != self) scene.Remove(o.Id);
              if (self.Scene is not null && self.Tag.Equals(a[0].AsText(), StringComparison.OrdinalIgnoreCase)) c.DestroySelf();
              else if (self.Scene is null) c.Thread?.Stop();
          } };
    }

    private static float Reach(BlockValue v) => (float)Math.Clamp(v.AsNumber(), 0, 1e9);

    private static IEnumerable<(GameObject Object, float Distance)> Near(BlockContext c, string tag, Vector3 at, float reach)
    {
        var scene = c.Scene;
        var self = c.Self;
        foreach (var o in scene.FindByTag(tag))
        {
            if (o == self) continue;
            var d = Vector3.Distance(scene.GetWorldMatrix(o).Translation, at);
            if (d <= reach && scene.IsActiveInHierarchy(o)) yield return (o, d);
        }
    }

    /// <summary>The script of an object that has this variable.</summary>
    private static VisualScript? Script(BlockContext c, BlockValue v, string variable)
    {
        if (c.Resolve(v) is not { } o) return null;
        foreach (var component in o.Components)
            if (component is VisualScript s && s.Prepare() && s.FindObjectVariable(variable) is not null) return s;
        c.WarnOnce($"variable:{variable}:{o.Tag}", $"'{o.Name}' has no variable '{variable}' of its own.");
        return null;
    }

    private static BlockValue Single(BlockValue v) => v.IsContainer ? BlockValue.Text(v.AsText()) : v;

    private static void Set(BlockContext c, BlockValue target, string variable, Func<BlockValue, BlockValue> change)
    {
        if (Script(c, target, variable) is not { } s) return;
        if (!s.SetVariable(variable, change(s.GetVariable(variable))))
            c.WarnOnce("container:" + variable, $"'{variable}' is a list or dictionary, so it can't be set to one value.");
    }
}
