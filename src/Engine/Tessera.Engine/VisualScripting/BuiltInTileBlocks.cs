using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Tilemaps;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks for tilemaps: reading and changing tiles, e.g. to build a level while the game runs, and finding a way around walls.</summary>
internal static class BuiltInTileBlocks
{
    private static BlockInput Num(string name, double d = 1) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Vec(string name, string d = "0, 0") => new(name, BlockType.Vector, BlockValue.Text(d));
    private static readonly BlockInput Map = new("map", BlockType.Object, BlockValue.Text("Tilemap"));
    private const string Numbers = " Tiles have the numbers of the tile palette, and -1 is no tile. Columns and rows start with 1 at the top left.";

    private static Tilemap? Find(BlockContext c, BlockValue v)
    {
        if (c.Resolve(v) is not { } o) return null;
        if (o.GetComponent<Tilemap>() is { } map) return map;
        c.WarnOnce("tilemap:" + o.Id, $"'{o.Name}' has no Tilemap, so this block does nothing.");
        return null;
    }

    private static int Cell(BlockValue v) => (int)Math.Clamp(Math.Round(v.AsNumber()), -1e6, 1e6) - 1;
    private static int Tile(BlockValue v) => (int)Math.Clamp(Math.Round(v.AsNumber()), -1, 1e6);
    private static Vector2 At(BlockContext c, BlockValue v) => BuiltInVectorBlocks.In(c, v) is var p ? new(p.X, p.Y) : default;

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("tiles.set", Tiles, BlockShape.Stack, "set tile at column {column} row {row} of {map} to {tile}")
        { Inputs = [Num("column"), Num("row"), Map, Num("tile", 0)], Code = "Find({map}).SetTile({column} - 1, {row} - 1, {tile});", Description = "Changes one tile. The map grows when the place is outside of it." + Numbers,
          Execute = (c, a) => { if (Find(c, a[2]) is { } m && Cell(a[0]) is >= 0 and var column && Cell(a[1]) is >= 0 and var row) m.SetTile(column, row, Tile(a[3])); } };
        yield return new("tiles.get", Tiles, BlockShape.Reporter, "tile at column {column} row {row} of {map}")
        { Inputs = [Num("column"), Num("row"), Map], ReturnType = BlockType.Number, Code = "Find({map}).GetTile({column} - 1, {row} - 1)", Description = "The number of the tile there." + Numbers,
          Evaluate = (c, a) => BlockValue.Number(Find(c, a[2])?.GetTile(Cell(a[0]), Cell(a[1])) ?? -1) };
        yield return new("tiles.fill", Tiles, BlockShape.Stack, "make {map} {columns} by {rows} tiles of {tile}")
        { Inputs = [Map, Num("columns", 20), Num("rows", 10), Num("tile", -1)], Code = "Find({map}).Fill({columns}, {rows}, {tile});", Description = "Starts a map again with this size and the same tile everywhere." + Numbers,
          Execute = (c, a) => { if (Find(c, a[0]) is { } m && m.Resize(Cell(a[1]) + 1, Cell(a[2]) + 1)) m.Fill(Tile(a[3])); } };
        yield return new("tiles.fillPart", Tiles, BlockShape.Stack, "fill {columns} by {rows} tiles from column {column} row {row} of {map} with {tile}")
        { Inputs = [Num("columns", 3), Num("rows", 3), Num("column"), Num("row"), Map, Num("tile", 0)], Code = "Find({map}).Fill({column} - 1, {row} - 1, {columns}, {rows}, {tile});", Description = "Changes a rectangle of tiles at once." + Numbers,
          Execute = (c, a) => Find(c, a[4])?.Fill(Cell(a[2]), Cell(a[3]), Math.Max(0, Cell(a[0]) + 1), Math.Max(0, Cell(a[1]) + 1), Tile(a[5])) };
        yield return new("tiles.cellOf", Tiles, BlockShape.Reporter, "{part} of {map} at {position}")
        { Inputs = [new BlockInput("part", BlockType.Text, BlockValue.Text("column"), InputKind.Dropdown, ["column", "row", "tile"]), Map, Vec("position")], ReturnType = BlockType.Number, Code = "Find({map}).CellAt({position}).{part}",
          Description = "The column, row or tile at a place in the world, e.g. under the player." + Numbers,
          Evaluate = (c, a) =>
          {
              if (Find(c, a[1]) is not { } m) return BlockValue.Number(-1);
              var (column, row) = m.WorldToCell(c.Scene, At(c, a[2]));
              return BlockValue.Number(a[0].AsText().ToLowerInvariant() switch { "row" => row + 1, "tile" => m.GetTile(column, row), _ => column + 1 });
          } };
        yield return new("tiles.position", Tiles, BlockShape.Reporter, "position of column {column} row {row} of {map}")
        { Inputs = [Num("column"), Num("row"), Map], ReturnType = BlockType.Vector, Code = "Find({map}).CellToWorld({column} - 1, {row} - 1)", Description = "The middle of a tile in the world, as a vector.",
          Evaluate = (c, a) => Find(c, a[2]) is { } m && m.CellToWorld(c.Scene, Cell(a[0]), Cell(a[1])) is var p ? BlockValue.Vector(p.X, p.Y) : BlockValue.Vector(0, 0) };
        yield return new("tiles.isSolid", Tiles, BlockShape.Boolean, "{map} solid at {position} ?")
        { Inputs = [Map, Vec("position")], ReturnType = BlockType.Boolean, Code = "Find({map}).IsSolidAt({position})", Description = "True when there is a solid tile, such as a wall, at this place in the world.",
          Evaluate = (c, a) => BlockValue.Boolean(Find(c, a[0]) is { Solid: true } m && m.WorldToCell(c.Scene, At(c, a[1])) is var cell && m.IsSolidTile(m.GetTile(cell.Column, cell.Row))) };
        yield return new("tiles.wayTo", Tiles, BlockShape.Reporter, "way from {from} to {to} around {map}")
        { Inputs = [Vec("from"), Vec("to"), Map], ReturnType = BlockType.Vector, Code = "Paths.Direction({from}, {to}, {map})",
          Description = "The direction to walk in now to get there around the solid tiles, as a vector of length 1. Multiply it by a speed. It is (0, 0) when there is no way. Many objects can ask for the way to the same place at little cost.",
          Evaluate = (c, a) => c.Game is { } game && Find(c, a[2]) is { } m && TilePaths.For(game).Direction(c.Scene, m, At(c, a[0]), At(c, a[1])) is var d ? BlockValue.Vector(d.X, d.Y) : BlockValue.Vector(0, 0) };
        yield return new("tiles.stepsTo", Tiles, BlockShape.Reporter, "steps from {from} to {to} around {map}")
        { Inputs = [Vec("from"), Vec("to"), Map], ReturnType = BlockType.Number, Code = "Paths.Steps({from}, {to}, {map})", Description = "How many tiles long the way around the solid tiles is, or -1 when there is no way.",
          Evaluate = (c, a) => BlockValue.Number(c.Game is { } game && Find(c, a[2]) is { } m ? Math.Round(TilePaths.For(game).Steps(c.Scene, m, At(c, a[0]), At(c, a[1])), 2) : -1) };
    }
}
