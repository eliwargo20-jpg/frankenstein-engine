using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Navigation;
using Tessera.SceneManagement;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks for characters that find their own way, in 3D and in 2D games seen from above.</summary>
internal static class BuiltInWalkBlocks
{
    private const string GoOn = "and go on";
    private const string Around = " It goes around walls and other solid things, and in 3D over ramps and small steps.";

    private static BlockInput Num(string name, double d) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Place(string d = "0, 0, 0") => new("place", BlockType.Vector, BlockValue.Text(d));
    private static readonly BlockInput Who = new("object", BlockType.Object, BlockValue.Text("Player"));

    /// <summary>What walks for this object. It is added when the object has none, so the blocks work right away.</summary>
    private static PathWalker Walker(BlockContext c)
    {
        if (c.Self.GetComponent<PathWalker>() is { } walker) return walker;
        if (c.Game is { } game) WalkMaps.For(game).LookAgain();
        walker = c.Self.AddComponent(new PathWalker());
        c.Component.WalkerAdded();
        return walker;
    }

    /// <summary>A place from a block. An object stands for the place where its feet are.</summary>
    private static Vector3 In(BlockContext c, BlockValue v) =>
        v.AsObject() is { Scene: { } s } o ? PathWalker.FeetOf(s, o) : BuiltInVectorBlocks.In(c, v);

    private static WalkWay Way(BlockContext c, BlockValue to) => c.Game is { } game ? PathWalker.WayTo(c.Self, game, In(c, to)) : WalkWay.None;

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("walking.whenArrived", Movement, BlockShape.Hat, "when I arrive")
        { Event = HatEvent.WalkArrived, Code = "void OnArrived()", Description = "Runs when \"walk to\" has brought this object to the place, or when \"follow\" has caught up with the other object." };
        yield return new("walking.whenNoWay", Movement, BlockShape.Hat, "when I find no way")
        { Event = HatEvent.WalkNoWay, Code = "void OnNoWay()", Description = "Runs when \"walk to\" or \"follow\" can't get there, for example because a door is closed. The object still goes as near as it can." };
        yield return new("walking.walkTo", Movement, BlockShape.Stack, "walk to {place} with speed {speed} {then}")
        { Inputs = [Place(), Num("speed", 3), new("then", BlockType.Text, BlockValue.Text("and wait"), InputKind.Dropdown, ["and wait", GoOn])],
          Code = "yield return PathWalker.WalkTo({place}, {speed}, {then});",
          Description = "Finds the way to a place and walks there." + Around + " Use the position of an object to walk to where it is now. \"And go on\" runs the next blocks at once.",
          Execute = (c, a) => Walker(c).WalkTo(In(c, a[0]), (float)a[1].AsNumber()),
          WaitWhile = (c, a) => !a[2].AsText().Equals(GoOn, StringComparison.OrdinalIgnoreCase) && c.Self.GetComponent<PathWalker>() is { IsWalking: true } };
        yield return new("walking.follow", Movement, BlockShape.Stack, "follow {object} with speed {speed} until {distance} away")
        { Inputs = [Who, Num("speed", 3), Num("distance", 0)], Code = "PathWalker.Follow(Find({object}), {distance}, {speed});",
          Description = "Keeps walking after another object until \"stop walking\"." + Around + " It waits when it is as near as the distance. With 0 it runs into the other one, so \"when hit by\" works.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[0]) is not { } o) return;
              if (o == c.Self) { c.WarnOnce("follow itself", $"'{c.Self.Name}' can't follow itself."); return; }
              Walker(c).Follow(o, (float)a[2].AsNumber(), (float)a[1].AsNumber());
          } };
        yield return new("walking.stop", Movement, BlockShape.Stack, "stop walking")
        { Code = "PathWalker.Stop();", Description = "Ends \"walk to\" and \"follow\". The object stands still.", Execute = (c, _) => c.Self.GetComponent<PathWalker>()?.Stop() };
        yield return new("walking.isWalking", Movement, BlockShape.Boolean, "walking?")
        { ReturnType = BlockType.Boolean, Code = "PathWalker.IsWalking", Description = "Yes while \"walk to\" or \"follow\" is on its way. No when it has arrived.",
          Evaluate = (c, _) => BlockValue.Boolean(c.Self.GetComponent<PathWalker>() is { IsWalking: true }) };
        yield return new("walking.canReach", Movement, BlockShape.Boolean, "can I walk to {place} ?")
        { Inputs = [Place()], ReturnType = BlockType.Boolean, Code = "PathWalker.CanReach({place})", Description = "Yes when there is a way from here to a place." + Around,
          Evaluate = (c, a) => BlockValue.Boolean(Way(c, a[0]).Reaches) };
        yield return new("walking.wayLength", Movement, BlockShape.Reporter, "length of my way to {place}")
        { Inputs = [Place()], ReturnType = BlockType.Number, Code = "PathWalker.WayLength({place})", Description = "How far this object has to walk to get to a place, around everything solid. -1 when there is no way.",
          Evaluate = (c, a) => Way(c, a[0]) is { Reaches: true } way ? BlockValue.Number(Math.Round(way.Length, 2)) : BlockValue.Number(-1) };
    }
}
