using System.Buffers.Binary;

namespace Tessera.AssetManagement;

/// <summary>
/// Reads the pixel size of an image from its header without decoding pixels. Supports PNG (IHDR), JPEG (SOFn
/// markers), BMP (BITMAPCOREHEADER and BITMAPINFOHEADER or later) and TGA. Used by validation (sprite-sheet frame
/// counts) and tools; the engine itself has no image decoder dependency.
/// </summary>
/// <remarks>
/// Every method is safe on untrusted input: truncated, corrupt or unreadable files make it return false, never throw.
/// TGA has no signature, so it is only recognised when the file extension (or <c>extensionHint</c>) is ".tga".
/// </remarks>
public static class ImageInfo
{
    /// <summary>Largest width/height accepted (larger values are treated as corrupt headers).</summary>
    public const int MaxDimension = 65535;

    /// <summary>Maximum number of bytes scanned while looking for a JPEG frame header (EXIF blocks can be large).</summary>
    public const int MaxJpegScanBytes = 16 * 1024 * 1024;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Image container formats recognised by <see cref="ImageInfo"/>.</summary>
    public enum ImageFormat { Unknown, Png, Jpeg, Bmp, Tga }

    /// <summary>Reads the pixel size of the image file at <paramref name="path"/>. Returns false when it cannot be determined.</summary>
    public static bool TryGetSize(string path, out int width, out int height) => TryGetSize(path, out width, out height, out _);

