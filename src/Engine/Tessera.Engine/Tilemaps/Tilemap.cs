using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.Tilemaps;

/// <summary>
/// A grid of tiles drawn from a sliced sprite sheet, with optional merged static colliders.
/// </summary>
/// <remarks>
/// <para><b>Layout.</b> <see cref="Tiles"/> is row-major and the FIRST ROW IS THE TOP ROW. A value of -1 is an empty
/// cell; 0 or more is a sprite-sheet frame index of <see cref="Tileset"/>. <see cref="Columns"/> is the map width in
/// cells; <see cref="Rows"/> is derived (an incomplete last row counts, its missing cells are empty).</para>
/// <para><b>Geometry.</b> The object's position is the map's TOP-LEFT corner. Cell (c, r) spans x in [c·w, (c+1)·w] and
/// y in [-(r+1)·h, -r·h] in local space, where (w, h) = <see cref="CellSize"/>. Rendering uses the full world matrix
/// (translation, rotation, scale); colliders use translation and scale only (physics boxes are axis-aligned).</para>
/// <para><b>Editing.</b> Use <see cref="SetTile"/>, <see cref="Fill(int)"/>, <see cref="Clear"/> or <see cref="Resize"/>;
/// they bump <see cref="Version"/>, which invalidates the collider cache. If you modify the <see cref="Tiles"/> array in
/// place, call <see cref="MarkChanged"/> afterwards.</para>
/// </remarks>
[ComponentInfo("Tilemap", Category = "2D",
    Description = "Grid of tiles from a sliced sprite sheet. 'tiles' is row-major with the FIRST ROW AT THE TOP; -1 = empty, 0+ = sprite-sheet frame. The object's position is the map's top-left corner. Solid tiles generate merged static colliders.")]
public sealed class Tilemap : Component, ISpriteSource2D, IStaticColliderProvider2D
{
    /// <summary>Largest supported map width in cells.</summary>
    public const int MaxColumns = 4096;

    /// <summary>Largest supported number of cells (tiles array length). 1024×1024.</summary>
    public const int MaxCells = 1024 * 1024;

    private int _columns = 16;
    private Vector2 _cellSize = Vector2.One;
    private int[] _tiles = [];
    private bool _solid = true;
    private int[] _solidTiles = [];
    private bool _isTrigger;
    private int _collisionLayer;

    // ---- collider cache (runtime only) ----
    private readonly TileColliderBuilder _builder = new();
    private readonly List<TileRect> _rects = new(16);
    private readonly HashSet<int> _solidSet = [];
    private bool[] _solidMask = [];
    private int _rectsVersion = -1;
    private readonly List<StaticCollider2D> _worldBoxes = new(16);
    private int _boxesVersion = -1;
    private float _boxTx, _boxTy, _boxSx, _boxSy;
    private bool _boxTrigger;
    private int _boxLayer;

    // ------------------------------------------------------------------------------------------------ properties

    /// <summary>Texture asset used as the tile palette. It must be sliced ("slice" in its .meta); tile values are frame indices. Null draws solid squares.</summary>
    [Property("Sliced sprite-sheet texture used as the tile palette; tile values are its frame indices. Null draws solid squares in 'color'.", AssetType = AssetType.Texture)]
    public AssetRef Tileset { get; set; }

    /// <summary>Map width in cells (&gt;= 1). Changing it re-interprets <see cref="Tiles"/>; use <see cref="Resize"/> to keep cells in place.</summary>
    [Property("Map width in cells (>= 1). 'tiles' is split into rows of this length.")]
    public int Columns
    {
        get => _columns;
        set { if (_columns != value) { _columns = value; MarkChanged(); } }
    }

    /// <summary>Size of one cell in local units (default 1×1).</summary>
    [Property("Size of one cell in local units. Both components must be positive.")]
    public Vector2 CellSize
    {
        get => _cellSize;
        set { if (_cellSize != value) { _cellSize = value; MarkChanged(); } }
    }

