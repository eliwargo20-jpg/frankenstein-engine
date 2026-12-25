using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;

namespace Tessera.Rendering2D;

/// <summary>Something that shows text in a font the user can choose.</summary>
public interface IHasFont
{
    /// <summary>A font file of the project. Empty = the built-in font.</summary>
    AssetRef Font { get; }
}

/// <summary>
/// A font file of the project. Its letters are made into a distance-field atlas when they are first used, so a font with
/// thousands of letters costs only what a game shows. <see cref="Version"/> goes up when the atlas changes.
/// </summary>
public sealed class FileFont : TextFont
{
    public const int AtlasWidth = 1024, MaxAtlasHeight = 4096;
    internal const string TexturePrefix = "font:";
    private const int MaxGlyph = 400;
    private const float Em = 48, FieldSpread = 6;
    private static int _made;

    private readonly FontReader _font;
    private readonly Dictionary<int, FontGlyph?> _glyphs = new();
    private readonly Lock _lock = new();
    private readonly float _scale;
    private int _x = 1, _y = 1, _row;

    /// <exception cref="InvalidDataException">The data is not a font that can be used.</exception>
    public FileFont(byte[] data)
    {
        try { _font = new FontReader(data); }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException) { throw new InvalidDataException("This font is damaged."); }
        _scale = Em / _font.UnitsPerEm;
        Ascent = _font.Ascent * _scale;
        LineHeight = Math.Clamp((_font.Ascent + _font.Descent + _font.LineGap) / _font.UnitsPerEm, 0.5f, 4);
        TextureId = $"{TexturePrefix}{Interlocked.Increment(ref _made)}";
        Pixels = new byte[AtlasWidth * 256];
    }

    public static FileFont Read(string path)
    {
        if (new FileInfo(path).Length > FontReader.MaxFileBytes) throw new InvalidDataException($"Font file is larger than {FontReader.MaxFileBytes / (1024 * 1024)} MB.");
        return new FileFont(File.ReadAllBytes(path));
    }

    public override string TextureId { get; }
    public override float EmSize => Em;
    public override float Spread => FieldSpread;
    public override float LineHeight { get; }
    public override float Ascent { get; }
    public int CharacterCount => _font.CharacterCount;
    /// <summary>The font says that it may not be put into a game.</summary>
    public bool EmbeddingForbidden => _font.EmbeddingForbidden;
    /// <summary>The atlas: one byte per pixel, 128 = edge of a letter.</summary>
    public byte[] Pixels { get; private set; }
    public int AtlasHeight => Pixels.Length / AtlasWidth;
    public int Version { get; private set; }

    /// <summary>The same picture for the graphics card, which reads the red channel.</summary>
    public (byte[] Rgba, int Height, int Version) CopyRgba()
    {
        lock (_lock)
        {
            var rgba = new byte[Pixels.Length * 4];
            for (int i = 0; i < Pixels.Length; i++) rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = rgba[i * 4 + 3] = Pixels[i];
            return (rgba, AtlasHeight, Version);
        }
    }

    public override bool Has(Rune character) => _font.TryGetGlyph(character.Value, out _);

    protected override FontGlyph? Find(Rune character)
    {
        lock (_lock)
        {
            if (_glyphs.TryGetValue(character.Value, out var known)) return known;
            FontGlyph? made = null;
            if (_font.TryGetGlyph(character.Value, out int glyph))
                try { made = Make(glyph); }
                catch (InvalidDataException ex) { Log.Warn("font", $"The letter '{character}' can't be drawn: {ex.Message}"); }
            return _glyphs[character.Value] = made;
        }
    }

    private FontGlyph? Make(int glyph)
    {
        float advance = _font.Advance(glyph) * _scale;
        var rings = _font.Outline(glyph, 0.1f / _scale);
        if (rings.Count == 0) return new FontGlyph(default, 0, 0, advance);
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var ring in rings)
            for (int i = 0; i < ring.Length; i++)
            {
                ring[i] *= _scale;
                (min, max) = (Vector2.Min(min, ring[i]), Vector2.Max(max, ring[i]));
            }
        if (max.X - min.X > MaxGlyph || max.Y - min.Y > MaxGlyph || MathF.Max(max.Length(), min.Length()) > 10_000) throw new InvalidDataException("it is too large.");
        // The picture starts at a whole pixel below the top of the line, so the place of the letter is exact.
        int left = (int)MathF.Floor(min.X) - (int)FieldSpread, down = (int)MathF.Floor(Ascent - max.Y) - (int)FieldSpread;
        int w = (int)MathF.Ceiling(max.X) + (int)FieldSpread - left, h = (int)MathF.Ceiling(Ascent - min.Y) + (int)FieldSpread - down;
        foreach (var ring in rings) for (int i = 0; i < ring.Length; i++) ring[i].Y -= Ascent;
        if (Place(w, h) is not { } at) throw new InvalidDataException("this game shows too many different letters of one font.");
        var field = GlyphField.Make(rings, left, -down, w, h, FieldSpread);
        for (int y = 0; y < h; y++) Array.Copy(field, y * w, Pixels, (at.Y + y) * AtlasWidth + at.X, w);
        Version++;
        return new FontGlyph(new PixelRect(at.X, at.Y, w, h), left, down, advance);
    }

    /// <summary>Finds room in the atlas and makes it higher when it is full.</summary>
    private (int X, int Y)? Place(int w, int h)
    {
        if (_x + w + 1 > AtlasWidth) (_x, _y, _row) = (1, _y + _row + 1, 0);
        if (_y + h + 1 > AtlasHeight)
        {
            int height = AtlasHeight;
            while (_y + h + 1 > height) height *= 2;
            if (height > MaxAtlasHeight) return null;
            var larger = new byte[AtlasWidth * height];
            Pixels.CopyTo(larger, 0);
            Pixels = larger;
        }
        var at = (_x, _y);
        _x += w + 1;
        _row = Math.Max(_row, h);
        return at;
    }
}

