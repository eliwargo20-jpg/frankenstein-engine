using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Tilemaps;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

public class TilemapTests
{
    private static (Scene Scene, GameObject Obj, Tilemap Map) MakeMap(int columns, int[] tiles, Vector3? position = null, Vector3? scale = null)
    {
        var scene = new Scene("Tiles", "tiles-scene");
        var obj = scene.CreateObject("Map");
        if (position is { } p) obj.Transform!.Position = p;
        if (scale is { } s) obj.Transform!.Scale = s;
        var map = obj.AddComponent(new Tilemap { Columns = columns, Tiles = tiles });
        return (scene, obj, map);
    }

    private static int[] Filled(int count, int value = 0) => Enumerable.Repeat(value, count).ToArray();

    private static void AssertNear(Vector2 expected, Vector2 actual, float eps = 1e-4f) =>
        Assert.True(Vector2.Distance(expected, actual) <= eps, $"Expected {expected}, got {actual}");

    // ------------------------------------------------------------------------------------------------ tile access

    [Fact]
    public void Tilemap_Rows_AndGetTile_UseRowMajorTopRowFirst()
    {
        var map = new Tilemap { Columns = 3, Tiles = [0, 1, 2, 3, 4, 5] };
        Assert.Equal(2, map.Rows);
        Assert.Equal(0, map.GetTile(0, 0));
        Assert.Equal(2, map.GetTile(2, 0));
        Assert.Equal(3, map.GetTile(0, 1));
        Assert.Equal(5, map.GetTile(2, 1));
        Assert.Equal(-1, map.GetTile(3, 0));
        Assert.Equal(-1, map.GetTile(0, 2));
        Assert.Equal(-1, map.GetTile(-1, 0));
        Assert.True(map.InBounds(2, 1));
        Assert.False(map.InBounds(3, 1));
    }

    [Fact]
    public void Tilemap_RaggedLastRow_CountsAsRow_WithEmptyMissingCells()
    {
        var map = new Tilemap { Columns = 4, Tiles = [1, 1, 1, 1, 2, 2] };
        Assert.Equal(2, map.Rows);
        Assert.Equal(2, map.GetTile(1, 1));
        Assert.Equal(-1, map.GetTile(3, 1));
    }

    [Fact]
    public void Tilemap_InvalidColumns_HasNoRows_AndReturnsEmpty()
    {
        var map = new Tilemap { Columns = 0, Tiles = [1, 2, 3] };
        Assert.Equal(0, map.Rows);
        Assert.Equal(-1, map.GetTile(0, 0));
    }

    [Fact]
    public void Tilemap_SetTile_InsideBounds_ChangesCellAndVersion()
    {
        var map = new Tilemap { Columns = 2, Tiles = [0, 0, 0, 0] };
        var v = map.Version;
        Assert.True(map.SetTile(1, 1, 9));
        Assert.Equal(9, map.GetTile(1, 1));
        Assert.Equal([0, 0, 0, 9], map.Tiles);
        Assert.NotEqual(v, map.Version);
    }

    [Fact]
    public void Tilemap_SetTile_GrowsColumns_KeepingCellsInPlace()
    {
        var map = new Tilemap { Columns = 3, Tiles = [0, 1, 2, 3, 4, 5] };
        Assert.True(map.SetTile(4, 0, 7));
        Assert.Equal(5, map.Columns);
        Assert.Equal(2, map.Rows);
        Assert.Equal(10, map.Tiles.Length);
        Assert.Equal([0, 1, 2, -1, 7, 3, 4, 5, -1, -1], map.Tiles);
        Assert.Equal(4, map.GetTile(1, 1));
    }

    [Fact]
    public void Tilemap_SetTile_GrowsRows_AndPadsRaggedRow()
    {
        var map = new Tilemap { Columns = 3, Tiles = [0, 1, 2, 3] };
        Assert.True(map.SetTile(1, 3, 8));
        Assert.Equal(3, map.Columns);
        Assert.Equal(4, map.Rows);
        Assert.Equal(12, map.Tiles.Length);
        Assert.Equal(3, map.GetTile(0, 1));
        Assert.Equal(-1, map.GetTile(1, 1));
        Assert.Equal(8, map.GetTile(1, 3));
    }

