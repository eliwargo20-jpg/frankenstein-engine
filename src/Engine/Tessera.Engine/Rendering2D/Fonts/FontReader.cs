using System.Buffers.Binary;
using System.Numerics;

namespace Tessera.Rendering2D;

/// <summary>
/// Reads the outlines of a TrueType (.ttf) or OpenType (.otf) font. Font files are untrusted: every position is checked, depths and
/// sizes are limited, and a bad file throws <see cref="InvalidDataException"/>.
/// </summary>
internal sealed class FontReader
{
    public const long MaxFileBytes = 64L * 1024 * 1024;
    private const int MaxPoints = 20_000, MaxDepth = 8, MaxParts = 256;

    private readonly byte[] _data;
    private readonly Dictionary<string, (int Start, int Length)> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _glyphOf = new();
    private readonly int _advances, _longLoca;
    private readonly CffOutlines? _cff;

    public FontReader(byte[] data)
    {
        _data = data;
        int start = 0;
        if (data.Length < 12) throw new InvalidDataException("This is not a font file.");
        if (Tag(0) == "ttcf") start = Offset(12); // a collection: the first font
        var kind = U32(start);
        if (kind is not (0x00010000 or 0x74727565 or 0x4F54544F)) throw new InvalidDataException("This is not a TrueType or OpenType font.");
        for (int i = 0, n = U16(start + 4); i < n; i++)
        {
            int at = start + 12 + i * 16, from = Offset(at + 8), length = Offset(at + 12);
            if (from <= data.Length) _tables[Tag(at)] = (from, Math.Min(length, data.Length - from));
        }
        int head = Table("head"), hhea = Table("hhea");
        UnitsPerEm = U16(head + 18);
        if (UnitsPerEm is < 16 or > 16384) throw new InvalidDataException("This font says a wrong size for its letters.");
        _longLoca = U16(head + 50);
        Ascent = I16(hhea + 4);
        Descent = -I16(hhea + 6);
        LineGap = Math.Max((short)0, I16(hhea + 8));
        if (!(Ascent + Descent > 0) || Ascent + Descent > UnitsPerEm * 8) (Ascent, Descent) = (UnitsPerEm * 0.8f, UnitsPerEm * 0.2f);
        _advances = U16(hhea + 34);
        GlyphCount = U16(Table("maxp") + 4);
        if (_advances < 1 || GlyphCount < 1) throw new InvalidDataException("This font has no letters.");
        if (_tables.TryGetValue("CFF ", out var cff)) _cff = new CffOutlines(data.AsMemory(cff.Start, cff.Length));
        else if (!_tables.ContainsKey("glyf") || !_tables.ContainsKey("loca"))
            throw new InvalidDataException(_tables.ContainsKey("CFF2") ? "Variable OpenType fonts (CFF2) can't be used. Choose a font file with a fixed weight." : "This font has only pictures of letters, not outlines, so it can't be used.");
        ReadCharacters();
        if (_glyphOf.Count == 0) throw new InvalidDataException("This font doesn't say which letters it has.");
        if (_tables.TryGetValue("OS/2", out var os2) && os2.Length >= 10) EmbeddingForbidden = (U16(os2.Start + 8) & 0xF) == 2;
    }

    public int UnitsPerEm { get; }
    public float Ascent { get; }
    /// <summary>How far letters reach below the line, as a positive number.</summary>
    public float Descent { get; }
    public float LineGap { get; }
    public int GlyphCount { get; }
    public int CharacterCount => _glyphOf.Count;
    /// <summary>The font says that it may not be put into other files, such as a game.</summary>
    public bool EmbeddingForbidden { get; }

    public bool TryGetGlyph(int character, out int glyph) => _glyphOf.TryGetValue(character, out glyph);

    public float Advance(int glyph) => U16(Table("hmtx") + Math.Min(glyph, _advances - 1) * 4);

    /// <summary>The closed outlines of a glyph as straight lines, in font units with y up. Curves are cut finely enough for <paramref name="tolerance"/>.</summary>
    public List<Vector2[]> Outline(int glyph, float tolerance)
    {
        var path = new OutlineBuilder(tolerance, MaxPoints);
        if (_cff is not null) _cff.Draw(glyph, path);
        else
        {
            int parts = 0;
            DrawTrueType(glyph, Matrix3x2.Identity, path, 0, ref parts);
        }
        return path.Finish();
    }

    // ------------------------------------------------------------------------------------------------ bytes

