using Tessera.Rendering2D;
using Tessera.Tilemaps;

namespace CrimsonCircle;

/// <summary>Makes the map of a run and puts it into two tilemaps: ground with walls, and decoration.</summary>
[ComponentInfo("MapBuilder", Category = "Crimson Circle", Description = "Builds a new map for every run from a seed. The map is larger than the screen, every place can be reached, and the same seed gives the same map.")]
public sealed class MapBuilder : GamePart, ISpriteSource2D
{
    [Property("Width of the map in rooms of 16 x 16 units.", Min = 3, Max = 12)] public int RoomsWide { get; set; } = 6;
    [Property("Height of the map in rooms of 16 x 16 units.", Min = 3, Max = 12)] public int RoomsHigh { get; set; } = 6;
    [Property("Chests with a free upgrade.", Min = 0, Max = 10)] public int Treasures { get; set; } = 3;
    [Property("Chests guarded by elite enemies.", Min = 0, Max = 10)] public int Encounters { get; set; } = 3;
    [Property("Shrines that heal.", Min = 0, Max = 10)] public int Shrines { get; set; } = 2;
    [Property("Large pools that hurt everyone who walks through.", Min = 0, Max = 10)] public int HazardZones { get; set; } = 4;
    [Property("Damage per second in a pool.", Min = 0, Max = 500)] public float HazardDamage { get; set; } = 12;
    [Property("Part of the ground that gets a decoration.", Min = 0, Max = 1)] public float Decoration { get; set; } = 0.06f;
    [Property("The tilemap for the ground and walls.")] public EntityRef GroundMap { get; set; }
    [Property("The tilemap for decoration.")] public EntityRef DecorationMap { get; set; }

    public MapData Data { get; private set; } = new(48, 48, 0, Biome.CorruptedForest);

    public void Build(int seed, Biome? biome = null)
    {
        Data = MapGenerator.Create(seed, new MapOptions(RoomsWide, RoomsHigh, Treasures, Encounters, Shrines, HazardZones), biome);
        var m = Data;
        var dice = new Dice(unchecked(seed + 77));
        int[] ground = new int[m.Width * m.Height], decor = new int[ground.Length];
        int row = (int)m.Biome * 48;
        for (int y = 0; y < m.Height; y++)
            for (int x = 0; x < m.Width; x++)
            {
                int i = (m.Height - 1 - y) * m.Width + x; // tilemaps start with the top row
                var kind = m[x, y];
                int open = kind == Ground.Floor ? 0 : (m[x, y + 1] != kind ? 1 : 0) | (m[x + 1, y] != kind ? 2 : 0) | (m[x, y - 1] != kind ? 4 : 0) | (m[x - 1, y] != kind ? 8 : 0);
                if (kind == Ground.Wall && (!m.Inside(x, y + 1) || !m.Inside(x, y - 1) || !m.Inside(x + 1, y) || !m.Inside(x - 1, y))) open &= 0;
                ground[i] = row + kind switch { Ground.Wall => 16 + open, Ground.Hazard => 32 + open, _ => dice.Chance(0.82f) ? 0 : 1 + dice.Int(3) };
                decor[i] = kind == Ground.Floor && dice.Chance(Decoration) ? row + 4 + dice.Int(12) : -1;
            }
        foreach (var p in m.Places) // nothing lies under chests and shrines
            for (int j = -1; j < 1; j++) for (int k = -1; k < 1; k++) decor[(m.Height - 1 - ((int)p.Position.Y + j)) * m.Width + (int)p.Position.X + k] = -1;
        Put(GroundMap, m, ground, Enumerable.Range(0, 4).SelectMany(b => Enumerable.Range(b * 48 + 16, 16)).ToArray());
        Put(DecorationMap, m, decor, []);
    }

    private void Put(EntityRef target, MapData m, int[] tiles, int[] solid)
    {
        if (GameObject?.Scene?.Find(target.Id) is not { } o || o.GetComponent<Tilemap>() is not { } map) return;
        o.Transform!.Position = new Vector3(0, m.Height, 0);
        map.Columns = m.Width;
        map.Tiles = tiles;
        if (solid.Length > 0) map.SolidTiles = solid;
        map.MarkChanged();
    }

    protected override void Tick(float dt) => Data.FindWaysTo(World.Hero.Position);

    /// <summary>A walkable place between two distances from the player, or null when none was found. Never closer than the first distance.</summary>
    public Vector2? FindSpot(ref Dice dice, Vector2 around, float from, float to, int tries = 24)
    {
        for (int i = 0; i < tries; i++)
        {
            var p = around + dice.Direction() * dice.Range(from, to);
            int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y);
            if (Data[x, y] != Ground.Floor || Data.StepsFrom(x, y) == MapData.Unreachable) continue;
            p = Data.PushOut(p, 0.6f);
            if (Vector2.Distance(p, around) >= from) return p;
        }
        return null;
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null) return;
        var brush = new Brush(queue, -15);
        foreach (var p in Data.Places)
            if (p.Kind is PlaceKind.Start or PlaceKind.Shrine && !brush.Hidden(p.Position, 3))
                brush.Draw(p.Kind == PlaceKind.Start ? Shape.RuneWheel : Shape.RuneStar, p.Position, 5, (float)Game.Time.Time * 0.1f, Ink.Black.Fade(0.22f));
    }
}
