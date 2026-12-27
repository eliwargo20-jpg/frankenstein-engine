using System.Numerics;
using Tessera.EntityComponentSystem;

namespace Tessera.SceneManagement;

/// <summary>
/// Finds the objects with a tag that are near a place without looking at all of them, for the blocks "nearest" and "every … within".
/// Each tag that is asked for often gets a grid of its own. The grids stay right while the game runs: a transform that changes reports
/// itself once and is put into its new cell by the next search, so a search always sees where things are now, exactly like looking at
/// every object would. Small groups and rare questions are answered by simply looking at every object, which costs nothing to keep up.
/// </summary>
internal sealed class NearbySearch(Scene scene)
{
    /// <summary>Groups smaller than this are always looked through one by one.</summary>
    internal const int SmallGroup = 32;
    /// <summary>A group gets a grid when it is asked for the nth time since the scene last changed its order, tags or names.</summary>
    private const int WorthIt = 4;

    private readonly Dictionary<string, Group> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<GameObject, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    /// <summary>Objects with tagged ones inside them: when they move, those move too.</summary>
    private readonly Dictionary<GameObject, HashSet<Entry>> _carriers = new(ReferenceEqualityComparer.Instance);
    private readonly List<GameObject> _moved = [];
    private readonly Question _question = new();

    /// <summary>Tags that have a grid right now.</summary>
    internal int Grids => _groups.Values.Count(g => g.Grid is not null);

    /// <summary>Objects the grids hold on to.</summary>
    internal int Held => _entries.Count + _carriers.Count + _moved.Count;

    /// <summary>The object with this tag that is nearest to a place, at most <paramref name="reach"/> away. At the same distance the last one in the scene.</summary>
    public GameObject? Nearest(string tag, Vector3 at, float reach, GameObject? except)
    {
        var all = scene.FindByTag(tag);
        if (GridFor(tag, all, at) is not { } grid)
        {
            GameObject? best = null;
            foreach (var o in all)
            {
                if (o == except) continue;
                float d = Vector3.Distance(scene.GetWorldMatrix(o).Translation, at);
                if (d <= reach && scene.IsActiveInHierarchy(o)) (best, reach) = (o, d);
            }
            return best;
        }
        var q = Ask(at, reach, except, everyone: false, grid);
        grid.Outward(q);
        return q.Best;
    }

    /// <summary>Every object with this tag that is at most <paramref name="reach"/> away, in the order of <see cref="Scene.FindByTag"/>.</summary>
    public void Within(string tag, Vector3 at, float reach, GameObject? except, List<GameObject> into)
    {
        var all = scene.FindByTag(tag);
        if (GridFor(tag, all, at) is not { } grid)
        {
            foreach (var o in all)
                if (o != except && Vector3.Distance(scene.GetWorldMatrix(o).Translation, at) <= reach && scene.IsActiveInHierarchy(o)) into.Add(o);
            return;
        }
        var q = Ask(at, reach, except, everyone: true, grid);
        grid.Around(q);
        q.Found.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        foreach (var e in q.Found) into.Add(e.Object);
        q.Found.Clear();
    }

    /// <summary>Starts a question with the objects whose place can change without them knowing.</summary>
    private Question Ask(Vector3 at, float reach, GameObject? except, bool everyone, Grid grid)
    {
        var q = _question;
        (q.Scene, q.At, q.Reach, q.Except, q.Everyone, q.Best, q.Order) = (scene, at, reach, except, everyone, null, -1);
        foreach (var e in grid.Loose)
        {
            e.At = scene.GetWorldMatrix(e.Object).Translation;
            q.Look(e);
        }
        return q;
    }

    /// <summary>The order, a tag, a name or a parent changed: start over when somebody asks again.</summary>
    public void Forget()
    {
        if (_groups.Count == 0) return;
        foreach (var e in _entries.Values) Unwatch(e.Object);
        foreach (var o in _carriers.Keys) Unwatch(o);
        _groups.Clear();
        _entries.Clear();
        _carriers.Clear();
        _moved.Clear();
    }

    /// <summary>An object was put at the end of the scene.</summary>
    public void Added(GameObject o)
    {
        if (o.Tag.Length > 0 && _groups.TryGetValue(o.Tag, out var group) && group.Grid is { } grid) Enter(o, grid);
    }

    /// <summary>An object left the scene.</summary>
    public void Removed(GameObject o)
    {
        if (_groups.Count == 0) return;
        if (_carriers.Remove(o)) Unwatch(o);
        if (!_entries.Remove(o, out var e)) return;
        Unwatch(o);
        e.Grid.Take(e);
        Release(e);
    }

    /// <summary>Called by a watched transform, once until the next search.</summary>
    public void Moved(GameObject o)
    {
        _moved.Add(o);
        // Nobody has searched for a long time, while tagged objects keep appearing and moving.
        if (_moved.Count > 4 * _entries.Count + 1024) Forget();
    }

