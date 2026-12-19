namespace CrimsonCircle;

/// <summary>How big and how dense a map is.</summary>
public sealed record MapOptions(int ChunksX = 6, int ChunksY = 6, int Treasures = 3, int Encounters = 3, int Shrines = 2, int HazardZones = 4);

/// <summary>
/// Builds maps from reusable chunks of 16 x 16 cells. The same seed always gives the same map. After the chunks are placed
/// it makes every gap wide enough to walk through and connects everything, so no place can be cut off.
/// </summary>
public static class MapGenerator
{
    public const int Chunk = 16, Border = 2;

    /// <summary>Draws into one chunk, turned and mirrored, so one template gives eight different looks.</summary>
    public sealed class Pen(MapData map, int left, int bottom, int turn, bool mirror)
    {
        private (int X, int Y) Place(int x, int y)
        {
            if (mirror) x = Chunk - 1 - x;
            for (int i = 0; i < turn; i++) (x, y) = (Chunk - 1 - y, x);
            return (left + x, bottom + y);
        }
        public void Set(int x, int y, Ground ground)
        {
            if ((uint)x >= Chunk || (uint)y >= Chunk) return;
            var (cx, cy) = Place(x, y);
            if (cx >= Border && cy >= Border && cx < map.Width - Border && cy < map.Height - Border) map[cx, cy] = ground;
        }
        public void Wall(int x, int y, int width = 1, int height = 1)
        {
            for (int j = 0; j < height; j++) for (int i = 0; i < width; i++) Set(x + i, y + j, Ground.Wall);
        }
    }

    public sealed record Template(string Name, Action<Pen, Dice> Draw, float Crypt, float Forest, float Ruins, float Ash)
    {
        public float Weight(Biome b) => b switch { Biome.BloodCrypt => Crypt, Biome.CorruptedForest => Forest, Biome.ArcaneRuins => Ruins, _ => Ash };
    }

    /// <summary>Add a line here to give the game another kind of room.</summary>
    public static readonly IReadOnlyList<Template> Templates =
    [
        new("Arena", (p, d) => { foreach (var (x, y) in new[] { (3, 3), (11, 3), (3, 11), (11, 11) }) p.Wall(x, y, 2, 2); }, 2, 1, 2, 2),
        new("Pillars", (p, d) => { for (int y = 2; y < 15; y += 5) for (int x = 2; x < 15; x += 5) if (d.Chance(0.8f)) p.Wall(x, y, d.Chance(0.4f) ? 2 : 1, 1); }, 2, 0.5f, 3, 1),
        new("Corridors", (p, d) => { p.Wall(0, 4, 6, 1); p.Wall(10, 4, 6, 1); p.Wall(0, 11, 7, 1); p.Wall(11, 11, 5, 1); p.Wall(8, 7, 1, 2); }, 3, 0.4f, 1.5f, 1),
        new("Ruins", (p, d) =>
        {
            for (int i = 2; i < 14; i++)
            {
                if (d.Chance(0.66f)) p.Wall(i, 2);
                if (d.Chance(0.66f)) p.Wall(i, 13);
                if (d.Chance(0.66f)) p.Wall(2, i);
                if (d.Chance(0.66f)) p.Wall(13, i);
            }
        }, 1.5f, 1, 3, 1),
        new("Chamber", (p, d) =>
        {
            for (int y = 0; y < Chunk; y++)
                for (int x = 0; x < Chunk; x++)
                {
                    float dx = x - 7.5f, dy = y - 7.5f, r = MathF.Sqrt(dx * dx + dy * dy);
                    if (r is > 5.6f and < 6.8f && MathF.Abs(dx) > 1.6f && MathF.Abs(dy) > 1.6f) p.Wall(x, y);
                }
        }, 1.5f, 0.6f, 2, 1),
        new("Clearing", (p, d) => { for (int i = 0; i < 4; i++) p.Wall(d.Between(1, 14), d.Between(1, 14)); }, 1, 3, 1, 2),
        new("Grove", (p, d) =>
        {
            for (int i = 0; i < 11; i++) { int x = d.Between(1, 14), y = d.Between(1, 14); p.Wall(x, y); if (d.Chance(0.25f)) p.Wall(x + 1, y); }
        }, 0.3f, 4, 0.5f, 1.5f),
        new("Crossing", (p, d) => { p.Wall(2, 2, 4, 1); p.Wall(2, 2, 1, 4); p.Wall(10, 2, 4, 1); p.Wall(13, 2, 1, 4); p.Wall(2, 13, 4, 1); p.Wall(2, 10, 1, 4); p.Wall(10, 13, 4, 1); p.Wall(13, 10, 1, 4); }, 2, 0.6f, 1.5f, 1),
    ];

