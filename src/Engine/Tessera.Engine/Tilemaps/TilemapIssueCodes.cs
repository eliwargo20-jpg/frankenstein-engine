namespace Tessera.Tilemaps;

/// <summary>
/// Stable validation codes of the tilemap and particle systems (range TS1651-TS1699). Codes never change meaning; new
/// checks get new codes. Generic problems (wrong JSON types, values outside a property's min/max, missing assets, asset
/// type mismatches) use the shared codes in <see cref="Validation.IssueCodes"/> (TS1004, TS1210, TS1301, TS1302).
/// </summary>
public static class TilemapIssueCodes
{
    // ---- Tilemap (TS1651-TS1669) --------------------------------------------------------------------------------

    /// <summary>error: a Tilemap's "columns" is smaller than 1, so the tile array cannot be laid out.</summary>
    public const string InvalidColumns = "TS1651";
    /// <summary>warning: the length of "tiles" is not a multiple of "columns"; the last row is incomplete (missing cells are empty).</summary>
    public const string RaggedTiles = "TS1652";
    /// <summary>error: an entry of "tiles" is smaller than -1 (-1 = empty, 0+ = sprite-sheet frame index).</summary>
    public const string InvalidTileValue = "TS1653";
    /// <summary>error: "cellSize" has a component that is not a positive finite number.</summary>
    public const string InvalidCellSize = "TS1654";
    /// <summary>error: the map is larger than <see cref="Tilemap.MaxCells"/> cells or <see cref="Tilemap.MaxColumns"/> columns.</summary>
    public const string MapTooLarge = "TS1655";
    /// <summary>error: the tileset texture has no "slice" in its .meta file, so tile indices cannot select frames.</summary>
    public const string TilesetNotSpriteSheet = "TS1656";
    /// <summary>warning: "solidTiles" contains a value smaller than 0, which can never match a tile.</summary>
    public const string InvalidSolidTiles = "TS1657";
    /// <summary>warning: a solid tilemap (or one of its parents) is rotated; colliders ignore rotation and will not match the drawn tiles.</summary>
    public const string RotatedColliders = "TS1658";
    /// <summary>error: a tile index is not smaller than the tileset's frame count (needs an image size provider).</summary>
    public const string TileFrameOutOfRange = "TS1659";
    /// <summary>warning: a texture's pixel size could not be read, so frame indices could not be checked.</summary>
    public const string TextureSizeUnknown = "TS1660";

    // ---- ParticleEmitter2D (TS1670-TS1689) ----------------------------------------------------------------------

    /// <summary>warning: a min/max pair is inverted (lifetimeMin &gt; lifetimeMax, speedMin &gt; speedMax); values are swapped at runtime.</summary>
    public const string ParticleRangeInverted = "TS1671";
    /// <summary>warning: the emitter can never emit (emissionRate is 0 and burst is 0).</summary>
    public const string ParticleEmitsNothing = "TS1672";
    /// <summary>warning: "burst" is larger than "maxParticles"; the extra particles are dropped.</summary>
    public const string ParticleBurstExceedsPool = "TS1673";
    /// <summary>warning: "frame" is set but the particle texture has no "slice"; the whole texture is drawn.</summary>
    public const string ParticleTextureNotSpriteSheet = "TS1674";
    /// <summary>error: the particle "frame" is not smaller than the texture's frame count (needs an image size provider).</summary>
    public const string ParticleFrameOutOfRange = "TS1675";
    /// <summary>warning: steady-state particle count (emissionRate × lifetimeMax) exceeds "maxParticles"; emission will be throttled.</summary>
    public const string ParticlePoolTooSmall = "TS1676";
}