    private int Table(string name) => _tables.TryGetValue(name, out var t) ? t.Start : throw new InvalidDataException($"This font is damaged: its '{name.Trim()}' part is missing.");
    private ReadOnlySpan<byte> At(int at, int count) =>
        at >= 0 && at <= _data.Length - count ? _data.AsSpan(at, count) : throw new InvalidDataException("This font is damaged: it ends too early.");
    private int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(At(at, 2));
    private short I16(int at) => BinaryPrimitives.ReadInt16BigEndian(At(at, 2));
    private uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(At(at, 4));
    private int Offset(int at) => U32(at) is var v && v <= MaxFileBytes ? (int)v : throw new InvalidDataException("This font is damaged: it points outside the file.");
    private string Tag(int at) => System.Text.Encoding.Latin1.GetString(At(at, 4));

    // ------------------------------------------------------------------------------------------------ characters

    private void ReadCharacters()
    {
        int cmap = Table("cmap"), best = -1, rank = 0;
        for (int i = 0, n = U16(cmap + 2); i < n; i++)
        {
            int platform = U16(cmap + 4 + i * 8), encoding = U16(cmap + 6 + i * 8), at = cmap + Offset(cmap + 8 + i * 8);
            int r = (platform, encoding) switch { (3, 10) => 5, (0, 4 or 6) => 4, (3, 1) => 3, (0, not 5) => 2, (3, 0) => 1, _ => 0 };
            if (r > rank) (best, rank) = (at, r);
        }
        if (best < 0) return;
        void Add(long character, long glyph)
        {
            if (rank == 1 && character is >= 0xF000 and <= 0xF0FF) character -= 0xF000; // symbol fonts
            if (glyph > 0 && glyph < GlyphCount && character is > 1 and <= 0x10FFFF) _glyphOf[(int)character] = (int)glyph;
        }
        switch (U16(best))
        {
            case 4:
                int half = U16(best + 6) / 2, ends = best + 14, starts = ends + half * 2 + 2, deltas = starts + half * 2, ranges = deltas + half * 2;
                for (int s = 0; s < half; s++)
                {
                    int from = U16(starts + s * 2), to = U16(ends + s * 2), delta = U16(deltas + s * 2), range = U16(ranges + s * 2);
                    for (int c = from; c <= to && c < 0xFFFF; c++)
                    {
                        int glyph = c;
                        if (range != 0)
                        {
                            int at = ranges + s * 2 + range + (c - from) * 2;
                            if (at + 2 > _data.Length) break;
                            if ((glyph = U16(at)) == 0) continue;
                        }
                        Add(c, (glyph + delta) & 0xFFFF);
                    }
                }
                break;
            case 6:
                for (int i = 0, first = U16(best + 6), n = U16(best + 8); i < n; i++) Add(first + i, U16(best + 10 + i * 2));
                break;
            case 0:
                for (int i = 0; i < 256; i++) Add(i, At(best + 6 + i, 1)[0]);
                break;
            case 12:
                long left = 1_200_000; // more than Unicode has, so only a damaged file gets there
                for (int g = 0, n = Offset(best + 12); g < n; g++)
                {
                    long from = U32(best + 16 + g * 12), to = U32(best + 20 + g * 12), glyph = U32(best + 24 + g * 12);
                    if ((left -= Math.Max(0, to - from)) < 0) throw new InvalidDataException("This font is damaged: its list of letters is too long.");
                    for (long c = from; c <= to; c++) Add(c, glyph + c - from);
                }
                break;
            default: throw new InvalidDataException("The list of letters in this font is of a kind that can't be read.");
        }
    }

    // ------------------------------------------------------------------------------------------------ TrueType outlines

    private void DrawTrueType(int glyph, Matrix3x2 place, OutlineBuilder path, int depth, ref int parts)
    {
        if (depth > MaxDepth || ++parts > MaxParts) throw new InvalidDataException("A letter of this font is made of too many parts.");
        if (glyph < 0 || glyph >= GlyphCount) return;
        int loca = Table("loca"), glyf = Table("glyf");
        int from = _longLoca != 0 ? Offset(loca + glyph * 4) : U16(loca + glyph * 2) * 2, to = _longLoca != 0 ? Offset(loca + glyph * 4 + 4) : U16(loca + glyph * 2 + 2) * 2;
        if (to <= from) return;
        int at = glyf + from, contours = I16(at);
        at += 10;
        if (contours < 0) { DrawParts(at, place, path, depth, ref parts); return; }

        var ends = new int[contours];
        for (int i = 0; i < contours; i++, at += 2)
            if ((ends[i] = U16(at)) < (i > 0 ? ends[i - 1] : 0)) throw new InvalidDataException("A letter of this font is damaged.");
        int count = contours == 0 ? 0 : ends[^1] + 1;
        if (count > MaxPoints) throw new InvalidDataException("A letter of this font has too many points.");
        at += 2 + U16(at); // instructions
        var flags = new byte[count];
        for (int i = 0; i < count; i++)
        {
            byte f = flags[i] = At(at++, 1)[0];
            if ((f & 8) != 0) for (int again = At(at++, 1)[0]; again > 0 && i + 1 < count; again--) flags[++i] = f;
        }
        var points = new Vector2[count];
        for (int axis = 0; axis < 2; axis++)
        {
            int shortBit = axis == 0 ? 2 : 4, sameBit = axis == 0 ? 16 : 32, v = 0;
            for (int i = 0; i < count; i++)
            {
                if ((flags[i] & shortBit) != 0) v += (flags[i] & sameBit) != 0 ? At(at++, 1)[0] : -At(at++, 1)[0];
                else if ((flags[i] & sameBit) == 0) { v += I16(at); at += 2; }
                if (axis == 0) points[i].X = v; else points[i].Y = v;
            }
        }
        for (int c = 0, first = 0; c < contours; first = ends[c++] + 1)
        {
            int n = ends[c] - first + 1;
            if (n < 2) continue;
            Vector2 P(int i) => Vector2.Transform(points[first + i % n], place);
            bool On(int i) => (flags[first + i % n] & 1) != 0;
            // Two control points in a row have a point of the curve halfway between them.
            int s = 0;
            while (s < n && !On(s)) s++;
            var start = s < n ? P(s) : (P(0) + P(n - 1)) / 2;
            if (s == n) s = n - 1;
            path.Move(start);
            for (int k = 1; k <= n; k++)
            {
                if (On(s + k)) { path.Line(P(s + k)); continue; }
                var control = P(s + k);
                if (k == n) { path.Quad(control, start); break; }
                if (On(s + k + 1)) { path.Quad(control, k + 1 > n ? start : P(s + k + 1)); k++; }
                else path.Quad(control, (control + P(s + k + 1)) / 2);
            }
        }
    }

