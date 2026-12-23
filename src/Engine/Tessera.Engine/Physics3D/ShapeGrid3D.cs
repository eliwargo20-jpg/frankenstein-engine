using System.Numerics;

namespace Tessera.Physics3D;

/// <summary>
/// Finds the shapes near a place without looking at all of them. Space is divided into cubes; each shape is listed in the cubes its box
/// touches. Shapes that touch very many cubes (a floor) are kept apart and always found. A search returns every shape that can touch the
/// box, in rising order, so that physics gives the same result as when it compares all shapes.
/// </summary>
internal sealed class ShapeGrid3D
{
    private const int MostCells = 64, MostCellsToSearch = 512, None = -1;

    private struct Entry { public int Shape, Next; }

    private readonly record struct Range(int X0, int Y0, int Z0, int X1, int Y1, int Z1)
    {
        public long Cells => (X1 - (long)X0 + 1) * (Y1 - (long)Y0 + 1) * (Z1 - (long)Z0 + 1);
    }

    private int[] _heads = [];
    private Entry[] _entries = [];
    private int _used, _free, _count;
    private Range[] _ranges = [];
    private bool[] _large = [];
    private int[] _found = [];
    private int _stamp;
    private readonly List<int> _largeShapes = [];
    private float _cell = 1;

    /// <summary>Empties the grid for this many shapes, whose usual size sets the size of the cubes.</summary>
    public void Clear(int count, float usualSize)
    {
        _count = count;
        _cell = float.IsFinite(usualSize) ? Math.Clamp(usualSize * 1.5f, 0.05f, 1e6f) : 1f;
        int buckets = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, count * 4));
        if (_heads.Length != buckets) _heads = new int[buckets];
        Array.Fill(_heads, None);
        _used = 0;
        _free = None;
        _largeShapes.Clear();
        if (_ranges.Length < count)
        {
            Array.Resize(ref _ranges, count * 2);
            Array.Resize(ref _large, count * 2);
            Array.Resize(ref _found, count * 2);
        }
    }

    public void Add(int shape, Vector3 min, Vector3 max)
    {
        var range = Cells(min, max);
        _ranges[shape] = range;
        _large[shape] = range.Cells is > MostCells or < 1;
        if (_large[shape]) { _largeShapes.Add(shape); return; }
        for (int x = range.X0; x <= range.X1; x++)
            for (int y = range.Y0; y <= range.Y1; y++)
                for (int z = range.Z0; z <= range.Z1; z++) Insert(Bucket(x, y, z), shape);
    }

    /// <summary>Call this when a shape has moved or changed its size.</summary>
    public void Move(int shape, Vector3 min, Vector3 max)
    {
        var range = Cells(min, max);
        var old = _ranges[shape];
        if (range == old) return;
        if (_large[shape]) _largeShapes.Remove(shape);
        else
            for (int x = old.X0; x <= old.X1; x++)
                for (int y = old.Y0; y <= old.Y1; y++)
                    for (int z = old.Z0; z <= old.Z1; z++) Remove(Bucket(x, y, z), shape);
        Add(shape, min, max);
    }

    /// <summary>All shapes after <paramref name="after"/> that can touch the box, in rising order, possibly with some that don't.</summary>
    public void Find(Vector3 min, Vector3 max, int after, List<int> found)
    {
        found.Clear();
        var range = Cells(min, max);
        if (range.Cells is > MostCellsToSearch or < 1)
        {
            for (int i = after + 1; i < _count; i++) found.Add(i);
            return;
        }
        if (++_stamp == int.MaxValue) { Array.Clear(_found); _stamp = 1; }
        foreach (int shape in _largeShapes) if (shape > after) found.Add(shape);
        for (int x = range.X0; x <= range.X1; x++)
            for (int y = range.Y0; y <= range.Y1; y++)
                for (int z = range.Z0; z <= range.Z1; z++)
                    for (int e = _heads[Bucket(x, y, z)]; e != None; e = _entries[e].Next)
                    {
                        int shape = _entries[e].Shape;
                        if (shape <= after || _found[shape] == _stamp) continue;
                        _found[shape] = _stamp;
                        found.Add(shape);
                    }
        found.Sort();
    }

    private Range Cells(Vector3 min, Vector3 max) => new(Cell(min.X), Cell(min.Y), Cell(min.Z), Cell(max.X), Cell(max.Y), Cell(max.Z));

    private int Cell(float at)
    {
        float cell = MathF.Floor(at / _cell);
        return cell > -1e9f ? cell < 1e9f ? (int)cell : 1_000_000_000 : -1_000_000_000; // also for a place that is not a number
    }

    private int Bucket(int x, int y, int z) => (int)((uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791) & (uint)(_heads.Length - 1));

    private void Insert(int bucket, int shape)
    {
        int e = _free;
        if (e != None) _free = _entries[e].Next;
        else
        {
            if (_used == _entries.Length) Array.Resize(ref _entries, Math.Max(64, _used * 2));
            e = _used++;
        }
        _entries[e] = new Entry { Shape = shape, Next = _heads[bucket] };
        _heads[bucket] = e;
    }

    private void Remove(int bucket, int shape)
    {
        int before = None;
        for (int e = _heads[bucket]; e != None; before = e, e = _entries[e].Next)
        {
            if (_entries[e].Shape != shape) continue;
            if (before == None) _heads[bucket] = _entries[e].Next; else _entries[before].Next = _entries[e].Next;
            _entries[e].Next = _free;
            _free = e;
            return;
        }
    }
}
