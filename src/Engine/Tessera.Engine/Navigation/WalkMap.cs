using System.Numerics;
using Tessera.SceneManagement;

namespace Tessera.Navigation;

/// <summary>A way to a place.</summary>
/// <param name="Reaches">True when it ends at the place. Otherwise there is no way, and it ends as near as one can get.</param>
/// <param name="Points">The places to walk to in straight lines, one after the other. The start is left out.</param>
/// <param name="Length">How long it is.</param>
/// <param name="Searched">Squares that were looked at to find it.</param>
public sealed record WalkWay(bool Reaches, IReadOnlyList<Vector3> Points, float Length, long Searched = 0)
{
    /// <summary>No way at all, not even a part of it.</summary>
    public static WalkWay None { get; } = new(false, [], 0);
}

/// <summary>
/// Where walkers of one size can walk in a scene, and the ways between places. The ground is cut into small squares. In 3D a square has a
/// floor for each thing one can stand on there, so there are ways over and under a bridge; in 2D (seen from above) it is free or not.
/// A square is only looked at when a search comes near it, so big levels cost no more than the parts that are used.
/// </summary>
public sealed class WalkMap
{
    /// <summary>Squares one search may look at. Beyond that a place counts as out of reach.</summary>
    public const int MaxSearched = 60_000;
    private const int Side = 16;
    private const float Diagonal = 1.41421356f;

    private readonly bool _flat;
    private readonly float _cell, _radius, _height, _step, _steepest, _flattest;
    private readonly Vector2 _origin, _from, _to; // _from and _to: the part of the plane that has something in it
    private readonly IReadOnlyList<WalkObstacle> _obstacles;

    private sealed class Chunk
    {
        public readonly int[] First = new int[Side * Side];
        public readonly byte[] Count = new byte[Side * Side];
    }
    private readonly record struct Spot(int U, int V, float Height, float Tan);

    private readonly Dictionary<(int, int), Chunk> _chunks = [];
    private (int, int) _lastKey = (int.MinValue, 0);
    private Chunk? _last;
    private readonly List<Spot> _spots = []; // every floor found so far
    private int[] _beside = []; // the eight spots around each of them, once somebody has asked: Unknown, or -1 for none
    private const int Unknown = -2;

    // One search uses these again instead of making new ones.
    private float[] _cost = [];
    private int[] _before = [], _seen = [];
    private bool[] _done = [];
    private int _search;
    private readonly PriorityQueue<int, float> _open = new();

    /// <summary>Squares that searches have looked at so far.</summary>
    public long Searched { get; private set; }
    /// <summary>Side of one square.</summary>
    public float CellSize => _cell;

    public WalkMap(Scene scene, WalkerSize walker, IReadOnlyList<WalkObstacle> obstacles)
    {
        _flat = scene.Dimension != SceneDimension.ThreeD;
        _obstacles = obstacles;
        _radius = Math.Clamp(walker.Radius, 0.02f, 100);
        _height = MathF.Max(walker.Height, 0.05f);
        _step = MathF.Max(walker.Step, 0);
        float slope = Math.Clamp(walker.MaxSlope, 0, 80) * MathF.PI / 180;
        (_steepest, _flattest) = (MathF.Tan(slope) + 1e-3f, MathF.Cos(slope) - 1e-3f);

        Vector2 from = new(float.MaxValue), to = new(float.MinValue);
        foreach (var o in obstacles) (from, to) = (Vector2.Min(from, Plane(o.Min)), Vector2.Max(to, Plane(o.Max)));
        if (obstacles.Count == 0) from = to = Vector2.Zero;
        // Big levels get bigger squares, but never so big that a walker could slip through a wall between two of them.
        float span = MathF.Max(to.X - from.X, to.Y - from.Y), small = _radius / 2.5f;
        _cell = small * (span <= small * 400 ? 1 : span <= small * 700 ? 1.6f : span <= small * 1200 ? 2.4f : 3.2f);
        if (_flat && TileGrid(scene) is { } tiles)
        {
            // Squares that fit into the tiles, with one in the middle of each, so that a way one tile wide is found.
            int parts = Math.Max(1, (int)MathF.Ceiling(tiles.Size / (_cell * 1.25f))) | 1;
            (_cell, _origin) = (tiles.Size / parts, tiles.Middle);
        }
        var around = new Vector2(_radius * 3 + _cell * 4);
        (_from, _to) = (from - around, to + around);
    }