    /// <summary>Row-major tile indices, first row = top row. -1 = empty. Never null.</summary>
    [Property("Row-major tile indices, FIRST ROW = TOP ROW. -1 = empty, 0+ = sprite-sheet frame index. Length should be columns × rows.")]
    public int[] Tiles
    {
        get => _tiles;
        set { _tiles = value ?? []; MarkChanged(); }
    }

    /// <summary>Tint multiplied with every tile.</summary>
    [Property("Tint color multiplied with every tile.")]
    public Color Color { get; set; } = Color.White;

    /// <summary>Sorting layer (higher draws on top).</summary>
    [Property("Sorting layer. Higher layers draw on top.")]
    public int Layer { get; set; }

    /// <summary>Order within the sorting layer.</summary>
    [Property("Order within the layer. Higher draws on top.")]
    public int Order { get; set; }

    /// <summary>Whether solid cells generate static colliders.</summary>
    [Property("Generate static colliders for solid tiles (merged into large boxes).")]
    public bool Solid
    {
        get => _solid;
        set { if (_solid != value) { _solid = value; MarkChanged(); } }
    }

    /// <summary>Tile indices that are solid. Empty = every non-empty tile is solid.</summary>
    [Property("Tile indices that are solid. Empty = every non-empty tile is solid.")]
    public int[] SolidTiles
    {
        get => _solidTiles;
        set { _solidTiles = value ?? []; MarkChanged(); }
    }

    /// <summary>Whether generated colliders are triggers (overlap callbacks only, no blocking).</summary>
    [Property("Generated colliders are triggers (OnTrigger callbacks, no blocking).")]
    public bool IsTrigger
    {
        get => _isTrigger;
        set => _isTrigger = value;
    }

    /// <summary>Physics collision layer (0-31) of the generated colliders.</summary>
    [Property("Physics collision layer 0-31 of the generated colliders.", Min = 0, Max = 31)]
    public int CollisionLayer
    {
        get => _collisionLayer;
        set => _collisionLayer = value;
    }

    /// <summary>Whether the tiles are drawn. Colliders are unaffected.</summary>
    [Property("Whether the tiles are drawn (colliders are unaffected).")]
    public bool Visible { get; set; } = true;

    // ---------------------------------------------------------------------------------------------- runtime state

    /// <summary>Incremented on every edit through this API (and when layout-relevant properties change). Not serialized.</summary>
    public int Version { get; private set; }

    /// <summary>Number of rows: ceil(tiles.Length / columns); 0 when columns &lt; 1.</summary>
    public int Rows => _columns < 1 ? 0 : (int)(((long)_tiles.Length + _columns - 1) / _columns);

    /// <summary>Marks the map as modified (call after editing <see cref="Tiles"/> in place).</summary>
    public void MarkChanged() => Version++;

    // ------------------------------------------------------------------------------------------------ tile access

    /// <summary>True when (column, row) is inside the current map bounds.</summary>
    public bool InBounds(int column, int row) => _columns >= 1 && column >= 0 && column < _columns && row >= 0 && row < Rows;

    /// <summary>Tile at (column, row), or -1 when outside the map or past the end of an incomplete last row.</summary>
    public int GetTile(int column, int row)
    {
        if (_columns < 1 || column < 0 || column >= _columns || row < 0) return -1;
        long i = (long)row * _columns + column;
        return i < _tiles.Length ? _tiles[i] : -1;
    }

    /// <summary>
    /// Sets the tile at (column, row). The map grows as needed: a column past the right edge widens every row (existing
    /// cells keep their (column, row) position), a row past the bottom appends empty rows. Values below -1 are stored
    /// as -1. Returns false (and logs) for negative coordinates or when growing would exceed <see cref="MaxCells"/>.
    /// </summary>
    public bool SetTile(int column, int row, int value)
    {
        if (column < 0 || row < 0)
        {
            Log.Warn("tilemap", $"Tilemap.SetTile({column}, {row}) ignored on '{GameObject?.Name}': coordinates must be >= 0 (row 0 is the top row).");
            return false;
        }
        if (value < -1) value = -1;
        if (!EnsureSize(Math.Max(column + 1, Math.Max(_columns, 1)), Math.Max(row + 1, Rows))) return false;
        _tiles[row * _columns + column] = value;
        MarkChanged();
        return true;
    }

