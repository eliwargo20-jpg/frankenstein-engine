using System.Numerics;
using Tessera.SceneManagement;

namespace Tessera.Tilemaps;

/// <summary>
/// Ways around the solid tiles of tilemaps. For every target it works out the distance from each free cell once, so hundreds
/// of enemies can walk to the same player for the price of one search. The answer is kept until the map or the target's cell changes.
/// </summary>
public sealed class TilePaths : SceneManagement.ISceneService
{
    /// <summary>Cells a map may have for finding ways.</summary>
    public const int MaxCells = 250_000;
    private const int Straight = 5, Diagonal = 7, Unreachable = int.MaxValue;
    private const int Kept = 8;
    private readonly List<Field> _fields = [];

    private sealed class Field(Tilemap map, int version, int columns, int rows)
    {
        public readonly Tilemap Map = map;
        public readonly int Version = version, Columns = columns, Rows = rows;
        public readonly bool[] Blocked = new bool[columns * rows];
        public readonly int[] Cost = new int[columns * rows];
        public (int Column, int Row) Target;

        public bool Free(int c, int r) => c >= 0 && r >= 0 && c < Columns && r < Rows && !Blocked[r * Columns + c];
        public int CostAt(int c, int r) => Free(c, r) ? Cost[r * Columns + c] : Unreachable;
    }

    /// <summary>The service of a playing game.</summary>
    public static TilePaths For(GameServices game)
    {
        if (game.Get<TilePaths>() is { } paths) return paths;
        game.Register(paths = new TilePaths());
        return paths;
    }

    /// <summary>Direction (length 1) to walk in from a place, or zero when there is no way or it is already there.</summary>
    public Vector2 Direction(Scene scene, Tilemap map, Vector2 from, Vector2 to)
    {
        if (Prepare(scene, map, to) is not { } field) return Vector2.Zero;
        var (c, r) = map.WorldToCell(scene, from);
        if ((c, r) == field.Target || field.CostAt(c, r) != Unreachable && Clear(field, c, r)) return Unit(to - from);
        // The neighbor closest to the target; not between two walls that touch at a corner.
        int best = field.CostAt(c, r);
        (int C, int R)? next = null;
        for (int dr = -1; dr <= 1; dr++)
        for (int dc = -1; dc <= 1; dc++)
        {
            int cost = field.CostAt(c + dc, r + dr);
            if (cost >= best || (dc | dr) == 0) continue;
            if (dc != 0 && dr != 0 && field.Free(c, r) && !(field.Free(c + dc, r) && field.Free(c, r + dr))) continue;
            (best, next) = (cost, (c + dc, r + dr));
        }
        return next is { } n ? Unit(map.CellToWorld(scene, n.C, n.R) - from) : Vector2.Zero;
    }

    /// <summary>Length of the way in cells, or -1 when there is none.</summary>
    public double Steps(Scene scene, Tilemap map, Vector2 from, Vector2 to)
    {
        if (Prepare(scene, map, to) is not { } field) return -1;
        var (c, r) = map.WorldToCell(scene, from);
        int cost = field.CostAt(c, r);
        return cost == Unreachable ? -1 : cost / (double)Straight;
    }

    private static Vector2 Unit(Vector2 v) => v.LengthSquared() > 1e-8f ? Vector2.Normalize(v) : Vector2.Zero;

    /// <summary>True when nothing solid is on or beside the straight line from a cell to the target.</summary>
    private static bool Clear(Field f, int c, int r)
    {
        int dc = f.Target.Column - c, dr = f.Target.Row - r, n = Math.Max(Math.Abs(dc), Math.Abs(dr)) * 2;
        for (int i = 1; i <= n; i++)
        {
            double x = c + dc * (double)i / n, y = r + dr * (double)i / n;
            int left = (int)Math.Floor(x), right = (int)Math.Ceiling(x), top = (int)Math.Floor(y), bottom = (int)Math.Ceiling(y);
            if (!f.Free(left, top) || !f.Free(right, top) || !f.Free(left, bottom) || !f.Free(right, bottom)) return false;
        }
        return true;
    }

    private Field? Prepare(Scene scene, Tilemap map, Vector2 to)
    {
        var target = map.WorldToCell(scene, to);
        int version = map.Version, columns = map.Columns, rows = map.Rows;
        for (int i = 0; i < _fields.Count; i++)
            if (_fields[i] is var f && f.Map == map && f.Version == version && f.Target == target)
            {
                if (i > 0) { _fields.RemoveAt(i); _fields.Insert(0, f); }
                return f;
            }
        if (columns < 1 || rows < 1 || (long)columns * rows > MaxCells) return null;
        var field = _fields.Find(f => f.Map == map && f.Version == version) is { } known && _fields.Count >= Kept ? known : null; // use its memory again
        if (field is not null) _fields.Remove(field);
        else
        {
            field = new Field(map, version, columns, rows);
            for (int r = 0; r < rows; r++) for (int c = 0; c < columns; c++) field.Blocked[r * columns + c] = map.Solid && map.IsSolidTile(map.GetTile(c, r));
            _fields.RemoveAll(f => f.Map == map && f.Version != version);
            if (_fields.Count >= Kept) _fields.RemoveAt(_fields.Count - 1);
        }
        field.Target = target;
        Fill(field);
        _fields.Insert(0, field);
        return field;
    }

    /// <summary>Distances from the target, nearest cells first (a queue for each of the next few distances).</summary>
    private static void Fill(Field f)
    {
        Array.Fill(f.Cost, Unreachable);
        var (tc, tr) = f.Target;
        if (tc < 0 || tr < 0 || tc >= f.Columns || tr >= f.Rows) return;
        var queues = new Queue<int>[Diagonal + 1];
        for (int i = 0; i < queues.Length; i++) queues[i] = new Queue<int>();
        int start = tr * f.Columns + tc, waiting = 1;
        f.Cost[start] = 0;
        queues[0].Enqueue(start);
        for (int cost = 0; waiting > 0; cost++)
            while (queues[cost % queues.Length].TryDequeue(out int cell))
            {
                waiting--;
                if (f.Cost[cell] != cost) continue; // found a shorter way in the meantime
                int c = cell % f.Columns, r = cell / f.Columns;
                for (int dr = -1; dr <= 1; dr++)
                for (int dc = -1; dc <= 1; dc++)
                {
                    if ((dc | dr) == 0 || !f.Free(c + dc, r + dr)) continue;
                    bool slanted = dc != 0 && dr != 0;
                    if (slanted && !(f.Free(c + dc, r) && f.Free(c, r + dr))) continue;
                    int next = (r + dr) * f.Columns + c + dc, total = cost + (slanted ? Diagonal : Straight);
                    if (total >= f.Cost[next]) continue;
                    f.Cost[next] = total;
                    queues[total % queues.Length].Enqueue(next);
                    waiting++;
                }
            }
    }
}