    private static (float Size, Vector2 Middle)? TileGrid(Scene scene)
    {
        foreach (var o in scene.Objects)
            if (o.GetComponent<Tilemaps.Tilemap>() is { Solid: true, IsTrigger: false } map && scene.IsActiveInHierarchy(o))
            {
                Vector2 middle = map.CellToWorld(scene, 0, 0), right = map.CellToWorld(scene, 1, 0) - middle, down = map.CellToWorld(scene, 0, 1) - middle;
                if (MathF.Abs(right.Y) < 1e-4f && right.X > 0.01f && MathF.Abs(MathF.Abs(down.Y) - right.X) < 1e-3f) return (right.X, middle);
            }
        return null;
    }

    private Vector2 Plane(Vector3 v) => _flat ? new(v.X, v.Y) : new(v.X, v.Z);
    private Vector2 Middle(int u, int v) => _origin + new Vector2(u, v) * _cell;
    private (int U, int V) CellOf(Vector2 at)
    {
        var p = (at - _origin) / _cell;
        const float Most = 1e8f;
        return ((int)MathF.Round(Math.Clamp(p.X, -Most, Most)), (int)MathF.Round(Math.Clamp(p.Y, -Most, Most)));
    }
    private Vector3 PlaceOf(int spot) => _spots[spot] is var s && Middle(s.U, s.V) is var m && _flat ? new(m.X, m.Y, 0) : new(m.X, s.Height, m.Y);

    // ------------------------------------------------------------------------------------------------- the squares

    private Chunk ChunkOf(int cu, int cv)
    {
        if (_last is not null && _lastKey == (cu, cv)) return _last;
        if (!_chunks.TryGetValue((cu, cv), out var chunk)) _chunks[(cu, cv)] = chunk = Look(cu, cv);
        (_lastKey, _last) = ((cu, cv), chunk);
        return chunk;
    }

    private (int First, int Count) SpotsAt(int u, int v)
    {
        var chunk = ChunkOf(u >> 4, v >> 4);
        int i = (v & 15) * Side + (u & 15);
        return (chunk.First[i], chunk.Count[i]);
    }

    private Chunk Look(int cu, int cv)
    {
        var chunk = new Chunk();
        var reach = new Vector2(_radius + _cell);
        Vector2 min = Middle(cu * Side, cv * Side) - reach, max = Middle(cu * Side + Side - 1, cv * Side + Side - 1) + reach;
        var near = !_flat ? _obstacles.SelectMany(o => o.Near(min, max)).ToArray() : _obstacles.Where(o => Plane(o.Min) is var a && Plane(o.Max) is var b && a.X <= max.X && a.Y <= max.Y && b.X >= min.X && b.Y >= min.Y).ToArray();
        var floors = new List<(float Height, float Tan, WalkObstacle Of)>();
        for (int v = 0; v < Side; v++)
        for (int u = 0; u < Side; u++)
        {
            int i = v * Side + u, su = cu * Side + u, sv = cv * Side + v;
            var at = Middle(su, sv);
            chunk.First[i] = _spots.Count;
            if (_flat) { if (!near.Any(o => o.Blocks(at, _radius - 1e-3f))) _spots.Add(new(su, sv, 0, 0)); }
            else if (near.Length > 0) Floors(near, at, su, sv, floors);
            chunk.Count[i] = (byte)Math.Min(255, _spots.Count - chunk.First[i]);
        }
        return chunk;
    }

    /// <summary>Finds what one can stand on at a place in 3D, from the top down.</summary>
    private void Floors(WalkObstacle[] near, Vector2 at, int u, int v, List<(float Height, float Tan, WalkObstacle Of)> floors)
    {
        const float Skin = 0.02f;
        floors.Clear();
        foreach (var o in near) if (o.Pierce(at.X, at.Y, out _, out float top, out float tan) && tan <= _steepest) floors.Add((top, tan, o));
        floors.Sort((a, b) => b.Height.CompareTo(a.Height));
        float above = float.MaxValue;
        foreach (var (height, tan, of) in floors)
        {
            if (above - height < _height) continue; // no room under the floor above, or the same one again
            float free = height + _step + _radius * tan + Skin;
            bool blocked = false;
            foreach (var o in near)
            {
                if (o == of) continue;
                if (o.Pierce(at.X, at.Y, out float bottom, out float top, out _) && bottom < height + _height - Skin && top > height + Skin
                    || o.Blocks(at.X, at.Y, _radius - 1e-3f, _flattest, out float low, out float high) && low < height + _height - Skin && high > free) { blocked = true; break; }
            }
            if (blocked) continue;
            _spots.Add(new(u, v, height, tan));
            above = height;
        }
    }