    /// <summary>
    /// Resizes the map to <paramref name="columns"/> × <paramref name="rows"/>, keeping every cell at its (column, row)
    /// position; new cells are empty, cells outside the new bounds are dropped. Returns false (and logs) when the size is
    /// invalid or exceeds the limits.
    /// </summary>
    public bool Resize(int columns, int rows)
    {
        if (columns < 1 || rows < 0 || columns > MaxColumns || (long)columns * rows > MaxCells)
        {
            Log.Warn("tilemap", $"Tilemap.Resize({columns}, {rows}) ignored on '{GameObject?.Name}': columns must be 1..{MaxColumns} and columns × rows at most {MaxCells}.");
            return false;
        }
        int oldCols = Math.Max(_columns, 1);
        var next = new int[columns * rows];
        Array.Fill(next, -1);
        if (_columns >= 1)
        {
            int oldRows = Rows;
            int copyCols = Math.Min(columns, oldCols);
            for (int r = 0; r < Math.Min(rows, oldRows); r++)
            for (int c = 0; c < copyCols; c++)
            {
                long src = (long)r * oldCols + c;
                if (src < _tiles.Length) next[r * columns + c] = _tiles[src];
            }
        }
        _tiles = next;
        _columns = columns;
        MarkChanged();
        return true;
    }

    /// <summary>Sets every existing cell to <paramref name="value"/> (values below -1 become -1).</summary>
    public void Fill(int value)
    {
        Array.Fill(_tiles, Math.Max(-1, value));
        MarkChanged();
    }

    /// <summary>
    /// Sets a rectangle of cells (top-left (column, row), size width × height) to <paramref name="value"/>, growing the map
    /// as needed. Returns false when the rectangle is invalid or the map would exceed its limits.
    /// </summary>
    public bool Fill(int column, int row, int width, int height, int value)
    {
        if (column < 0 || row < 0 || width < 0 || height < 0) return false;
        if (width == 0 || height == 0) return true;
        if (!EnsureSize(Math.Max(column + width, Math.Max(_columns, 1)), Math.Max(row + height, Rows))) return false;
        value = Math.Max(-1, value);
        for (int r = row; r < row + height; r++)
            Array.Fill(_tiles, value, r * _columns + column, width);
        MarkChanged();
        return true;
    }

    /// <summary>Empties every cell (keeps the map size).</summary>
    public void Clear() => Fill(-1);

    /// <summary>Grows (never shrinks) the map to at least columns × rows, padding the last row to full length.</summary>
    private bool EnsureSize(int columns, int rows)
    {
        if (columns > MaxColumns || (long)columns * rows > MaxCells)
        {
            Log.Warn("tilemap", $"Tilemap on '{GameObject?.Name}' cannot grow to {columns} × {rows} cells (max {MaxColumns} columns, {MaxCells} cells).");
            return false;
        }
        if (columns == _columns && _tiles.Length == columns * rows) return true;
        if (columns == _columns && _tiles.Length < columns * rows)
        {
            int old = _tiles.Length;
            Array.Resize(ref _tiles, columns * rows);
            Array.Fill(_tiles, -1, old, _tiles.Length - old);
            return true;
        }
        return Resize(columns, Math.Max(rows, Rows));
    }

    // ------------------------------------------------------------------------------------------------ coordinates

    /// <summary>Local-space center of cell (column, row). Works for cells outside the map too.</summary>
    public Vector2 CellToLocal(int column, int row) => new((column + 0.5f) * _cellSize.X, -(row + 0.5f) * _cellSize.Y);

    /// <summary>Local-space top-left corner of cell (column, row).</summary>
    public Vector2 CellCornerToLocal(int column, int row) => new(column * _cellSize.X, -row * _cellSize.Y);