    public static MapData Create(int seed, MapOptions? options = null, Biome? biome = null)
    {
        options ??= new MapOptions();
        var dice = new Dice(seed);
        int w = Math.Clamp(options.ChunksX, 3, 12), h = Math.Clamp(options.ChunksY, 3, 12);
        var drawn = (Biome)dice.Int(4); // always drawn, so a chosen biome does not change the rest of the map
        var chosen = biome ?? drawn;
        var map = new MapData(w * Chunk, h * Chunk, seed, chosen);
        for (int y = Border; y < map.Height - Border; y++) for (int x = Border; x < map.Width - Border; x++) map[x, y] = Ground.Floor;

        var chunks = new List<int>();
        for (int i = 0; i < w * h; i++) chunks.Add(i);
        int start = h / 2 * w + w / 2;
        Place At(PlaceKind kind, int chunk) => new(kind, new Vector2(chunk % w * Chunk + Chunk / 2, chunk / w * Chunk + Chunk / 2));
        map.Places.Add(At(PlaceKind.Start, start));

        // Every important place gets a chunk of its own, so they can never overlap.
        var free = chunks.Where(c => c != start).ToList();
        dice.Shuffle(free);
        void Reserve(PlaceKind kind, int count)
        {
            for (int i = 0; i < count && free.Count > 0; i++) { map.Places.Add(At(kind, free[^1])); free.RemoveAt(free.Count - 1); }
        }
        Reserve(PlaceKind.Treasure, options.Treasures);
        Reserve(PlaceKind.Encounter, options.Encounters);
        Reserve(PlaceKind.Shrine, options.Shrines);
        Reserve(PlaceKind.Hazard, options.HazardZones);

        foreach (int c in chunks)
        {
            var pen = new Pen(map, c % w * Chunk, c / w * Chunk, dice.Int(4), dice.Chance(0.5f));
            var kind = map.Places.FirstOrDefault(p => (int)(p.Position.X / Chunk) == c % w && (int)(p.Position.Y / Chunk) == c / w)?.Kind;
            var template = kind switch
            {
                PlaceKind.Start => null,
                PlaceKind.Treasure => Named("Chamber"),
                PlaceKind.Encounter => Named("Arena"),
                PlaceKind.Shrine => Named("Crossing"),
                PlaceKind.Hazard => Named("Clearing"),
                _ => Pick(ref dice, chosen),
            };
            template?.Draw(pen, new Dice((int)dice.Next()));
            if (kind == PlaceKind.Hazard) Pool(pen, ref dice, 5.2f);
            else if (kind is null && dice.Chance(0.16f)) Pool(pen, ref dice, 2.6f);
        }

        foreach (var p in map.Places) // room around every place
            for (int y = -2; y < 2; y++)
                for (int x = -2; x < 2; x++)
                    if (p.Kind != PlaceKind.Hazard || map.IsWall((int)p.Position.X + x, (int)p.Position.Y + y)) map[(int)p.Position.X + x, (int)p.Position.Y + y] = p.Kind == PlaceKind.Hazard ? Ground.Hazard : Ground.Floor;
        Widen(map);
        Connect(map);
        map.FindWaysTo(map.Start);
        return map;
    }

    private static Template Named(string name) => Templates.First(t => t.Name == name);

    private static Template Pick(ref Dice dice, Biome biome)
    {
        float left = dice.Float() * Templates.Sum(t => t.Weight(biome));
        foreach (var t in Templates) if ((left -= t.Weight(biome)) < 0) return t;
        return Templates[^1];
    }