    [Fact]
    public void Tilemap_SetTile_OnEmptyMap_CreatesCells()
    {
        var map = new Tilemap { Columns = 4 };
        Assert.True(map.SetTile(2, 1, 5));
        Assert.Equal(4, map.Columns);
        Assert.Equal(8, map.Tiles.Length);
        Assert.Equal(5, map.GetTile(2, 1));
    }

    [Fact]
    public void Tilemap_SetTile_RejectsNegativeCoordinates_AndClampsValues()
    {
        var map = new Tilemap { Columns = 2, Tiles = [0, 0] };
        Assert.False(map.SetTile(-1, 0, 1));
        Assert.False(map.SetTile(0, -1, 1));
        Assert.True(map.SetTile(0, 0, -50));
        Assert.Equal(-1, map.GetTile(0, 0));
    }

    [Fact]
    public void Tilemap_SetTile_RefusesToExceedLimits()
    {
        var map = new Tilemap { Columns = 2, Tiles = [0, 0] };
        Assert.False(map.SetTile(Tilemap.MaxColumns, 0, 1));
        Assert.False(map.SetTile(0, Tilemap.MaxCells, 1));
        Assert.Equal([0, 0], map.Tiles);
    }

    [Fact]
    public void Tilemap_FillClearResize()
    {
        var map = new Tilemap { Columns = 3, Tiles = Filled(6, -1) };
        map.Fill(4);
        Assert.All(map.Tiles, t => Assert.Equal(4, t));
        map.Clear();
        Assert.All(map.Tiles, t => Assert.Equal(-1, t));

        Assert.True(map.Fill(1, 1, 3, 2, 2)); // grows to 4 columns × 3 rows
        Assert.Equal(4, map.Columns);
        Assert.Equal(3, map.Rows);
        Assert.Equal(-1, map.GetTile(0, 1));
        Assert.Equal(2, map.GetTile(1, 1));
        Assert.Equal(2, map.GetTile(3, 2));

        Assert.True(map.Resize(2, 2));
        Assert.Equal([-1, -1, -1, 2], map.Tiles);
        Assert.False(map.Resize(0, 2));
        Assert.False(map.Fill(-1, 0, 1, 1, 0));
    }

    [Fact]
    public void Tilemap_Version_ChangesOnPropertyEdits()
    {
        var map = new Tilemap();
        int v = map.Version;
        map.Columns = 5; Assert.NotEqual(v, v = map.Version);
        map.CellSize = new Vector2(2, 2); Assert.NotEqual(v, v = map.Version);
        map.Tiles = [1]; Assert.NotEqual(v, v = map.Version);
        map.SolidTiles = [1]; Assert.NotEqual(v, v = map.Version);
        map.Solid = false; Assert.NotEqual(v, v = map.Version);
        map.MarkChanged(); Assert.NotEqual(v, map.Version);
        map.Tiles = null!;
        Assert.Empty(map.Tiles);
    }

    // ------------------------------------------------------------------------------------------------ coordinates

    [Fact]
    public void Tilemap_CellAndLocal_Conversions()
    {
        var map = new Tilemap { Columns = 4, CellSize = new Vector2(2, 0.5f) };
        AssertNear(new Vector2(5, -0.75f), map.CellToLocal(2, 1));
        AssertNear(new Vector2(4, -0.5f), map.CellCornerToLocal(2, 1));
        Assert.Equal((2, 1), map.LocalToCell(new Vector2(5, -0.75f)));
        Assert.Equal((0, 0), map.LocalToCell(new Vector2(0, 0)));            // top-left corner belongs to cell (0,0)
        Assert.Equal((0, 0), map.LocalToCell(new Vector2(1.99f, -0.49f)));
        Assert.Equal((1, 1), map.LocalToCell(new Vector2(2, -0.5f)));        // boundaries go right/down
        Assert.Equal((-1, -1), map.LocalToCell(new Vector2(-0.1f, 0.1f)));  // above-left of the map
        Assert.Equal((0, 0), map.LocalToCell(new Vector2(float.NaN, 0)));
    }