    /// <summary>
    /// Cell containing a local-space point. May be outside the map (negative or past the edge); check with
    /// <see cref="InBounds"/>. Points exactly on a boundary belong to the cell to the right / below. Returns (0, 0) for
    /// an invalid cell size.
    /// </summary>
    public (int Column, int Row) LocalToCell(Vector2 local)
    {
        if (!(_cellSize.X > 0) || !(_cellSize.Y > 0) || !float.IsFinite(local.X) || !float.IsFinite(local.Y)) return (0, 0);
        return (FloorToInt(local.X / _cellSize.X), FloorToInt(-local.Y / _cellSize.Y));
    }

    /// <summary>World-space center of cell (column, row), using the object's full world matrix (rotation included).</summary>
    public Vector2 CellToWorld(Scene scene, int column, int row)
    {
        var m = WorldMatrix(scene);
        return Vector2.Transform(CellToLocal(column, row), m);
    }

    /// <summary>Cell under a world-space point, using the inverse of the object's full world matrix.</summary>
    public (int Column, int Row) WorldToCell(Scene scene, Vector2 world)
    {
        var m = WorldMatrix(scene);
        if (!Matrix4x4.Invert(m, out var inv)) return (0, 0);
        return LocalToCell(Vector2.Transform(world, inv));
    }

    private static int FloorToInt(float f)
    {
        var d = MathF.Floor(f);
        return d >= int.MaxValue ? int.MaxValue : d <= int.MinValue ? int.MinValue : (int)d;
    }

    private Matrix4x4 WorldMatrix(Scene? scene) =>
        GameObject is null ? Matrix4x4.Identity
        : scene is not null ? scene.GetWorldMatrix(GameObject)
        : GameObject.Transform?.LocalMatrix ?? Matrix4x4.Identity;

    private bool LayoutValid => _columns >= 1 && _cellSize.X > 0 && _cellSize.Y > 0 && float.IsFinite(_cellSize.X) && float.IsFinite(_cellSize.Y);

    // -------------------------------------------------------------------------------------------------- rendering

