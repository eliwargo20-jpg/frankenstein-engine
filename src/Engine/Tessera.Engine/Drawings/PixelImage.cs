using System.IO.Compression;

namespace Tessera.Drawings;

/// <summary>
/// The pixels of a layer, in tiles. Copies share their tiles and a tile is only copied when it is changed, so undo keeps many
/// versions of a big picture in little memory, and empty parts take none.
/// </summary>
public sealed class PixelImage
{
    public const int TileSize = 64;
    private const int TileBytes = TileSize * TileSize * 4;

    private readonly byte[]?[] _tiles;
    private bool[] _own; // tiles no copy shares
    private string? _encoded;
    private readonly long[] _stamps;
    private static long _lastStamp;

    public int Width { get; }
    public int Height { get; }
    public int Columns { get; }
    public int Rows { get; }

    public PixelImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        (Width, Height) = (width, height);
        (Columns, Rows) = ((width + TileSize - 1) / TileSize, (height + TileSize - 1) / TileSize);
        _tiles = new byte[]?[Columns * Rows];
        _own = new bool[_tiles.Length];
        _stamps = new long[_tiles.Length];
    }

    private PixelImage(PixelImage from)
    {
        (Width, Height, Columns, Rows, _encoded) = (from.Width, from.Height, from.Columns, from.Rows, from._encoded);
        _tiles = (byte[]?[])from._tiles.Clone();
        _own = new bool[_tiles.Length];
        _stamps = (long[])from._stamps.Clone();
    }

    /// <summary>A copy that can be changed without changing this one.</summary>
    public PixelImage Clone()
    {
        _own = new bool[_tiles.Length]; // from now on both share the tiles
        return new(this);
    }

    /// <summary>The pixels of a tile, or null when it is empty.</summary>
    public byte[]? Tile(int column, int row) => _tiles[row * Columns + column];

    /// <summary>A number that is new whenever a tile changes. Also in copies, the same number means the same pixels; 0 is an empty tile.</summary>
    public long Stamp(int column, int row) => _stamps[row * Columns + column];

    private static long NewStamp() => Interlocked.Increment(ref _lastStamp);

    /// <summary>Every pixel is see-through.</summary>
    public bool IsBlank => Bounds() is null;

    public bool Contains(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    /// <summary>The color of a pixel. Outside the picture it is transparent.</summary>
    public Rgba this[int x, int y]
    {
        get
        {
            if (!Contains(x, y) || _tiles[y / TileSize * Columns + x / TileSize] is not { } t) return default;
            int i = (y % TileSize * TileSize + x % TileSize) * 4;
            return new(t[i], t[i + 1], t[i + 2], t[i + 3]);
        }
        set
        {
            if (!Contains(x, y)) return;
            int at = y / TileSize * Columns + x / TileSize;
            if (value.A == 0)
            {
                if (_tiles[at] is null) return;
                value = default;
            }
            var t = _tiles[at];
            if (t is null || !_own[at])
            {
                t = _tiles[at] = t is null ? new byte[TileBytes] : (byte[])t.Clone();
                _own[at] = true;
            }
            int i = (y % TileSize * TileSize + x % TileSize) * 4;
            (t[i], t[i + 1], t[i + 2], t[i + 3]) = (value.R, value.G, value.B, value.A);
            _encoded = null;
            _stamps[at] = NewStamp();
        }
    }

    /// <summary>The smallest rectangle around everything that is not see-through, or null when there is nothing.</summary>
    public PixelBox? Bounds()
    {
        int l = int.MaxValue, t = int.MaxValue, r = -1, b = -1;
        for (int row = 0; row < Rows; row++)
        for (int col = 0; col < Columns; col++)
        {
            if (Tile(col, row) is not { } tile) continue;
            int x0 = col * TileSize, y0 = row * TileSize;
            if (x0 >= l && x0 + TileSize - 1 <= r && y0 >= t && y0 + TileSize - 1 <= b) continue;
            for (int i = 0; i < TileSize * TileSize; i++)
            {
                if (tile[i * 4 + 3] == 0) continue;
                int x = x0 + i % TileSize, y = y0 + i / TileSize;
                (l, t, r, b) = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x), Math.Max(b, y));
            }
        }
        return r < 0 ? null : new PixelBox(l, t, r - l + 1, b - t + 1);
    }

    /// <summary>All pixels, row by row, four bytes each.</summary>
    public byte[] ToRgba()
    {
        var all = new byte[checked(Width * Height * 4)];
        for (int row = 0; row < Rows; row++)
        for (int col = 0; col < Columns; col++)
        {
            if (Tile(col, row) is not { } tile) continue;
            int x0 = col * TileSize, y0 = row * TileSize, bytes = Math.Min(TileSize, Width - x0) * 4;
            for (int y = 0; y < TileSize && y0 + y < Height; y++)
                Buffer.BlockCopy(tile, y * TileSize * 4, all, ((y0 + y) * Width + x0) * 4, bytes);
        }
        return all;
    }

    public static PixelImage FromRgba(int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.Length != (long)width * height * 4) throw new ArgumentException("The number of pixels does not fit the size.");
        var image = new PixelImage(width, height);
        for (int row = 0; row < image.Rows; row++)
        for (int col = 0; col < image.Columns; col++)
        {
            int x0 = col * TileSize, y0 = row * TileSize, bytes = Math.Min(TileSize, width - x0) * 4;
            byte[]? tile = null;
            for (int y = 0; y < TileSize && y0 + y < height; y++)
            {
                var line = pixels.Slice(((y0 + y) * width + x0) * 4, bytes);
                if (tile is null && line.IndexOfAnyExcept((byte)0) < 0) continue;
                line.CopyTo((tile ??= new byte[TileBytes]).AsSpan(y * TileSize * 4));
            }
            int at = row * image.Columns + col;
            (image._tiles[at], image._own[at], image._stamps[at]) = (tile, true, tile is null ? 0 : NewStamp());
        }
        return image;
    }

    /// <summary>This picture on a canvas of another size, moved by <paramref name="dx"/>, <paramref name="dy"/>. What is outside is cut off.</summary>
    public PixelImage OnCanvas(int width, int height, int dx, int dy)
    {
        var made = new PixelImage(width, height);
        if (Bounds() is not { } b) return made;
        for (int y = b.Y; y < b.Bottom; y++)
        for (int x = b.X; x < b.Right; x++)
            if (this[x, y] is { A: > 0 } c) made[x + dx, y + dy] = c;
        return made;
    }

    // ------------------------------------------------------------------------------------------------ in files

    /// <summary>The pixels as text for the drawing's file: compressed, without loss.</summary>
    public string Encode()
    {
        if (_encoded is not null) return _encoded;
        using var memory = new MemoryStream();
        using (var zip = new DeflateStream(memory, CompressionLevel.Fastest, leaveOpen: true))
            for (int i = 0; i < _tiles.Length; i++)
            {
                zip.WriteByte(_tiles[i] is null ? (byte)0 : (byte)1);
                if (_tiles[i] is { } t) zip.Write(t);
            }
        return _encoded = Convert.ToBase64String(memory.GetBuffer(), 0, (int)memory.Length);
    }

    /// <summary>Reads what <see cref="Encode"/> made. Throws <see cref="InvalidDataException"/> or <see cref="FormatException"/> when it is damaged.</summary>
    public static PixelImage Decode(int width, int height, string text)
    {
        var image = new PixelImage(width, height);
        using var zip = new DeflateStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
        try
        {
            for (int i = 0; i < image._tiles.Length; i++)
            {
                int kind = zip.ReadByte();
                if (kind == 0) continue;
                if (kind != 1) throw new InvalidDataException("The pixels are damaged or incomplete.");
                zip.ReadExactly(image._tiles[i] = new byte[TileBytes]);
                image._stamps[i] = NewStamp();
            }
            if (zip.ReadByte() >= 0) throw new InvalidDataException("There are more pixels than fit the canvas.");
        }
        catch (EndOfStreamException) { throw new InvalidDataException("The pixels are incomplete."); }
        image._encoded = text;
        return image;
    }
}

/// <summary>A rectangle of whole pixels.</summary>
public readonly record struct PixelBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;
    /// <summary>The part inside a picture of this size. It has no width or height when nothing is.</summary>
    public PixelBox Inside(int width, int height)
    {
        int l = Math.Clamp(X, 0, width), t = Math.Clamp(Y, 0, height);
        return new(l, t, Math.Max(0, Math.Clamp(Right, 0, width) - l), Math.Max(0, Math.Clamp(Bottom, 0, height) - t));
    }
    /// <summary>The rectangle between two pixels, with both in it.</summary>
    public static PixelBox Between(int x0, int y0, int x1, int y1) => new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0) + 1, Math.Abs(y1 - y0) + 1);
}