    [Fact]
    public void Tilemap_WorldConversions_ApplyTransformAndParents()
    {
        var (scene, obj, map) = MakeMap(4, Filled(8), new Vector3(10, 5, 0), new Vector3(2, 2, 1));
        AssertNear(new Vector2(13, 2), map.CellToWorld(scene, 1, 1));
        Assert.Equal((1, 1), map.WorldToCell(scene, new Vector2(13, 2)));
        Assert.Equal((0, 0), map.WorldToCell(scene, new Vector2(10.1f, 4.9f)));

        var parent = scene.CreateObject("Parent");
        parent.Transform!.Position = new Vector3(100, 0, 0);
        scene.SetParent(obj.Id, parent.Id);
        AssertNear(new Vector2(113, 2), map.CellToWorld(scene, 1, 1));
        Assert.Equal((1, 1), map.WorldToCell(scene, new Vector2(113, 2)));
    }

    [Fact]
    public void Tilemap_WorldConversions_HonourRotation()
    {
        var (scene, obj, map) = MakeMap(2, Filled(4));
        obj.Transform!.Rotation = new Vector3(0, 0, 90);
        // Local (0.5, -0.5) rotated 90° CCW -> (0.5, 0.5).
        AssertNear(new Vector2(0.5f, 0.5f), map.CellToWorld(scene, 0, 0));
        Assert.Equal((0, 0), map.WorldToCell(scene, new Vector2(0.5f, 0.5f)));
    }

    // -------------------------------------------------------------------------------------------------- rendering

    [Fact]
    public void Tilemap_Render_OneQuadPerNonEmptyTile_WithFramesAndCorners()
    {
        var (scene, obj, map) = MakeMap(2, [0, -1, 3, 4], new Vector3(1, 2, 0));
        map.Tileset = new AssetRef("tiles");
        map.Layer = 2;
        map.Order = 7;
        map.Color = Color.Parse("#FF0000");
        var queue = new RenderQueue2D();
        queue.Build(scene);

        Assert.Equal(3, queue.Sprites.Count);
        Assert.Equal([0, 3, 4], queue.Sprites.Select(s => s.Frame).ToArray());
        Assert.All(queue.Sprites, s =>
        {
            Assert.Equal("tiles", s.TextureId);
            Assert.Same(obj, s.Owner);
            Assert.Equal(2, s.Layer);
            Assert.Equal(7, s.Order);
            Assert.Equal("#FF0000", s.Color.ToHex());
        });

        var first = queue.Sprites[0]; // cell (0,0): x 1..2, y 1..2
        AssertNear(new Vector2(1, 1), first.C0);
        AssertNear(new Vector2(2, 1), first.C1);
        AssertNear(new Vector2(2, 2), first.C2);
        AssertNear(new Vector2(1, 2), first.C3);

        var last = queue.Sprites[2]; // cell (1,1): x 2..3, y 0..1
        AssertNear(new Vector2(2, 0), last.C0);
        AssertNear(new Vector2(3, 1), last.C2);
    }

    [Fact]
    public void Tilemap_Render_AppliesScaleAndCellSize()
    {
        var (scene, _, map) = MakeMap(1, [5], new Vector3(0, 0, 0), new Vector3(2, 3, 1));
        map.CellSize = new Vector2(0.5f, 1);
        var queue = new RenderQueue2D();
        queue.Build(scene);
        var s = Assert.Single(queue.Sprites);
        Assert.Null(s.TextureId);
        AssertNear(new Vector2(0, -3), s.C0);
        AssertNear(new Vector2(1, 0), s.C2);
    }