    private Grid? GridFor(string tag, IReadOnlyList<GameObject> all, Vector3 at)
    {
        if (all.Count < SmallGroup || !Finite(at)) return null;
        if (!_groups.TryGetValue(tag, out var group)) _groups[tag] = group = new Group();
        if (group.Grid is null)
        {
            if (++group.Asked < WorthIt) return null;
            group.Grid = new Grid();
            foreach (var o in all) Enter(o, group.Grid);
            group.Grid.Arrange();
        }
        CatchUp();
        group.Grid.ArrangeIfSpreadOut();
        return group.Grid;
    }

    private void Enter(GameObject o, Grid grid)
    {
        var e = new Entry { Object = o, Grid = grid, Order = grid.NextOrder++ };
        _entries[o] = e;
        bool live = o.Transform is null;
        if (scene.Find(o.ParentId) is not null)
        {
            var above = new List<GameObject>();
            int guard = scene.Objects.Count;
            var below = o;
            for (var p = scene.Find(o.ParentId); p is not null && guard-- > 0; below = p, p = scene.Find(p.ParentId))
            {
                live |= below.Anchor is not null || p.Transform is null; // on a hand, it moves without its transform changing
                above.Add(p);
            }
            if (!live)
            {
                e.Above = above;
                foreach (var p in above)
                {
                    if (!_carriers.TryGetValue(p, out var inside)) _carriers[p] = inside = new(ReferenceEqualityComparer.Instance);
                    inside.Add(e);
                    Watch(p);
                }
            }
        }
        e.At = scene.GetWorldMatrix(o).Translation;
        if (live || !Finite(e.At)) { grid.PutLoose(e); return; }
        grid.Put(e);
        Watch(o);
    }

    /// <summary>Puts whatever moved since the last search into its new cell.</summary>
    private void CatchUp()
    {
        if (_moved.Count == 0) return;
        foreach (var o in _moved)
        {
            // What is inside something that moves is looked at one by one from now on.
            if (_carriers.Remove(o, out var inside))
                foreach (var e in inside.ToArray())
                {
                    e.Grid.Take(e);
                    e.Grid.PutLoose(e);
                    Release(e);
                }
            if (!_entries.TryGetValue(o, out var own) || own.IsLoose) continue;
            var at = scene.GetWorldMatrix(o).Translation;
            if (!Finite(at))
            {
                own.Grid.Take(own);
                own.Grid.PutLoose(own);
                continue;
            }
            own.Grid.Move(own, at);
            Watch(o);
        }
        _moved.Clear();
    }

    /// <summary>The entry no longer depends on what it is inside of.</summary>
    private void Release(Entry e)
    {
        if (e.Above is not { } above) return;
        e.Above = null;
        foreach (var p in above)
            if (_carriers.TryGetValue(p, out var inside) && inside.Remove(e) && inside.Count == 0)
            {
                _carriers.Remove(p);
                if (!_entries.ContainsKey(p)) Unwatch(p);
            }
    }

    private void Watch(GameObject o)
    {
        if (o.Transform is { } t) t.Watcher = this;
    }

