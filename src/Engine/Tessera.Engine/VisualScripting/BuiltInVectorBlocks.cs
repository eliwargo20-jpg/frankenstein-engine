using System.Numerics;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>
/// Vector blocks: an x, y, z value used for positions, directions and speeds. A 2D game leaves z at 0.
/// Where a vector is wanted, text such as "3, 4" and an object (its position) work too.
/// </summary>
internal static class BuiltInVectorBlocks
{
    private static BlockInput Vec(string name, string d = "0, 0") => new(name, BlockType.Vector, BlockValue.Text(d));
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Obj(string name, string d = "") => new(name, BlockType.Object, BlockValue.Text(d));
    private static BlockValue V(Vector3 v) => BlockValue.Vector(v);
    private static BlockValue N(double d) => BlockValue.Number(d);

    /// <summary>A vector input: an object gives its position in the world, everything else converts.</summary>
    internal static Vector3 In(BlockContext c, BlockValue v)
    {
        if (v.AsObject() is { Scene: { } s } o) return s.GetWorldMatrix(o).Translation;
        return v.AsVector();
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("vectors.make", Vectors, BlockShape.Reporter, "vector x {x} y {y} z {z}")
        { Inputs = [Num("x"), Num("y"), Num("z")], ReturnType = BlockType.Vector, Code = "new Vector3({x}, {y}, {z})",
          Description = "Makes a vector from three numbers. Leave z at 0 in a 2D game.",
          Evaluate = (_, a) => BlockValue.Vector(a[0].AsNumber(), a[1].AsNumber(), a[2].AsNumber()) };
        yield return new("vectors.part", Vectors, BlockShape.Reporter, "{part} of {vector}")
        { Inputs = [new BlockInput("part", BlockType.Text, BlockValue.Text("x"), InputKind.Dropdown, ["x", "y", "z"]), Vec("vector")], ReturnType = BlockType.Number,
          Code = "{vector}.{part}", Description = "One number of a vector: x (left/right), y (up/down) or z (depth).",
          Evaluate = (c, a) => In(c, a[1]) is var v ? N(a[0].AsText().ToLowerInvariant() switch { "y" => v.Y, "z" => v.Z, _ => v.X }) : N(0) };
        yield return new("vectors.add", Vectors, BlockShape.Reporter, "{a} + {b}")
        { Inputs = [Vec("a"), Vec("b")], ReturnType = BlockType.Vector, Code = "{a} + {b}", Description = "Adds two vectors, e.g. a position and an offset.",
          Evaluate = (c, a) => V(In(c, a[0]) + In(c, a[1])) };
        yield return new("vectors.subtract", Vectors, BlockShape.Reporter, "{a} - {b}")
        { Inputs = [Vec("a"), Vec("b")], ReturnType = BlockType.Vector, Code = "{a} - {b}", Description = "The arrow from b to a: \"target - my position\" points at the target.",
          Evaluate = (c, a) => V(In(c, a[0]) - In(c, a[1])) };
        yield return new("vectors.scale", Vectors, BlockShape.Reporter, "{vector} times {amount}")
        { Inputs = [Vec("vector", "1, 0"), Num("amount", 2)], ReturnType = BlockType.Vector, Code = "{vector} * {amount}",
          Description = "Makes a vector longer or shorter (a negative number turns it around).",
          Evaluate = (c, a) => V(In(c, a[0]) * (float)a[1].AsNumber()) };
        yield return new("vectors.length", Vectors, BlockShape.Reporter, "length of {vector}")
        { Inputs = [Vec("vector", "3, 4")], ReturnType = BlockType.Number, Code = "{vector}.Length()", Description = "How long the vector is.",
          Evaluate = (c, a) => N(In(c, a[0]).Length()) };
        yield return new("vectors.normalize", Vectors, BlockShape.Reporter, "direction of {vector}")
        { Inputs = [Vec("vector", "3, 4")], ReturnType = BlockType.Vector, Code = "Vector3.Normalize({vector})",
          Description = "The same direction with length 1, so it can be multiplied by a speed. (0, 0) stays (0, 0).",
          Evaluate = (c, a) => In(c, a[0]) is var v && v.LengthSquared() > 1e-12f ? V(Vector3.Normalize(v)) : V(Vector3.Zero) };
        yield return new("vectors.distance", Vectors, BlockShape.Reporter, "distance from {a} to {b}")
        { Inputs = [Vec("a"), Vec("b", "3, 4")], ReturnType = BlockType.Number, Code = "Vector3.Distance({a}, {b})", Description = "How far apart two points are.",
          Evaluate = (c, a) => N(Vector3.Distance(In(c, a[0]), In(c, a[1]))) };
        yield return new("vectors.angle", Vectors, BlockShape.Reporter, "angle of {vector}")
        { Inputs = [Vec("vector", "0, 1")], ReturnType = BlockType.Number, Code = "Angle({vector})",
          Description = "The 2D direction in degrees: 0 is right, 90 is up, 180 is left, -90 is down.",
          Evaluate = (c, a) => In(c, a[0]) is var v ? N(Math.Atan2(v.Y, v.X) * 180 / Math.PI) : N(0) };
        yield return new("vectors.fromAngle", Vectors, BlockShape.Reporter, "direction at {degrees} degrees")
        { Inputs = [Num("degrees", 90)], ReturnType = BlockType.Vector, Code = "FromAngle({degrees})",
          Description = "A 2D vector of length 1 pointing at an angle: 0 is right, 90 is up.",
          Evaluate = (_, a) => a[0].AsNumber() * Math.PI / 180 is var r ? BlockValue.Vector(Math.Round(Math.Cos(r), 9), Math.Round(Math.Sin(r), 9)) : BlockValue.Nothing };
        yield return new("vectors.positionOf", Vectors, BlockShape.Reporter, "position of {object}")
        { Inputs = [Obj("object", "Player")], ReturnType = BlockType.Vector, Code = "Find({object}).Position",
          Description = "Where an object is in the world. (0, 0) when there is no such object.",
          Evaluate = (c, a) => c.Resolve(a[0]) is { Scene: { } s } o ? V(s.GetWorldMatrix(o).Translation) : V(Vector3.Zero) };
        yield return new("vectors.myPosition", Vectors, BlockShape.Reporter, "my position")
        { ReturnType = BlockType.Vector, Code = "Position", Description = "Where this object is in the world.",
          Evaluate = (c, _) => V(BuiltInBlocksExtra.Position3(c)) };
        yield return new("vectors.goTo", Vectors, BlockShape.Stack, "go to {position}")
        { Inputs = [Vec("position")], Code = "Position = {position};",
          Description = "Moves this object to a position. In a 2D scene z is left as it is.",
          Execute = (c, a) =>
          {
              var to = In(c, a[0]);
              if (c.Self.Scene?.Dimension == SceneManagement.SceneDimension.ThreeD) BuiltInBlocksExtra.MoveBy3(c, to - BuiltInBlocksExtra.Position3(c));
              else c.SetPosition(to.X, to.Y);
          } };
        yield return new("vectors.moveBy", Vectors, BlockShape.Stack, "move by {offset}")
        { Inputs = [Vec("offset", "1, 0")], Code = "Position += {offset};", Description = "Moves this object by an offset.",
          Execute = (c, a) =>
          {
              var by = In(c, a[0]);
              if (c.Self.Scene?.Dimension == SceneManagement.SceneDimension.ThreeD) BuiltInBlocksExtra.MoveBy3(c, by);
              else c.MoveBy(by.X, by.Y);
          } };
    }
}