    /// <summary>Reads the pixel size and container format of the image file at <paramref name="path"/>.</summary>
    public static bool TryGetSize(string path, out int width, out int height, out ImageFormat format)
    {
        width = height = 0;
        format = ImageFormat.Unknown;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.SequentialScan);
            return TryGetSize(fs, Path.GetExtension(path), out width, out height, out format);
        }
        catch (Exception)
        {
            width = height = 0;
            format = ImageFormat.Unknown;
            return false;
        }
    }

    /// <summary>Reads the pixel size from in-memory image bytes. <paramref name="extensionHint"/> (e.g. ".tga") enables TGA detection.</summary>
    public static bool TryGetSize(byte[] data, string? extensionHint, out int width, out int height)
    {
        width = height = 0;
        if (data is null) return false;
        using var ms = new MemoryStream(data, writable: false);
        return TryGetSize(ms, extensionHint, out width, out height, out _);
    }

    /// <summary>
    /// Reads the pixel size from a readable, seekable or forward-only stream positioned at the start of the image.
    /// <paramref name="extensionHint"/> (e.g. ".tga") enables TGA detection, which has no signature.
    /// </summary>
    public static bool TryGetSize(Stream stream, string? extensionHint, out int width, out int height, out ImageFormat format)
    {
        width = height = 0;
        format = ImageFormat.Unknown;
        try
        {
            if (stream is null || !stream.CanRead) return false;
            Span<byte> head = stackalloc byte[32];
            int n = ReadFully(stream, head);
            var h = head[..n];
            bool ok;
            if (h.Length >= 8 && h[..8].SequenceEqual(PngSignature)) { format = ImageFormat.Png; ok = ReadPng(h, out width, out height); }
            else if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) { format = ImageFormat.Jpeg; ok = ReadJpeg(stream, h, out width, out height); }
            else if (h.Length >= 2 && h[0] == (byte)'B' && h[1] == (byte)'M') { format = ImageFormat.Bmp; ok = ReadBmp(h, out width, out height); }
            else if (string.Equals(extensionHint, ".tga", StringComparison.OrdinalIgnoreCase)) { format = ImageFormat.Tga; ok = ReadTga(h, out width, out height); }
            else ok = false;

            if (!ok || width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension)
            {
                width = height = 0;
                return false;
            }
            return true;
        }
        catch (Exception)
        {
            width = height = 0;
            return false;
        }
    }

    private static int ReadFully(Stream s, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int r = s.Read(buffer[total..]);
            if (r <= 0) break;
            total += r;
        }
        return total;
    }

    // PNG: signature(8) + chunk length(4) + "IHDR"(4) + width(4, BE) + height(4, BE).
    private static bool ReadPng(ReadOnlySpan<byte> h, out int width, out int height)
    {
        width = height = 0;
        if (h.Length < 24) return false;
        if (h[12] != (byte)'I' || h[13] != (byte)'H' || h[14] != (byte)'D' || h[15] != (byte)'R') return false;
        uint w = BinaryPrimitives.ReadUInt32BigEndian(h[16..]);
        uint hh = BinaryPrimitives.ReadUInt32BigEndian(h[20..]);
        if (w == 0 || hh == 0 || w > MaxDimension || hh > MaxDimension) return false;
        width = (int)w;
        height = (int)hh;
        return true;
    }

    // BMP: "BM" file header (14) + DIB header size (4, LE) + dimensions.
    private static bool ReadBmp(ReadOnlySpan<byte> h, out int width, out int height)
    {
        width = height = 0;
        if (h.Length < 26) return false;
        uint dib = BinaryPrimitives.ReadUInt32LittleEndian(h[14..]);
        if (dib == 12) // BITMAPCOREHEADER: 16-bit width/height
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(h[18..]);
            height = BinaryPrimitives.ReadUInt16LittleEndian(h[20..]);
            return true;
        }
        if (dib < 40 || dib > 1024) return false;
        int w = BinaryPrimitives.ReadInt32LittleEndian(h[18..]);
        int hh = BinaryPrimitives.ReadInt32LittleEndian(h[22..]);
        if (w <= 0 || hh == int.MinValue) return false;
        width = w;
        height = Math.Abs(hh); // negative height = top-down bitmap
        return true;
    }

    // TGA: 18-byte header; width/height are LE uint16 at offsets 12/14.
    private static bool ReadTga(ReadOnlySpan<byte> h, out int width, out int height)
    {
        width = height = 0;
        if (h.Length < 18) return false;
        byte colorMapType = h[1], imageType = h[2], depth = h[16];
        if (colorMapType > 1) return false;
        if (imageType is not (1 or 2 or 3 or 9 or 10 or 11 or 32 or 33)) return false;
        if (depth is not (8 or 15 or 16 or 24 or 32)) return false;
        width = BinaryPrimitives.ReadUInt16LittleEndian(h[12..]);
        height = BinaryPrimitives.ReadUInt16LittleEndian(h[14..]);
        return true;
    }

    // JPEG: walk the marker segments after SOI until a SOFn (C0-CF except C4 DHT, C8 JPG, CC DAC).
    private static bool ReadJpeg(Stream s, ReadOnlySpan<byte> head, out int width, out int height)
    {
        width = height = 0;
        // Re-scan from the bytes already read, then continue on the stream.
        var reader = new ByteReader(s, head);
        reader.Skip(2); // SOI
        while (reader.Position < MaxJpegScanBytes)
        {
            int b = reader.ReadByte();
            if (b < 0) return false;
            if (b != 0xFF) return false; // not at a marker: corrupt
            int marker;
            do { marker = reader.ReadByte(); } while (marker == 0xFF); // fill bytes
            if (marker < 0) return false;
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue; // standalone markers
            if (marker == 0xD9 || marker == 0xDA) return false; // EOI / start of scan before any frame header
            int hi = reader.ReadByte(), lo = reader.ReadByte();
            if (hi < 0 || lo < 0) return false;
            int length = (hi << 8) | lo;
            if (length < 2) return false;
            bool isSof = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isSof)
            {
                if (length < 7) return false;
                int precision = reader.ReadByte();
                int h1 = reader.ReadByte(), h2 = reader.ReadByte(), w1 = reader.ReadByte(), w2 = reader.ReadByte();
                if (precision < 0 || h1 < 0 || h2 < 0 || w1 < 0 || w2 < 0) return false;
                height = (h1 << 8) | h2;
                width = (w1 << 8) | w2;
                return width > 0 && height > 0;
            }
            if (!reader.Skip(length - 2)) return false;
        }
        return false;
    }

    /// <summary>Byte reader over a prefix buffer followed by the rest of a stream (no allocation beyond the prefix copy).</summary>
    private sealed class ByteReader(Stream stream, ReadOnlySpan<byte> prefix)
    {
        private readonly byte[] _prefix = prefix.ToArray();
        private int _prefixPos;

        public long Position { get; private set; }

        public int ReadByte()
        {
            int b = _prefixPos < _prefix.Length ? _prefix[_prefixPos++] : stream.ReadByte();
            if (b >= 0) Position++;
            return b;
        }

        public bool Skip(int count)
        {
            while (count > 0 && _prefixPos < _prefix.Length) { _prefixPos++; count--; Position++; }
            if (count <= 0) return true;
            if (stream.CanSeek)
            {
                if (stream.Position + count > stream.Length) return false;
                stream.Seek(count, SeekOrigin.Current);
                Position += count;
                return true;
            }
            for (; count > 0; count--) if (ReadByte() < 0) return false;
            return true;
        }
    }
}