    /// <inheritdoc />
    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (!Visible || !LayoutValid || _tiles.Length == 0) return;
        var m = scene.GetWorldMatrix(owner);
        // origin + c*ax + r*ay gives the top-left corner of cell (c, r) in world space; no per-tile matrix work.
        var origin = new Vector2(m.M41, m.M42);
        var ax = new Vector2(_cellSize.X * m.M11, _cellSize.X * m.M12);
        var down = new Vector2(-_cellSize.Y * m.M21, -_cellSize.Y * m.M22); // one cell down (local -y)
        var textureId = Tileset.IsEmpty ? null : Tileset.Id;
        var tiles = _tiles;
        int cols = _columns;
        var (left, top, right, bottom) = VisibleCells(queue.View, m, cols, (tiles.Length + cols - 1) / cols);
        for (int r = top; r < bottom; r++)
        for (int c = left; c < right; c++)
        {
            int i = r * cols + c;
            if (i >= tiles.Length) return;
            int t = tiles[i];
            if (t < 0) continue;
            var topLeft = origin + c * ax + r * down;
            var topRight = topLeft + ax;
            var bottomLeft = topLeft + down;
            var bottomRight = bottomLeft + ax;
            queue.Add(new SpriteDraw
            {
                TextureId = textureId, Frame = t, C0 = bottomLeft, C1 = bottomRight, C2 = topRight, C3 = topLeft,
                Color = Color, Layer = Layer, Order = Order, Owner = owner,
            });
        }
    }

    /// <summary>The columns and rows that can be in view (right and bottom are exclusive), so large maps only cost what is seen.</summary>
    private (int Left, int Top, int Right, int Bottom) VisibleCells(Vector4? view, in Matrix4x4 world, int cols, int rows)
    {
        if (view is not { } v || !Matrix4x4.Invert(world, out var inverse)) return (0, 0, cols, rows);
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < 4; i++)
        {
            var p = Vector3.Transform(new Vector3((i & 1) == 0 ? v.X : v.Z, (i & 2) == 0 ? v.Y : v.W, 0), inverse);
            var at = new Vector2(p.X / _cellSize.X, -p.Y / _cellSize.Y);
            (min, max) = (Vector2.Min(min, at), Vector2.Max(max, at));
        }
        if (!float.IsFinite(min.X + min.Y + max.X + max.Y)) return (0, 0, cols, rows);
        return ((int)Math.Clamp(MathF.Floor(min.X), 0, cols), (int)Math.Clamp(MathF.Floor(min.Y), 0, rows),
            (int)Math.Clamp(MathF.Floor(max.X) + 1, 0, cols), (int)Math.Clamp(MathF.Floor(max.Y) + 1, 0, rows));
    }

    // -------------------------------------------------------------------------------------------------- colliders

    /// <summary>Whether a tile value counts as solid (non-empty and, when <see cref="SolidTiles"/> is set, listed there).</summary>
    public bool IsSolidTile(int tile)
    {
        if (tile < 0) return false;
        if (_solidTiles.Length == 0) return true;
        foreach (var s in _solidTiles) if (s == tile) return true;
        return false;
    }

    /// <summary>
    /// Merged solid rectangles in cell coordinates (row 0 = top). Rebuilt lazily when <see cref="Version"/> changes.
    /// Empty when <see cref="Solid"/> is false or the layout is invalid.
    /// </summary>
    public IReadOnlyList<TileRect> ColliderRects
    {
        get { EnsureRects(); return _rects; }
    }

    private void EnsureRects()
    {
        if (_rectsVersion == Version) return;
        _rectsVersion = Version;
        _rects.Clear();
        if (!_solid || _columns < 1 || _tiles.Length == 0) return;

        if (_solidMask.Length < _tiles.Length) _solidMask = new bool[_tiles.Length];
        _solidSet.Clear();
        foreach (var s in _solidTiles) _solidSet.Add(s);
        bool all = _solidTiles.Length == 0;
        for (int i = 0; i < _tiles.Length; i++)
        {
            int t = _tiles[i];
            _solidMask[i] = t >= 0 && (all || _solidSet.Contains(t));
        }
        _builder.Build(_solidMask.AsSpan(0, _tiles.Length), _columns, Rows, _rects);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Boxes are axis-aligned: the object's world translation and scale are applied, rotation is ignored. The result is
    /// cached and only recomputed when the tiles, cell size, solidity settings or the world transform change.
    /// </remarks>
    public void GetStaticColliders(Scene scene, List<StaticCollider2D> output)
    {
        if (!_solid || !LayoutValid || _tiles.Length == 0 || GameObject is null) return;
        var m = scene.GetWorldMatrix(GameObject);
        float sx = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        float sy = MathF.Sqrt(m.M21 * m.M21 + m.M22 * m.M22);
        if (m.M11 < 0) sx = -sx;
        if (m.M22 < 0) sy = -sy;
        float tx = m.M41, ty = m.M42;
        if (!float.IsFinite(sx) || !float.IsFinite(sy) || !float.IsFinite(tx) || !float.IsFinite(ty)) return;

        if (_boxesVersion != Version || tx != _boxTx || ty != _boxTy || sx != _boxSx || sy != _boxSy
            || _boxTrigger != _isTrigger || _boxLayer != _collisionLayer)
        {
            EnsureRects();
            _worldBoxes.Clear();
            float w = _cellSize.X, h = _cellSize.Y;
            foreach (var r in _rects)
            {
                float cx = (r.Column + r.Width * 0.5f) * w;
                float cy = -(r.Row + r.Height * 0.5f) * h;
                var center = new Vector2(tx + cx * sx, ty + cy * sy);
                var size = new Vector2(MathF.Abs(r.Width * w * sx), MathF.Abs(r.Height * h * sy));
                _worldBoxes.Add(new StaticCollider2D(center, size, this, _isTrigger, _collisionLayer));
            }
            _boxesVersion = Version;
            (_boxTx, _boxTy, _boxSx, _boxSy, _boxTrigger, _boxLayer) = (tx, ty, sx, sy, _isTrigger, _collisionLayer);
        }
        output.AddRange(_worldBoxes);
    }
}