    /// <summary>The spot on a square next to this one that can be walked to, or -1.</summary>
    private int Next(int from, int u, int v)
    {
        var (first, count) = SpotsAt(u, v);
        if (_flat) return count > 0 ? first : -1;
        var here = _spots[from];
        int best = -1;
        float least = float.MaxValue;
        for (int i = first; i < first + count; i++)
        {
            var there = _spots[i];
            float rise = MathF.Abs(there.Height - here.Height);
            if (rise < least && rise <= _step + 0.02f + _cell * Diagonal * MathF.Max(here.Tan, there.Tan)) (best, least) = (i, rise);
        }
        return best;
    }

    /// <summary>
    /// One step in any of the eight directions, not between two things that touch at a corner. 0 to 3 are +u, -u, +v and -v;
    /// 4 to 7 are the diagonals (+u +v), (+u -v), (-u +v) and (-u -v).
    /// </summary>
    private int Go(int from, int way)
    {
        int at = from * 8;
        if (at + 8 > _beside.Length)
        {
            int before = _beside.Length;
            Array.Resize(ref _beside, Math.Max(_spots.Count, 512) * 16);
            Array.Fill(_beside, Unknown, before, _beside.Length - before);
        }
        if (_beside[at] == Unknown)
        {
            var s = _spots[from];
            int right = Next(from, s.U + 1, s.V), back = Next(from, s.U - 1, s.V), up = Next(from, s.U, s.V + 1), down = Next(from, s.U, s.V - 1);
            (_beside[at + 1], _beside[at + 2], _beside[at + 3]) = (back, up, down);
            _beside[at + 4] = right >= 0 && up >= 0 ? Next(from, s.U + 1, s.V + 1) : -1;
            _beside[at + 5] = right >= 0 && down >= 0 ? Next(from, s.U + 1, s.V - 1) : -1;
            _beside[at + 6] = back >= 0 && up >= 0 ? Next(from, s.U - 1, s.V + 1) : -1;
            _beside[at + 7] = back >= 0 && down >= 0 ? Next(from, s.U - 1, s.V - 1) : -1;
            _beside[at] = right;
        }
        return _beside[at + way];
    }

    /// <summary>The spot at or nearest to a place, or -1. In 3D it is the floor under the place, if there is one.</summary>
    private int Near(Vector3 place, float reach = 0)
    {
        var at = Plane(place);
        var (cu, cv) = CellOf(at);
        int rings = (int)MathF.Ceiling(MathF.Max(reach, _radius * 2 + 1) / _cell);
        for (int ring = 0; ring <= rings; ring++)
        {
            int best = -1;
            float least = float.MaxValue;
            for (int dv = -ring; dv <= ring; dv++)
            for (int du = -ring; du <= ring; du += Math.Abs(dv) == ring || ring == 0 ? 1 : ring * 2)
            {
                int spot = FloorUnder(cu + du, cv + dv, place.Y);
                if (spot < 0) continue;
                float d = Vector2.DistanceSquared(Middle(cu + du, cv + dv), at);
                if (d < least) (best, least) = (spot, d);
            }
            if (best >= 0) return best;
        }
        return -1;
    }

    private int FloorUnder(int u, int v, float height)
    {
        var (first, count) = SpotsAt(u, v);
        if (count == 0) return -1;
        if (_flat) return first;
        for (int i = first; i < first + count; i++) if (_spots[i].Height <= height + _step + 0.05f) return i;
        int lowest = first + count - 1;
        return _spots[lowest].Height - height < _step + _radius ? lowest : -1; // a place a little way inside the floor
    }

    /// <summary>The height of the floor at a place in 3D, and whether it is level. Null where nobody can stand.</summary>
    public (float Height, bool Level)? FloorAt(Vector3 place)
    {
        var (u, v) = CellOf(Plane(place));
        return FloorUnder(u, v, place.Y) is >= 0 and var i ? (_spots[i].Height, _spots[i].Tan < 0.02f) : null;
    }