    [Fact]
    public void Tilemap_Render_SkipsInvisibleOrInvalidMaps()
    {
        var (scene, _, map) = MakeMap(2, [0, 0]);
        var queue = new RenderQueue2D();
        map.Visible = false;
        queue.Build(scene);
        Assert.Empty(queue.Sprites);
        map.Visible = true;
        map.CellSize = new Vector2(0, 1);
        queue.Build(scene);
        Assert.Empty(queue.Sprites);
        map.CellSize = Vector2.One;
        map.Columns = 0;
        queue.Build(scene);
        Assert.Empty(queue.Sprites);
    }

    [Fact]
    public void Tilemap_Render_OnlyDrawsWhatIsInView()
    {
        var (scene, obj, map) = MakeMap(100, Filled(100 * 100, 1), new Vector3(-50, 50, 0));
        var queue = new RenderQueue2D { View = new Vector4(-4.5f, -2.5f, 4.5f, 2.5f) };
        queue.Build(scene);
        Assert.InRange(queue.Sprites.Count, 10 * 6, 12 * 8);
        Assert.All([new Vector2(-4.4f, -2.4f), new(4.4f, -2.4f), new(-4.4f, 2.4f), new(4.4f, 2.4f), new(0, 0)], p =>
            Assert.Contains(queue.Sprites, s => p.X >= s.C0.X && p.X <= s.C2.X && p.Y >= s.C0.Y && p.Y <= s.C2.Y));

        // Turned and stretched maps must not lose tiles at the corners of the view.
        obj.Transform!.Rotation = new Vector3(0, 0, 30);
        obj.Transform.Scale = new Vector3(0.5f, 0.8f, 1);
        obj.Transform.Position = new Vector3(-30, 10, 0);
        queue.Build(scene);
        var seen = queue.Sprites.Where(s => InView(s.C0) || InView(s.C2)).Count();
        queue.View = null;
        queue.Build(scene);
        Assert.Equal(queue.Sprites.Count(s => InView(s.C0) || InView(s.C2)), seen);
        Assert.Equal(100 * 100, queue.Sprites.Count);

        static bool InView(Vector2 p) => MathF.Abs(p.X) < 4.5f && MathF.Abs(p.Y) < 2.5f;
    }

    [Fact]
    public void Tilemap_Render_DoesNotAllocatePerTile()
    {
        var (scene, obj, map) = MakeMap(64, Filled(64 * 64, 1));
        var queue = new RenderQueue2D();
        map.CollectSprites(scene, obj, queue); // warm up (queue growth)
        queue.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 5; i++)
        {
            queue.Clear();
            map.CollectSprites(scene, obj, queue);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(4096, queue.Sprites.Count);
        Assert.True(allocated < 1024, $"CollectSprites allocated {allocated} bytes");
    }

    // -------------------------------------------------------------------------------------------------- colliders

    [Fact]
    public void Colliders_FilledRectangle_MergesIntoOneBox()
    {
        var (scene, _, map) = MakeMap(10, Filled(30));
        var rect = Assert.Single(map.ColliderRects);
        Assert.Equal(new TileRect(0, 0, 10, 3), rect);

        var boxes = new List<StaticCollider2D>();
        map.GetStaticColliders(scene, boxes);
        var box = Assert.Single(boxes);
        AssertNear(new Vector2(5, -1.5f), box.Center);
        AssertNear(new Vector2(10, 3), box.Size);
        Assert.Same(map, box.Owner);
        Assert.False(box.IsTrigger);
    }

    [Fact]
    public void Colliders_LShape_MergesIntoTwoBoxes()
    {
        // X . . . .
        // X . . . .
        // X . . . .
        // X X X X X
        var tiles = new int[]
        {
            0, -1, -1, -1, -1,
            0, -1, -1, -1, -1,
            0, -1, -1, -1, -1,
            0, 0, 0, 0, 0,
        };
        var (scene, _, map) = MakeMap(5, tiles);
        Assert.Equal([new TileRect(0, 0, 1, 3), new TileRect(0, 3, 5, 1)], map.ColliderRects.ToArray());
        var boxes = new List<StaticCollider2D>();
        map.GetStaticColliders(scene, boxes);
        Assert.Equal(2, boxes.Count);
        AssertNear(new Vector2(0.5f, -1.5f), boxes[0].Center);
        AssertNear(new Vector2(1, 3), boxes[0].Size);
        AssertNear(new Vector2(2.5f, -3.5f), boxes[1].Center);
        AssertNear(new Vector2(5, 1), boxes[1].Size);
    }

