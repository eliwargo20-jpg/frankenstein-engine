using System.Numerics;

namespace Tessera.Physics2D;

/// <summary>
/// Uniform-grid spatial hash used as the broadphase of <see cref="PhysicsWorld2D"/>. Items are integer ids with an
/// axis-aligned bounding box. All storage is reused between rebuilds, so clearing and re-inserting every step does not
/// allocate once the buffers have grown to the scene's size.
/// </summary>
/// <remarks>
/// Items covering more than <see cref="MaxCellsPerItem"/> cells (e.g. a huge ground box) are kept in a separate
/// "oversized" list that every query returns, instead of being written into hundreds of cells. Queries return
/// candidates only; callers do the exact overlap test.
/// </remarks>
internal sealed class SpatialHash2D
{
    /// <summary>Items spanning more cells than this go to the oversized list.</summary>
    public const int MaxCellsPerItem = 64;
    /// <summary>Queries spanning more cells than this return every item instead of walking cells.</summary>
    private const int MaxCellsPerQuery = 4096;
    private const int CellLimit = 1_000_000;

    private readonly Dictionary<long, int> _heads = new(256);
    private readonly List<int> _oversized = new();
    private readonly List<int> _all = new(256);
    private int[] _next = new int[256];
    private int[] _item = new int[256];
    private int _count;
    private int[] _marks = new int[256];
    private int _mark;

    /// <summary>Edge length of a grid cell in world units.</summary>
    public float CellSize { get; private set; } = 2f;

    /// <summary>Union of all inserted boxes (valid when <see cref="HasItems"/>).</summary>
    public Vector2 BoundsMin { get; private set; }

    /// <summary>Union of all inserted boxes (valid when <see cref="HasItems"/>).</summary>
    public Vector2 BoundsMax { get; private set; }

    /// <summary>True when at least one item was inserted since the last <see cref="Clear"/>.</summary>
    public bool HasItems => _all.Count > 0;

    /// <summary>Items that are checked by every query (spanning many cells).</summary>
    public List<int> Oversized => _oversized;

    /// <summary>Removes all items, sets the cell size and makes sure ids below <paramref name="idCapacity"/> can be marked.</summary>
    public void Clear(float cellSize, int idCapacity)
    {
        _heads.Clear();
        _oversized.Clear();
        _all.Clear();
        _count = 0;
        CellSize = cellSize > 0.01f && float.IsFinite(cellSize) ? cellSize : 2f;
        if (_marks.Length < idCapacity)
        {
            _marks = new int[Math.Max(idCapacity, _marks.Length * 2)];
            _mark = 0;
        }
        BoundsMin = new Vector2(float.MaxValue);
        BoundsMax = new Vector2(float.MinValue);
    }

    /// <summary>Converts a world coordinate to a (clamped) cell coordinate.</summary>
    public int Cell(float v)
    {
        var c = MathF.Floor(v / CellSize);
        if (!(c > -CellLimit)) return -CellLimit; // also catches NaN
        if (c > CellLimit) return CellLimit;
        return (int)c;
    }

    private static long Key(int x, int y) => ((long)x << 32) | (uint)y;

    /// <summary>Inserts an item with the given bounds.</summary>
    public void Insert(int id, Vector2 min, Vector2 max)
    {
        _all.Add(id);
        BoundsMin = Vector2.Min(BoundsMin, min);
        BoundsMax = Vector2.Max(BoundsMax, max);
        int x0 = Cell(min.X), y0 = Cell(min.Y), x1 = Cell(max.X), y1 = Cell(max.Y);
        long cells = (long)(x1 - x0 + 1) * (y1 - y0 + 1);
        if (cells > MaxCellsPerItem) { _oversized.Add(id); return; }
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                AddToCell(Key(x, y), id);
    }

    private void AddToCell(long key, int id)
    {
        if (_count == _item.Length)
        {
            Array.Resize(ref _item, _count * 2);
            Array.Resize(ref _next, _count * 2);
        }
        _item[_count] = id;
        _next[_count] = _heads.TryGetValue(key, out var head) ? head : -1;
        _heads[key] = _count;
        _count++;
    }

    /// <summary>Starts a new de-duplication pass (see <see cref="TryMark"/>).</summary>
    public void BeginQuery()
    {
        if (++_mark == int.MaxValue)
        {
            Array.Clear(_marks);
            _mark = 1;
        }
    }

    /// <summary>Marks an id for the current pass; returns false if it was already marked.</summary>
    public bool TryMark(int id)
    {
        if ((uint)id >= (uint)_marks.Length) Array.Resize(ref _marks, Math.Max(id + 1, _marks.Length * 2));
        if (_marks[id] == _mark) return false;
        _marks[id] = _mark;
        return true;
    }

    /// <summary>Collects the distinct candidate ids whose cells touch the given box into <paramref name="results"/> (cleared first).</summary>
    public void Query(Vector2 min, Vector2 max, List<int> results)
    {
        results.Clear();
        BeginQuery();
        if (_all.Count == 0) return;
        int x0 = Cell(min.X), y0 = Cell(min.Y), x1 = Cell(max.X), y1 = Cell(max.Y);
        long cells = (long)(x1 - x0 + 1) * (y1 - y0 + 1);
        if (cells > MaxCellsPerQuery || cells <= 0)
        {
            foreach (var id in _all) if (TryMark(id)) results.Add(id);
            return;
        }
        foreach (var id in _oversized) if (TryMark(id)) results.Add(id);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                CollectCell(x, y, results);
    }

    /// <summary>Appends the not-yet-marked ids stored in one cell (used by ray traversal after <see cref="BeginQuery"/>).</summary>
    public void CollectCell(int x, int y, List<int> results)
    {
        if (!_heads.TryGetValue(Key(x, y), out var e)) return;
        for (; e >= 0; e = _next[e])
        {
            var id = _item[e];
            if (TryMark(id)) results.Add(id);
        }
    }
}