    /// <summary>
    /// The ground that can be walked to from a place, as lines over it, for the editor. It ends after <paramref name="most"/> squares.
    /// </summary>
    /// <param name="every">Only every so many rows of squares get a line.</param>
    /// <param name="both">Also lines across, which makes a net.</param>
    public List<(Vector3 A, Vector3 B)> Reached(Vector3 from, int most, int every, bool both)
    {
        var lines = new List<(Vector3, Vector3)>();
        int start = Near(from);
        if (start < 0 || Vector2.Distance(Middle(_spots[start].U, _spots[start].V), Plane(from)) > _radius * 2) return lines; // it stands in a wall
        Vector2 min = Vector2.Min(_from, Plane(from)), max = Vector2.Max(_to, Plane(from));
        var spots = new List<int> { start };
        var reached = new HashSet<int> { start };
        for (int i = 0; i < spots.Count && spots.Count < most; i++)
            for (int way = 0; way < 4; way++)
                if (Go(spots[i], way) is >= 0 and var next && Middle(_spots[next].U, _spots[next].V) is var m && m.X >= min.X && m.Y >= min.Y && m.X <= max.X && m.Y <= max.Y && reached.Add(next)) spots.Add(next);

        void Draw(int on, int back)
        {
            foreach (int first in spots)
            {
                if ((back == 1 ? _spots[first].V : _spots[first].U) % every != 0 || Go(first, back) is >= 0 and var before && reached.Contains(before)) continue;
                int begin = first, here = first;
                float rise = float.NaN;
                while (Go(here, on) is >= 0 and var next && reached.Contains(next))
                {
                    float up = _spots[next].Height - _spots[here].Height;
                    if (!float.IsNaN(rise) && MathF.Abs(up - rise) > 0.005f) { lines.Add((PlaceOf(begin), PlaceOf(here))); begin = here; } // a ramp begins or ends
                    (rise, here) = (up, next);
                }
                lines.Add((PlaceOf(begin), PlaceOf(here)));
            }
        }
        Draw(0, 1);
        if (both) Draw(2, 3);
        return lines;
    }

    // ------------------------------------------------------------------------------------------------- ways

    /// <summary>True when one can walk from one spot to another in a straight line. It looks at every square the line goes through.</summary>
    private bool Straight(int from, int to)
    {
        Spot a = _spots[from], b = _spots[to];
        long nu = Math.Abs(b.U - a.U), nv = Math.Abs(b.V - a.V);
        int su = Math.Sign(b.U - a.U), sv = Math.Sign(b.V - a.V), here = from;
        int along = su > 0 ? 0 : 1, across = sv > 0 ? 2 : 3, both = 4 + (su > 0 ? 0 : 2) + (sv > 0 ? 0 : 1);
        for (long u = 0, v = 0; u < nu || v < nv;)
        {
            long side = (1 + 2 * u) * nv - (1 + 2 * v) * nu;
            here = Go(here, side == 0 ? both : side < 0 ? along : across);
            if (here < 0) return false;
            if (side <= 0) u++;
            if (side >= 0) v++;
        }
        return here == to;
    }

    /// <summary>The way in a straight line, when there is nothing in between and it isn't far. Cheap enough for every frame.</summary>
    public WalkWay? Direct(Vector3 from, Vector3 to)
    {
        if (Vector2.Distance(Plane(from), Plane(to)) > _cell * 60) return null;
        int start = Near(from), end = Near(to);
        return start >= 0 && end >= 0 && Straight(start, end) ? Way(from, to, start, end, [start, end], true) : null;
    }

    /// <summary>Finds a short way. When there is none, it goes as near to the place as one can get.</summary>
    public WalkWay Find(Vector3 from, Vector3 to)
    {
        int start = Near(from), end = Near(to);
        bool far = end < 0; // the middle of a house, for example: go to the wall
        if (start < 0 || far && (end = Near(to, 8)) < 0) return WalkWay.None;
        if (Straight(start, end)) return Way(from, to, start, end, [start, end], !far);
        long before = Searched;
        bool found = Search(start, end, Plane(from), Plane(to), out int last);
        var spots = new List<int>();
        for (int s = last; s >= 0; s = _before[s]) spots.Add(s);
        spots.Reverse();
        return Way(from, to, start, last, Shorten(spots), found && !far) with { Searched = Searched - before };
    }