    private static void Unwatch(GameObject o)
    {
        if (o.Transform is { } t) t.Watcher = null;
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>What is being looked for, and the best answer so far. One is enough: a search never starts another.</summary>
    private sealed class Question
    {
        public Scene Scene = null!;
        public Vector3 At;
        public float Reach;            // for the nearest one it shrinks to the best so far
        public GameObject? Except, Best;
        public bool Everyone;
        public long Order;
        public readonly List<Entry> Found = [];

        public void Look(Entry e)
        {
            if (ReferenceEquals(e.Object, Except)) return;
            float d = Vector3.Distance(e.At, At);
            if (Everyone)
            {
                if (d <= Reach && Scene.IsActiveInHierarchy(e.Object)) Found.Add(e);
                return;
            }
            if (!(d < Reach || (d == Reach && e.Order > Order)) || !Scene.IsActiveInHierarchy(e.Object)) return;
            (Best, Reach, Order) = (e.Object, d, e.Order);
        }
    }

    private sealed class Group
    {
        public int Asked;
        public Grid? Grid;
    }

    private sealed class Entry
    {
        public required GameObject Object;
        public required Grid Grid;
        public required long Order;
        public Vector3 At;
        public int Index;             // in Grid.All, or in Grid.Loose
        public bool IsLoose;
        public (int, int) Cell;
        public int CellIndex;
        public List<GameObject>? Above;
    }

    /// <summary>
    /// Square cells over the two directions the group is spread out in most (x and y in a 2D game, mostly x and z in 3D). The distance itself
    /// is always the real one in three directions; leaving one out only means a cell can hold objects at different heights.
    /// </summary>
    private sealed class Grid
    {
        public long NextOrder;
        public readonly List<Entry> All = [], Loose = [];
        private readonly Dictionary<(int, int), List<Entry>> _cells = [];
        private readonly Stack<List<Entry>> _spare = new();
        private double _size;
        private int _u, _v = 1;
        private long _moves;
        private int _arrangedFor;

        public void PutLoose(Entry e)
        {
            (e.IsLoose, e.Index) = (true, Loose.Count);
            Loose.Add(e);
        }

        public void Put(Entry e)
        {
            (e.IsLoose, e.Index) = (false, All.Count);
            All.Add(e);
            if (_size > 0) IntoCell(e, CellOf(e.At));
        }

        public void Take(Entry e)
        {
            var list = e.IsLoose ? Loose : All;
            if (!e.IsLoose && _size > 0) OutOfCell(e);
            var last = list[^1];
            (list[e.Index], last.Index) = (last, e.Index);
            list.RemoveAt(list.Count - 1);
        }

        public void Move(Entry e, Vector3 at)
        {
            _moves++;
            e.At = at;
            var cell = CellOf(at);
            if (cell == e.Cell) return;
            OutOfCell(e);
            IntoCell(e, cell);
        }

        /// <summary>Enemies that all start in one place and then spread out would otherwise stay in cells of the wrong size.</summary>
        public void ArrangeIfSpreadOut()
        {
            if (_moves > 16L * Math.Max(All.Count, 64) || All.Count > 2 * _arrangedFor + 16) Arrange();
        }

        /// <summary>Chooses the cell size, so that a cell holds about two objects where most of them are.</summary>
        public void Arrange()
        {
            _moves = 0;
            _arrangedFor = All.Count;
            _cells.Clear();
            _size = 1;
            int n = All.Count;
            if (n > 0)
            {
                Span<double> spread = stackalloc double[3];
                var values = new float[n];
                for (int axis = 0; axis < 3; axis++)
                {
                    for (int i = 0; i < n; i++) values[i] = All[i].At[axis];
                    Array.Sort(values);
                    // Without the outermost ones: one object far away must not decide it.
                    spread[axis] = (double)values[n - 1 - n / 20] - values[n / 20];
                }
                int least = spread[2] <= spread[0] && spread[2] <= spread[1] ? 2 : spread[1] <= spread[0] ? 1 : 0;
                (_u, _v) = least switch { 2 => (0, 1), 1 => (0, 2), _ => (1, 2) };
                double area = Math.Max(Math.Sqrt(spread[_u] * spread[_v] * 2 / n), Math.Max(spread[_u], spread[_v]) * 2 / n);
                if (area > 1e-3) _size = area;
            }
            foreach (var e in All) IntoCell(e, CellOf(e.At));
        }

        /// <summary>Every entry in the cells that a circle around a place touches.</summary>
        public void Around(Question q)
        {
            var (at, reach) = (q.At, q.Reach);
            var (x0, y0) = (Cell(at[_u] - (double)reach), Cell(at[_v] - (double)reach));
            var (x1, y1) = (Cell(at[_u] + (double)reach), Cell(at[_v] + (double)reach));
            if ((x1 - (double)x0 + 1) * (y1 - (double)y0 + 1) > All.Count)
            {
                foreach (var e in All) q.Look(e);
                return;
            }
            // One cell more on each side: distances are rounded.
            for (int y = y0 - 1; y <= y1 + 1; y++)
                for (int x = x0 - 1; x <= x1 + 1; x++) LookIn(x, y, q);
        }

        /// <summary>Goes through the cells ring by ring until nothing nearer than the best so far can come any more.</summary>
        public void Outward(Question q)
        {
            var (cx, cy) = CellOf(q.At);
            int looked = 0;
            for (int ring = 0; ; ring++)
            {
                // Everything in this ring is at least this far away (a little less, because distances are rounded).
                if ((ring - 1) * _size * 0.9999 > q.Reach * 1.0001) return;
                looked += Math.Max(1, ring * 8);
                if (looked > All.Count + 8)
                {
                    foreach (var e in All) q.Look(e); // mostly empty space around here: looking at all of them is quicker
                    return;
                }
                if (ring == 0) { LookIn(cx, cy, q); continue; }
                for (int x = cx - ring; x <= cx + ring; x++)
                {
                    LookIn(x, cy - ring, q);
                    LookIn(x, cy + ring, q);
                }
                for (int y = cy - ring + 1; y < cy + ring; y++)
                {
                    LookIn(cx - ring, y, q);
                    LookIn(cx + ring, y, q);
                }
            }
        }

        private void LookIn(int x, int y, Question q)
        {
            if (!_cells.TryGetValue((x, y), out var cell)) return;
            foreach (var e in cell) q.Look(e);
        }

        private int Cell(double v) => (int)Math.Clamp(Math.Floor(v / _size), -1e9, 1e9);

        private (int, int) CellOf(Vector3 at) => (Cell(at[_u]), Cell(at[_v]));

        private void IntoCell(Entry e, (int, int) at)
        {
            if (!_cells.TryGetValue(at, out var cell)) _cells[at] = cell = _spare.TryPop(out var used) ? used : new(4);
            (e.Cell, e.CellIndex) = (at, cell.Count);
            cell.Add(e);
        }

        private void OutOfCell(Entry e)
        {
            var cell = _cells[e.Cell];
            var last = cell[^1];
            (cell[e.CellIndex], last.CellIndex) = (last, e.CellIndex);
            cell.RemoveAt(cell.Count - 1);
            if (cell.Count > 0) return;
            _cells.Remove(e.Cell);
            _spare.Push(cell);
        }
    }
}