    private void DrawParts(int at, Matrix3x2 place, OutlineBuilder path, int depth, ref int parts)
    {
        int flags;
        do
        {
            flags = U16(at);
            int glyph = U16(at + 2);
            at += 4;
            float x = 0, y = 0;
            bool isOffset = (flags & 2) != 0;
            if ((flags & 1) != 0) { if (isOffset) (x, y) = (I16(at), I16(at + 2)); at += 4; }
            else { if (isOffset) (x, y) = ((sbyte)At(at, 1)[0], (sbyte)At(at + 1, 1)[0]); at += 2; }
            float F() { float f = I16(at) / 16384f; at += 2; return f; }
            var m = Matrix3x2.Identity;
            if ((flags & 8) != 0) m.M11 = m.M22 = F();
            else if ((flags & 0x40) != 0) { m.M11 = F(); m.M22 = F(); }
            else if ((flags & 0x80) != 0) { m.M11 = F(); m.M12 = F(); m.M21 = F(); m.M22 = F(); }
            m.M31 = x;
            m.M32 = y;
            DrawTrueType(glyph, m * place, path, depth + 1, ref parts);
        } while ((flags & 0x20) != 0);
    }
}

/// <summary>Turns lines and curves into closed rings of straight lines.</summary>
internal sealed class OutlineBuilder(float tolerance, int maxPoints)
{
    private readonly List<Vector2[]> _rings = [];
    private readonly List<Vector2> _ring = [];
    private int _count;

    public Vector2 At { get; private set; }

    public void Move(Vector2 p) { Close(); Add(p); }
    public void Line(Vector2 p) => Add(p);

    public void Quad(Vector2 c, Vector2 p)
    {
        var a = At;
        Curve(Steps((a - 2 * c + p).Length() / 4), t => { float u = 1 - t; return u * u * a + 2 * u * t * c + t * t * p; }, p);
    }

    public void Cubic(Vector2 c1, Vector2 c2, Vector2 p)
    {
        var a = At;
        Curve(Steps(MathF.Max((a - 2 * c1 + c2).Length(), (c1 - 2 * c2 + p).Length()) * 0.75f), t =>
        {
            float u = 1 - t;
            return u * u * u * a + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * p;
        }, p);
    }

    /// <summary>A curve that bends this far away from its line needs so many parts to stay within the tolerance.</summary>
    private int Steps(float bend) => float.IsFinite(bend) ? Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(bend / tolerance)), 1, 32) : 1;

    private void Curve(int steps, Func<float, Vector2> at, Vector2 end)
    {
        for (int i = 1; i < steps; i++) Add(at(i / (float)steps));
        Add(end);
    }

    private void Add(Vector2 p)
    {
        if (++_count > maxPoints) throw new InvalidDataException("A letter of this font has too many points.");
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) throw new InvalidDataException("A letter of this font is damaged.");
        if (_ring.Count == 0 || _ring[^1] != p) _ring.Add(p);
        At = p;
    }

    private void Close()
    {
        if (_ring.Count > 1 && _ring[^1] == _ring[0]) _ring.RemoveAt(_ring.Count - 1);
        if (_ring.Count > 2) _rings.Add(_ring.ToArray());
        _ring.Clear();
    }

    public List<Vector2[]> Finish() { Close(); return _rings; }
}