    private static void Pool(Pen pen, ref Dice dice, float size)
    {
        float cx = dice.Range(6, 9), cy = dice.Range(6, 9), a = dice.Float() * 6.28f, b = dice.Float() * 6.28f;
        for (int y = 0; y < Chunk; y++)
            for (int x = 0; x < Chunk; x++)
            {
                float dx = x - cx, dy = y - cy, t = MathF.Atan2(dy, dx);
                if (MathF.Sqrt(dx * dx + dy * dy) < size * (0.72f + 0.16f * MathF.Sin(2 * t + a) + 0.12f * MathF.Sin(3 * t + b))) pen.Set(x, y, Ground.Hazard);
            }
    }

    private static bool Open(MapData m, int x, int y) => x >= Border && y >= Border && x < m.Width - Border && y < m.Height - Border;

    /// <summary>Opens every gap that is only one cell wide, so also large enemies can pass everywhere.</summary>
    private static void Widen(MapData m)
    {
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int y = Border; y < m.Height - Border; y++)
                for (int x = Border; x < m.Width - Border; x++)
                {
                    if (m.IsWall(x, y))
                    {
                        // Two walls that only touch at their corners leave a gap nobody fits through.
                        foreach (int s in (ReadOnlySpan<int>)[-1, 1])
                            if (m.IsWall(x + s, y + 1) && !m.IsWall(x + s, y) && !m.IsWall(x, y + 1)) { m[x, y] = Ground.Floor; changed = true; break; }
                        continue;
                    }
                    if (m.IsWall(x - 1, y) && m.IsWall(x + 1, y)) { m[Open(m, x + 1, y) ? x + 1 : x - 1, y] = Ground.Floor; changed = true; }
                    if (m.IsWall(x, y - 1) && m.IsWall(x, y + 1)) { m[x, Open(m, x, y + 1) ? y + 1 : y - 1] = Ground.Floor; changed = true; }
                }
        }
    }

    /// <summary>Fills small closed pockets and digs a way to larger ones.</summary>
    private static void Connect(MapData m)
    {
        for (int guard = 0; guard < 200; guard++)
        {
            var seen = Reached(m);
            int from = Array.FindIndex(m.Cells, 0, c => c != Ground.Wall);
            for (; from >= 0 && from < m.Cells.Length; from++) if (m.Cells[from] != Ground.Wall && !seen[from]) break;
            if (from < 0 || from >= m.Cells.Length) return;
            var pocket = Flood(m, from);
            if (pocket.Count < 9 && !m.Places.Any(p => pocket.Contains((int)p.Position.Y * m.Width + (int)p.Position.X)))
            {
                foreach (int c in pocket) m.Cells[c] = Ground.Wall;
                continue;
            }
            // Dig straight to the start, two cells wide, until a reachable cell is met.
            int x = from % m.Width, y = from / m.Width, sx = (int)m.Start.X, sy = (int)m.Start.Y;
            while (!seen[y * m.Width + x])
            {
                if (Math.Abs(sx - x) > Math.Abs(sy - y)) x += Math.Sign(sx - x); else y += Math.Sign(sy - y);
                for (int j = 0; j < 2; j++) for (int i = 0; i < 2; i++) if (Open(m, x + i, y + j) && m.IsWall(x + i, y + j)) m[x + i, y + j] = Ground.Floor;
            }
            Widen(m);
        }
    }

    private static HashSet<int> Flood(MapData m, int from)
    {
        var seen = new HashSet<int> { from };
        var todo = new Stack<int>([from]);
        while (todo.Count > 0)
        {
            int c = todo.Pop();
            foreach (int n in (ReadOnlySpan<int>)[c - 1, c + 1, c - m.Width, c + m.Width])
                if (n >= 0 && n < m.Cells.Length && m.Cells[n] != Ground.Wall && seen.Add(n)) todo.Push(n);
        }
        return seen;
    }

    /// <summary>For every cell whether the player can walk there from the start.</summary>
    public static bool[] Reached(MapData m)
    {
        var all = new bool[m.Cells.Length];
        foreach (int c in Flood(m, (int)m.Start.Y * m.Width + (int)m.Start.X)) all[c] = true;
        return all;
    }
}