    private WalkWay Way(Vector3 from, Vector3 to, int start, int end, List<int> spots, bool reaches)
    {
        var points = new List<Vector3>(spots.Count);
        // Somebody who stands too near to a wall first goes to where there is room.
        if (CellOf(Plane(from)) != (_spots[start].U, _spots[start].V)) points.Add(PlaceOf(start));
        for (int i = 1; i < spots.Count; i++) points.Add(PlaceOf(spots[i]));
        if (reaches && CellOf(Plane(to)) == (_spots[end].U, _spots[end].V))
        {
            var exact = _flat ? new Vector3(to.X, to.Y, 0) : new Vector3(to.X, _spots[end].Height, to.Z);
            if (points.Count == 0 || spots.Count < 2) points.Add(exact); else points[^1] = exact;
        }
        float length = 0;
        var here = Plane(from);
        foreach (var p in points) { length += Vector2.Distance(here, Plane(p)); here = Plane(p); }
        return new WalkWay(reaches, points, length);
    }

    /// <summary>Leaves out the corners that aren't needed, so nobody walks in zigzags.</summary>
    private List<int> Shorten(List<int> spots)
    {
        var kept = new List<int> { spots[0] };
        for (int at = 0; at < spots.Count - 1;)
        {
            int good = at + 1, bad = spots.Count, stride = 2;
            while (at + stride < spots.Count && Straight(spots[at], spots[at + stride])) { good = at + stride; stride *= 2; }
            bad = Math.Min(bad, at + stride);
            while (bad - good > 1)
            {
                int middle = (good + bad) / 2;
                if (Straight(spots[at], spots[middle])) good = middle; else bad = middle;
            }
            kept.Add(spots[good]);
            at = good;
        }
        return kept;
    }

    private bool Search(int start, int end, Vector2 from, Vector2 to, out int last)
    {
        Vector2 min = Vector2.Min(_from, Vector2.Min(from, to) - new Vector2(_radius * 4)), max = Vector2.Max(_to, Vector2.Max(from, to) + new Vector2(_radius * 4));
        var goal = _spots[end];
        float Left(int spot)
        {
            float u = MathF.Abs(_spots[spot].U - goal.U), v = MathF.Abs(_spots[spot].V - goal.V);
            return MathF.Max(u, v) + (Diagonal - 1) * MathF.Min(u, v);
        }
        bool New(int spot)
        {
            if (spot >= _cost.Length)
            {
                int size = Math.Max(_spots.Count, 1024) * 2;
                Array.Resize(ref _cost, size); Array.Resize(ref _before, size); Array.Resize(ref _seen, size); Array.Resize(ref _done, size);
            }
            if (_seen[spot] == _search) return false;
            (_seen[spot], _done[spot]) = (_search, false);
            return true;
        }

        _search++;
        _open.Clear();
        New(start);
        (_cost[start], _before[start]) = (0, -1);
        _open.Enqueue(start, Left(start));
        last = start;
        float nearest = Left(start);
        for (int looked = 0; looked < MaxSearched && _open.TryDequeue(out int here, out _);)
        {
            if (_done[here]) continue; // a shorter way there was found in the meantime
            _done[here] = true;
            looked++;
            Searched++;
            if (here == end) { last = end; return true; }
            if (Left(here) is var left && left < nearest) (nearest, last) = (left, here);

            float edge = Go(here, 0) < 0 || Go(here, 1) < 0 || Go(here, 2) < 0 || Go(here, 3) < 0 ? 0.5f : 0; // rather a little away from walls and drops
            for (int way = 0; way < 8; way++) Try(Go(here, way), way < 4 ? 1 : Diagonal);

            void Try(int next, float steps)
            {
                if (next < 0 || Middle(_spots[next].U, _spots[next].V) is var m && (m.X < min.X || m.Y < min.Y || m.X > max.X || m.Y > max.Y)) return;
                float cost = _cost[here] + steps + edge;
                if (!New(next) && (_done[next] || cost >= _cost[next])) return;
                (_cost[next], _before[next]) = (cost, here);
                _open.Enqueue(next, cost + Left(next) * 1.1f);
            }
        }
        return false;
    }
}