    [Fact]
    public void Colliders_FarFewerBoxesThanTiles_ForTypicalLevel()
    {
        // 40×12 level: ground (3 rows), two platforms and a wall.
        var map = new Tilemap { Columns = 40, Tiles = Filled(40 * 12, -1) };
        map.Fill(0, 9, 40, 3, 1);
        map.Fill(5, 5, 8, 1, 2);
        map.Fill(20, 3, 6, 1, 2);
        map.Fill(35, 0, 2, 9, 3);
        int solidCells = map.Tiles.Count(t => t >= 0);
        Assert.Equal(4, map.ColliderRects.Count);
        Assert.True(solidCells > 100);
    }

    [Fact]
    public void Colliders_SolidTilesFilter_OnlyListedIndicesAreSolid()
    {
        var (_, _, map) = MakeMap(4, [1, 1, 2, 2, 1, 1, 2, 2]);
        map.SolidTiles = [2];
        Assert.Equal([new TileRect(2, 0, 2, 2)], map.ColliderRects.ToArray());
        Assert.True(map.IsSolidTile(2));
        Assert.False(map.IsSolidTile(1));
        Assert.False(map.IsSolidTile(-1));

        map.SolidTiles = [];
        Assert.Equal([new TileRect(0, 0, 4, 2)], map.ColliderRects.ToArray());
    }

    [Fact]
    public void Colliders_NotSolid_ProducesNothing()
    {
        var (scene, _, map) = MakeMap(3, Filled(9));
        map.Solid = false;
        var boxes = new List<StaticCollider2D>();
        map.GetStaticColliders(scene, boxes);
        Assert.Empty(boxes);
        Assert.Empty(map.ColliderRects);
    }

    [Fact]
    public void Colliders_ApplyWorldOffsetAndScale_IncludingParents()
    {
        var (scene, obj, map) = MakeMap(2, [0, -1, -1, -1], new Vector3(10, 20, 0), new Vector3(2, 3, 1));
        var boxes = new List<StaticCollider2D>();
        map.GetStaticColliders(scene, boxes);
        var box = Assert.Single(boxes);
        AssertNear(new Vector2(11, 18.5f), box.Center);
        AssertNear(new Vector2(2, 3), box.Size);

        var parent = scene.CreateObject("Root");
        parent.Transform!.Position = new Vector3(-10, 0, 0);
        scene.SetParent(obj.Id, parent.Id);
        boxes.Clear();
        map.GetStaticColliders(scene, boxes);
        AssertNear(new Vector2(1, 18.5f), boxes[0].Center);
    }

    [Fact]
    public void Colliders_NegativeScale_MirrorsBoxes()
    {
        var (scene, _, map) = MakeMap(2, [0, -1], scale: new Vector3(-1, 1, 1));
        var boxes = new List<StaticCollider2D>();
        map.GetStaticColliders(scene, boxes);
        AssertNear(new Vector2(-0.5f, -0.5f), boxes[0].Center);
        AssertNear(new Vector2(1, 1), boxes[0].Size);
    }

    [Fact]
    public void Colliders_CacheInvalidates_OnEditTransformAndSettings()
    {
        var (scene, obj, map) = MakeMap(3, Filled(3));
        var boxes = new List<StaticCollider2D>();
        map.GetStaticColliders(scene, boxes);
        AssertNear(new Vector2(1.5f, -0.5f), boxes[0].Center);

        map.SetTile(2, 0, -1);
        boxes.Clear(); map.GetStaticColliders(scene, boxes);
        AssertNear(new Vector2(2, 1), boxes[0].Size);

        obj.Transform!.Position = new Vector3(0, 10, 0);
        boxes.Clear(); map.GetStaticColliders(scene, boxes);
        AssertNear(new Vector2(1, 9.5f), boxes[0].Center);

        map.CellSize = new Vector2(2, 2);
        boxes.Clear(); map.GetStaticColliders(scene, boxes);
        AssertNear(new Vector2(4, 2), boxes[0].Size);

        map.IsTrigger = true;
        map.CollisionLayer = 5;
        boxes.Clear(); map.GetStaticColliders(scene, boxes);
        Assert.True(boxes[0].IsTrigger);
        Assert.Equal(5, boxes[0].Layer);

        map.Tiles[0] = -1; // in-place edit needs MarkChanged
        map.MarkChanged();
        boxes.Clear(); map.GetStaticColliders(scene, boxes);
        AssertNear(new Vector2(2, 2), boxes[0].Size);
    }