/// <summary>The font files of a project. Each is read once, and again when the file changed.</summary>
public sealed class ProjectFonts
{
    private static readonly ConditionalWeakTable<AssetDatabase, ProjectFonts> All = new();

    private readonly Dictionary<string, (AssetEntry Entry, string Path, long Stamp, FileFont? Font)> _fonts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileFont> _byTexture = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>The font to use for a setting: the chosen file, or the built-in font when there is none or it can't be read.</summary>
    public static TextFont For(AssetDatabase? assets, AssetRef font) =>
        font.IsEmpty || assets is null ? BuiltInFont.Default : All.GetOrCreateValue(assets).Get(assets, font.Id!) ?? (TextFont)BuiltInFont.Default;

    /// <summary>The font whose atlas has this texture id, or null.</summary>
    public static FileFont? ByTexture(AssetDatabase assets, string? textureId)
    {
        if (textureId is null || !All.TryGetValue(assets, out var fonts)) return null;
        lock (fonts._lock) return fonts._byTexture.GetValueOrDefault(textureId);
    }

    private FileFont? Get(AssetDatabase assets, string id)
    {
        if (assets.Get(id) is not { Type: AssetType.Font } entry) return null; // validation says that it is missing
        lock (_lock)
        {
            bool known = _fonts.TryGetValue(id, out var had);
            if (known && ReferenceEquals(had.Entry, entry)) return had.Font;
            long stamp = 0;
            try { if (new FileInfo(entry.FullPath) is { Exists: true } info) stamp = info.LastWriteTimeUtc.Ticks ^ info.Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var font = had.Font;
            if (!known || had.Path != entry.FullPath || had.Stamp != stamp)
            {
                font = null;
                try { font = FileFont.Read(entry.FullPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Log.Error("font", $"The font '{entry.RelativePath}' can't be used, so the built-in one is shown: {ex.Message}");
                }
                if (font is not null) _byTexture[font.TextureId] = font;
            }
            _fonts[id] = (entry, entry.FullPath, stamp, font);
            return font;
        }
    }
}
