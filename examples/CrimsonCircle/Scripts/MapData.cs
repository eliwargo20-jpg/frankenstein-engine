namespace CrimsonCircle;

public enum Ground : byte { Floor, Wall, Hazard }
public enum Biome { BloodCrypt, CorruptedForest, ArcaneRuins, Ashlands }
public enum PlaceKind { Start, Treasure, Encounter, Shrine, Hazard }

/// <summary>An important place on the map.</summary>
public sealed record Place(PlaceKind Kind, Vector2 Position);

/// <summary>
/// A finished map: one cell is one unit, (0, 0) is the bottom-left corner. Also answers the questions the game asks about
/// it many times per frame: where is a wall, and which way leads to the player.
/// </summary>
public sealed class MapData
{
    public const int Unreachable = int.MaxValue;

    public MapData(int width, int height, int seed, Biome biome)
    {
        (Width, Height, Seed, Biome) = (width, height, seed, biome);
        Cells = new Ground[width * height];
        Array.Fill(Cells, Ground.Wall);
        _distance = new int[Cells.Length];
        _queue = new int[Cells.Length];
        Array.Fill(_distance, Unreachable);
    }

    public int Width { get; }
    public int Height { get; }
    public int Seed { get; }
    public Biome Biome { get; }
    public Ground[] Cells { get; }
    public List<Place> Places { get; } = new();
    public Vector2 Start => Places.First(p => p.Kind == PlaceKind.Start).Position;

    public bool Inside(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;
    public Ground this[int x, int y]
    {
        get => Inside(x, y) ? Cells[y * Width + x] : Ground.Wall;
        set { if (Inside(x, y)) Cells[y * Width + x] = value; }
    }
    public bool IsWall(int x, int y) => this[x, y] == Ground.Wall;
    public Ground At(Vector2 p) => this[(int)MathF.Floor(p.X), (int)MathF.Floor(p.Y)];

    // ------------------------------------------------------------------------------------------------ collision

    /// <summary>Pushes a circle out of the walls it overlaps.</summary>
    public Vector2 PushOut(Vector2 p, float radius)
    {
        for (int round = 0; round < 3; round++)
        {
            bool moved = false;
            int x0 = (int)MathF.Floor(p.X - radius), x1 = (int)MathF.Floor(p.X + radius), y0 = (int)MathF.Floor(p.Y - radius), y1 = (int)MathF.Floor(p.Y + radius);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    if (!IsWall(x, y)) continue;
                    var near = new Vector2(Math.Clamp(p.X, x, x + 1), Math.Clamp(p.Y, y, y + 1));
                    var away = p - near;
                    float d = away.Length();
                    if (d >= radius) continue;
                    if (d > 1e-4f) p = near + away / d * radius;
                    else
                    {
                        // The middle is inside the wall: leave through the closest open side.
                        float best = float.MaxValue;
                        var exit = p;
                        void Try(int nx, int ny, Vector2 to) { float far = Vector2.Distance(to, p); if (!IsWall(nx, ny) && far < best) { best = far; exit = to; } }
                        Try(x - 1, y, p with { X = x - radius });
                        Try(x + 1, y, p with { X = x + 1 + radius });
                        Try(x, y - 1, p with { Y = y - radius });
                        Try(x, y + 1, p with { Y = y + 1 + radius });
                        p = exit;
                    }
                    moved = true;
                }
            if (!moved) break;
        }
        return p;
    }

    /// <summary>Moves a circle and lets it slide along walls. Long moves are split, so nothing is skipped.</summary>
    public Vector2 Move(Vector2 p, Vector2 step, float radius)
    {
        int parts = Math.Clamp((int)MathF.Ceiling(step.Length() / MathF.Max(0.15f, radius * 0.7f)), 1, 32);
        for (int i = 0; i < parts; i++) p = PushOut(p + step / parts, radius);
        return p;
    }

    /// <summary>True when a circle fits along the whole straight line.</summary>
    public bool IsClear(Vector2 from, Vector2 to, float radius = 0.1f)
    {
        var d = to - from;
        float length = d.Length();
        if (length < 1e-3f) return true;
        var side = Aim.Side(d / length) * radius;
        return Ray(from + side, d, length) && Ray(from - side, d, length);
    }

    private bool Ray(Vector2 from, Vector2 d, float length)
    {
        int x = (int)MathF.Floor(from.X), y = (int)MathF.Floor(from.Y);
        var to = from + d;
        int ex = (int)MathF.Floor(to.X), ey = (int)MathF.Floor(to.Y);
        int sx = Math.Sign(d.X), sy = Math.Sign(d.Y);
        float stepX = sx == 0 ? float.MaxValue : MathF.Abs(1 / d.X), stepY = sy == 0 ? float.MaxValue : MathF.Abs(1 / d.Y);
        float nextX = sx == 0 ? float.MaxValue : (sx > 0 ? x + 1 - from.X : from.X - x) * stepX, nextY = sy == 0 ? float.MaxValue : (sy > 0 ? y + 1 - from.Y : from.Y - y) * stepY;
        for (int i = 0; i < Width + Height; i++)
        {
            if (IsWall(x, y)) return false;
            if (x == ex && y == ey) return true;
            if (nextX < nextY) { x += sx; nextX += stepX; } else { y += sy; nextY += stepY; }
        }
        return true;
    }

    // ------------------------------------------------------------------------------------------------ the way to the player

    private readonly int[] _distance, _queue;
    private int _target = -1;

    /// <summary>Steps from a cell to the player, or <see cref="Unreachable"/>.</summary>
    public int StepsFrom(int x, int y) => Inside(x, y) ? _distance[y * Width + x] : Unreachable;

    /// <summary>Remembers for every cell how far the player is. Only does something when the player entered another cell.</summary>
    public void FindWaysTo(Vector2 target)
    {
        int x = Math.Clamp((int)MathF.Floor(target.X), 0, Width - 1), y = Math.Clamp((int)MathF.Floor(target.Y), 0, Height - 1), cell = y * Width + x;
        if (cell == _target || Cells[cell] == Ground.Wall) return;
        _target = cell;
        Array.Fill(_distance, Unreachable);
        _distance[cell] = 0;
        _queue[0] = cell;
        for (int read = 0, write = 1; read < write; read++)
        {
            int c = _queue[read], cx = c % Width, d = _distance[c] + 1;
            void Visit(int n) { if (Cells[n] != Ground.Wall && _distance[n] == Unreachable) { _distance[n] = d; _queue[write++] = n; } }
            if (cx > 0) Visit(c - 1);
            if (cx < Width - 1) Visit(c + 1);
            if (c >= Width) Visit(c - Width);
            if (c < Cells.Length - Width) Visit(c + Width);
        }
    }

    /// <summary>The direction of the next step to the player around the walls, or zero when there is none.</summary>
    public Vector2 WayFrom(Vector2 p)
    {
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), best = StepsFrom(x, y);
        if (best == 0) return Vector2.Zero;
        var to = Vector2.Zero;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                if (dx != 0 && dy != 0 && (IsWall(x + dx, y) || IsWall(x, y + dy))) continue; // not through corners
                int d = StepsFrom(x + dx, y + dy);
                if (d < best) { best = d; to = new Vector2(x + dx + 0.5f, y + dy + 0.5f) - p; }
            }
        return Aim.Unit(to);
    }
}
