using Tessera.AssetManagement;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Tilemaps;

/// <summary>
/// Reads the pixel size of an image file. Matches the shape of <c>Tessera.AssetManagement.ImageInfo.TryGetSize</c>, so
/// that method group can be passed directly. Must not throw; returns false when the size cannot be read.
/// </summary>
/// <param name="fullPath">Absolute path of the image file (inside the project).</param>
/// <param name="width">Width in pixels.</param>
/// <param name="height">Height in pixels.</param>
public delegate bool ImageSizeProvider(string fullPath, out int width, out int height);

/// <summary>
/// Validation of <see cref="Tilemap"/> components in a scene. Reports layout problems (columns, tile array, cell size,
/// limits), tileset problems (not sliced, frame indices past the end of the sheet) and collider caveats (rotation).
/// Missing/wrong-type tileset assets are reported by <see cref="ProjectValidator.CheckAssetReferences"/> (TS1301/TS1302)
/// and are not repeated here.
/// </summary>
public static class Tilemap2DValidation
{
    /// <summary>
    /// Validates every Tilemap in <paramref name="scene"/>. JSON paths use the scene's object/component order
    /// ("objects[i].components[j].tiles"), which matches the file when the scene was loaded from disk. Set
    /// <see cref="IssueList.CurrentFile"/> before calling.
    /// </summary>
    /// <param name="scene">Scene to check.</param>
    /// <param name="issues">Receives the issues.</param>
    /// <param name="assets">Optional asset database for tileset checks (slice, frame count).</param>
    /// <param name="imageSize">Optional image size reader; when given, tile indices are checked against the sheet's frame count.</param>
    public static void Validate(Scene scene, IssueList issues, AssetDatabase? assets = null, ImageSizeProvider? imageSize = null)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int j = 0; j < o.Components.Count; j++)
                if (o.Components[j] is Tilemap map)
                    ValidateTilemap(scene, map, Serialization.JsonPaths.Component(scene, i, j), issues, assets, imageSize);
        }
    }

    /// <summary>Validates one tilemap. <paramref name="path"/> is the component's JSON path.</summary>
    public static void ValidateTilemap(Scene? scene, Tilemap map, string path, IssueList issues, AssetDatabase? assets = null, ImageSizeProvider? imageSize = null)
    {
        var name = map.GameObject?.Name ?? "?";
        var tiles = map.Tiles;

        if (map.Columns < 1)
            issues.Error(TilemapIssueCodes.InvalidColumns, $"Tilemap on '{name}' has \"columns\": {map.Columns}; it must be at least 1.", $"{path}.columns",
                tiles.Length > 0 ? $"Set \"columns\" to the map width in cells (e.g. {Math.Max(1, (int)Math.Sqrt(tiles.Length))} so that tiles.length is a multiple of it)." : "Set \"columns\" to the map width in cells, e.g. 16.");
        else if (map.Columns > Tilemap.MaxColumns || tiles.Length > Tilemap.MaxCells)
            issues.Error(TilemapIssueCodes.MapTooLarge,
                $"Tilemap on '{name}' is too large ({map.Columns} columns, {tiles.Length} cells); the limits are {Tilemap.MaxColumns} columns and {Tilemap.MaxCells} cells.",
                $"{path}.tiles", "Split the level into several Tilemap objects placed side by side (recommended: at most 256 × 256 cells each).");
        else if (tiles.Length % map.Columns != 0)
            issues.Warning(TilemapIssueCodes.RaggedTiles,
                $"Tilemap on '{name}' has {tiles.Length} tiles, which is not a multiple of \"columns\" ({map.Columns}); the last row is incomplete and its missing cells are empty.",
                $"{path}.tiles", $"Add {map.Columns - tiles.Length % map.Columns} more entries (-1 for empty) or remove {tiles.Length % map.Columns}.");

        var cs = map.CellSize;
        if (!(cs.X > 0) || !(cs.Y > 0) || !float.IsFinite(cs.X) || !float.IsFinite(cs.Y))
            issues.Error(TilemapIssueCodes.InvalidCellSize, $"Tilemap on '{name}' has \"cellSize\": [{cs.X}, {cs.Y}]; both values must be positive.", $"{path}.cellSize",
                "Use the cell size in world units, e.g. [1, 1].");

        int badCount = 0, firstBad = -1, maxTile = -1, maxIndex = -1;
        for (int k = 0; k < tiles.Length; k++)
        {
            int t = tiles[k];
            if (t < -1) { if (badCount++ == 0) firstBad = k; }
            else if (t > maxTile) { maxTile = t; maxIndex = k; }
        }
        if (badCount > 0)
            issues.Error(TilemapIssueCodes.InvalidTileValue,
                $"Tilemap on '{name}' has {badCount} tile value(s) below -1 (first: {tiles[firstBad]} at index {firstBad}, {Describe(map, firstBad)}).",
                $"{path}.tiles[{firstBad}]", "Use -1 for an empty cell or a sprite-sheet frame index (0 or more).");

        for (int k = 0; k < map.SolidTiles.Length; k++)
            if (map.SolidTiles[k] < 0)
            {
                issues.Warning(TilemapIssueCodes.InvalidSolidTiles, $"Tilemap on '{name}' lists {map.SolidTiles[k]} in \"solidTiles\"; negative values never match a tile.",
                    $"{path}.solidTiles[{k}]", "Remove it. \"solidTiles\" lists tile indices (0 or more); an empty list makes every non-empty tile solid.");
                break;
            }

        if (map.Solid && scene is not null && map.GameObject is { } go && go.Scene == scene)
        {
            var m = scene.GetWorldMatrix(go);
            if (MathF.Abs(m.M12) > 1e-4f || MathF.Abs(m.M21) > 1e-4f)
                issues.Warning(TilemapIssueCodes.RotatedColliders,
                    $"Solid Tilemap on '{name}' (or a parent) is rotated; tile colliders are axis-aligned and ignore rotation, so they will not match the drawn tiles.",
                    path, "Set the rotation of the tilemap and its parents to 0, or set \"solid\": false.");
        }

        if (assets is null || map.Tileset.IsEmpty || maxTile < 0) return;
        var entry = assets.Get(map.Tileset.Id);
        if (entry is null || entry.Type != AssetType.Texture) return; // reported as TS1301/TS1302 by the project validator
        if (!entry.Meta.IsSpriteSheet)
        {
            issues.Error(TilemapIssueCodes.TilesetNotSpriteSheet,
                $"Tilemap on '{name}' uses tileset '{entry.RelativePath}', which is not sliced into frames, so tile indices cannot select tiles.",
                $"{path}.tileset", $"Add \"slice\": {{ \"width\": <cell px>, \"height\": <cell px> }} to '{entry.RelativePath}.meta'.");
            return;
        }
        if (TryFrameCount(entry, imageSize, issues, $"{path}.tileset", out var frames) && maxTile >= frames)
            issues.Error(TilemapIssueCodes.TileFrameOutOfRange,
                $"Tilemap on '{name}' uses tile {maxTile} at index {maxIndex} ({Describe(map, maxIndex)}), but tileset '{entry.RelativePath}' has only {frames} frame(s) (0..{frames - 1}).",
                $"{path}.tiles[{maxIndex}]", "Use frame indices smaller than the frame count, or check the tileset's \"slice\" settings.");
    }

    /// <summary>
    /// Frame count of a sliced texture via <paramref name="imageSize"/>. Returns false without an issue when no provider is
    /// given, and false with a <see cref="TilemapIssueCodes.TextureSizeUnknown"/> warning when the size cannot be read.
    /// </summary>
    public static bool TryFrameCount(AssetEntry entry, ImageSizeProvider? imageSize, IssueList issues, string path, out int frames)
    {
        frames = 0;
        if (imageSize is null) return false;
        bool ok;
        int w = 0, h = 0;
        try { ok = imageSize(entry.FullPath, out w, out h); }
        catch (Exception) { ok = false; } // a misbehaving provider must not abort validation
        if (!ok || w <= 0 || h <= 0)
        {
            issues.Warning(TilemapIssueCodes.TextureSizeUnknown, $"Could not read the pixel size of '{entry.RelativePath}', so frame indices were not checked.", path,
                "Make sure the file is a valid PNG/JPEG/BMP/TGA image.");
            return false;
        }
        frames = SpriteSheet.FrameCount(entry.Meta, w, h);
        return true;
    }

    private static string Describe(Tilemap map, int index) =>
        map.Columns >= 1 ? $"column {index % map.Columns}, row {index / map.Columns}" : "unknown cell";
}