    [Fact]
    public void Colliders_CachedPath_DoesNotAllocate()
    {
        var (scene, _, map) = MakeMap(32, Enumerable.Range(0, 32 * 32).Select(i => (i / 32 + i % 32) % 3 == 0 ? 1 : -1).ToArray());
        var boxes = new List<StaticCollider2D>(4096);
        map.GetStaticColliders(scene, boxes);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            boxes.Clear();
            map.GetStaticColliders(scene, boxes);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 512, $"Cached GetStaticColliders allocated {allocated} bytes");
    }

    [Fact]
    public void ColliderBuilder_CoversExactlyTheSolidCells_WithoutOverlap()
    {
        var rng = new Random(1234);
        var builder = new TileColliderBuilder();
        var rects = new List<TileRect>();
        for (int iter = 0; iter < 50; iter++)
        {
            int cols = rng.Next(1, 20), rows = rng.Next(1, 20);
            var solid = new bool[cols * rows];
            for (int i = 0; i < solid.Length; i++) solid[i] = rng.NextDouble() < 0.6;
            builder.Build(solid, cols, rows, rects);

            var covered = new int[solid.Length];
            foreach (var r in rects)
            {
                Assert.True(r.Width >= 1 && r.Height >= 1);
                for (int y = r.Row; y < r.Row + r.Height; y++)
                for (int x = r.Column; x < r.Column + r.Width; x++)
                    covered[y * cols + x]++;
            }
            for (int i = 0; i < solid.Length; i++)
                Assert.Equal(solid[i] ? 1 : 0, covered[i]);
            Assert.True(rects.Count <= solid.Count(s => s));
        }
    }

    [Fact]
    public void ColliderBuilder_HandlesEmptyAndShortInput()
    {
        var builder = new TileColliderBuilder();
        var rects = new List<TileRect> { new(0, 0, 1, 1) };
        builder.Build([], 0, 0, rects);
        Assert.Empty(rects);
        builder.Build([true, true, true], 2, 2, rects); // second row incomplete
        Assert.Equal([new TileRect(0, 0, 2, 1), new TileRect(0, 1, 1, 1)], rects.ToArray());
    }

    // -------------------------------------------------------------------------------------------------- serialization

    [Fact]
    public void Serialization_RoundTripsTilemap_WithTilesOnOneLine()
    {
        ComponentRegistry.Default.Register<Tilemap>();
        var (scene, _, map) = MakeMap(3, [0, 1, -1, 2, -1, 5]);
        map.Tileset = new AssetRef("terrain");
        map.CellSize = new Vector2(0.5f, 0.5f);
        map.SolidTiles = [0, 2];
        map.IsTrigger = true;
        map.CollisionLayer = 3;
        map.Layer = -1;
        map.Order = 4;
        map.Color = Color.Parse("#80FF8080");

        var serializer = new SceneSerializer();
        var text = serializer.Serialize(scene);
        Assert.Contains("\"tiles\": [0, 1, -1, 2, -1, 5]", text);
        Assert.Contains("\"type\": \"Tilemap\"", text);

        var issues = new IssueList();
        var loaded = serializer.Deserialize(text, issues);
        Assertions.NoErrors(issues.Items);
        var m2 = loaded!.FindByName("Map")!.GetComponent<Tilemap>()!;
        Assert.Equal(map.Tiles, m2.Tiles);
        Assert.Equal(3, m2.Columns);
        Assert.Equal("terrain", m2.Tileset.Id);
        Assert.Equal(new Vector2(0.5f, 0.5f), m2.CellSize);
        Assert.Equal([0, 2], m2.SolidTiles);
        Assert.True(m2.IsTrigger);
        Assert.Equal(3, m2.CollisionLayer);
        Assert.Equal(-1, m2.Layer);
        Assert.Equal(4, m2.Order);
        Assert.Equal("#80FF8080", m2.Color.ToHex());
        Assert.True(m2.Solid);
    }

    [Fact]
    public void Serialization_ReportsNonIntegerTiles()
    {
        ComponentRegistry.Default.Register<Tilemap>();
        var json = """
        { "formatVersion": 1, "id": "s", "name": "S", "objects": [
          { "id": "map", "components": [ { "type": "Transform" },
            { "type": "Tilemap", "columns": 2, "tiles": [0, 1.5, "x", 2] } ] } ] }
        """;
        var issues = new IssueList();
        var scene = new SceneSerializer().Deserialize(json, issues);
        var issue = Assertions.HasIssue(issues.Items, IssueCodes.WrongType);
        Assert.Equal("objects[0].components[1].tiles", issue.JsonPath);
        Assert.NotNull(scene!.Find("map")!.GetComponent<Tilemap>());
    }

    // -------------------------------------------------------------------------------------------------- validation

    private static IssueList Validate(Scene scene, AssetDatabase? assets = null, ImageSizeProvider? sizes = null)
    {
        var issues = new IssueList { CurrentFile = "Scenes/Main.scene.json" };
        Tilemap2DValidation.Validate(scene, issues, assets, sizes);
        return issues;
    }

    [Fact]
    public void Validation_ValidMap_HasNoIssues()
    {
        var (scene, _, _) = MakeMap(3, [0, 1, -1, 2, 2, 2]);
        Assert.Empty(Validate(scene).Items);
    }

    [Fact]
    public void Validation_InvalidColumns()
    {
        var (scene, _, _) = MakeMap(0, [0, 1]);
        var issue = Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.InvalidColumns);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal("objects[0].components[1].columns", issue.JsonPath);
        Assert.Equal("Scenes/Main.scene.json", issue.File);
        Assert.NotNull(issue.Hint);
    }

    [Fact]
    public void Validation_RaggedTiles_IsWarning()
    {
        var (scene, _, _) = MakeMap(4, [0, 0, 0, 0, 0]);
        var issue = Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.RaggedTiles);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("Add 3 more", issue.Hint);
    }

    [Fact]
    public void Validation_TileValuesBelowMinusOne()
    {
        var (scene, _, _) = MakeMap(2, [0, -1, -7, -2]);
        var issue = Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.InvalidTileValue);
        Assert.Equal("objects[0].components[1].tiles[2]", issue.JsonPath);
        Assert.Contains("2 tile value(s)", issue.Message);
        Assert.Contains("column 0, row 1", issue.Message);
    }

    [Fact]
    public void Validation_InvalidCellSize()
    {
        var (scene, _, map) = MakeMap(1, [0]);
        map.CellSize = new Vector2(1, -2);
        Assert.Equal(IssueSeverity.Error, Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.InvalidCellSize).Severity);
    }

    [Fact]
    public void Validation_MapTooLarge()
    {
        var (scene, _, _) = MakeMap(1024, new int[Tilemap.MaxCells + 1024]);
        Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.MapTooLarge);
        var (scene2, _, _) = MakeMap(Tilemap.MaxColumns + 1, [0]);
        Assertions.HasIssue(Validate(scene2).Items, TilemapIssueCodes.MapTooLarge);
    }

    [Fact]
    public void Validation_NegativeSolidTiles_IsWarning()
    {
        var (scene, _, map) = MakeMap(1, [0]);
        map.SolidTiles = [0, -1];
        var issue = Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.InvalidSolidTiles);
        Assert.Equal("objects[0].components[1].solidTiles[1]", issue.JsonPath);
    }

    [Fact]
    public void Validation_RotatedSolidMap_Warns_UnlessNotSolid()
    {
        var (scene, obj, map) = MakeMap(1, [0]);
        obj.Transform!.Rotation = new Vector3(0, 0, 30);
        Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.RotatedColliders);
        map.Solid = false;
        Assert.DoesNotContain(Validate(scene).Items, i => i.Code == TilemapIssueCodes.RotatedColliders);
    }

    private static AssetDatabase TilesetProject(TempDir dir, bool sliced)
    {
        dir.File("Assets/terrain.png", "not really a png");
        dir.File("Assets/terrain.png.meta", sliced
            ? """{ "formatVersion": 1, "id": "terrain", "type": "Texture", "slice": { "width": 16, "height": 16 } }"""
            : """{ "formatVersion": 1, "id": "terrain", "type": "Texture" }""");
        dir.File("Assets/sound.wav", "x");
        dir.File("Assets/sound.wav.meta", """{ "formatVersion": 1, "id": "sound", "type": "Audio" }""");
        var db = new AssetDatabase(dir.Path);
        var issues = new IssueList();
        db.Refresh(issues, createMissingMeta: false);
        Assertions.NoErrors(issues.Items);
        return db;
    }

    [Fact]
    public void Validation_TilesetNotSliced_IsError()
    {
        using var dir = new TempDir();
        var db = TilesetProject(dir, sliced: false);
        var (scene, _, map) = MakeMap(2, [0, 1]);
        map.Tileset = new AssetRef("terrain");
        var issue = Assertions.HasIssue(Validate(scene, db).Items, TilemapIssueCodes.TilesetNotSpriteSheet);
        Assert.Equal("objects[0].components[1].tileset", issue.JsonPath);
        Assert.Contains("terrain.png.meta", issue.Hint);
    }

    [Fact]
    public void Validation_SlicedTileset_MissingOrWrongTypeAsset_NotRepeated()
    {
        using var dir = new TempDir();
        var db = TilesetProject(dir, sliced: true);
        var (scene, _, map) = MakeMap(2, [0, 1]);
        map.Tileset = new AssetRef("terrain");
        Assert.Empty(Validate(scene, db).Items);
        map.Tileset = new AssetRef("missing");
        Assert.Empty(Validate(scene, db).Items);
        map.Tileset = new AssetRef("sound");
        Assert.Empty(Validate(scene, db).Items);
    }

    [Fact]
    public void Validation_FrameBounds_UseImageSizeProvider()
    {
        using var dir = new TempDir();
        var db = TilesetProject(dir, sliced: true);
        var (scene, _, map) = MakeMap(3, [0, 7, 8]); // 64×32 px / 16 px = 4×2 = 8 frames → 8 is out of range
        map.Tileset = new AssetRef("terrain");
        static bool Size64x32(string path, out int w, out int h) { w = 64; h = 32; return true; }
        var issue = Assertions.HasIssue(Validate(scene, db, Size64x32).Items, TilemapIssueCodes.TileFrameOutOfRange);
        Assert.Equal("objects[0].components[1].tiles[2]", issue.JsonPath);
        Assert.Contains("8 frame(s)", issue.Message);

        map.Tiles = [0, 7, 1];
        Assert.Empty(Validate(scene, db, Size64x32).Items);

        static bool Unreadable(string path, out int w, out int h) { w = h = 0; return false; }
        Assert.Equal(IssueSeverity.Warning, Assertions.HasIssue(Validate(scene, db, Unreadable).Items, TilemapIssueCodes.TextureSizeUnknown).Severity);

        static bool Throws(string path, out int w, out int h) => throw new IOException("boom");
        Assertions.HasIssue(Validate(scene, db, Throws).Items, TilemapIssueCodes.TextureSizeUnknown);
    }

    [Fact]
    public void IssueCodes_AreUniqueAndInRange()
    {
        var codes = typeof(TilemapIssueCodes).GetFields().Select(f => (string)f.GetValue(null)!).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c =>
        {
            int n = int.Parse(c[2..]);
            Assert.InRange(n, 1651, 1699);
        });
    }
}
