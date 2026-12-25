using System.Buffers.Binary;
using System.Text;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>
/// Makes small fonts for tests, 1000 units high. A = a box from (100,0) to (500,700); B = two boxes that overlap and share a part of their left side; C = the box of A moved
/// by a composite glyph; o = a round letter with a hole; space.
/// </summary>
internal static class TestFonts
{
    private static byte[] U16(params int[] v) => v.SelectMany(x => new[] { (byte)(x >> 8), (byte)x }).ToArray();
    private static byte[] U32(params uint[] v) => v.SelectMany(x => new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x }).ToArray();
    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static readonly char[] Characters = ['A', 'B', 'C', 'o', ' ', '漢'];
    private const int Advance = 600;

    /// <summary>One simple TrueType glyph from rings of (x, y, on the curve).</summary>
    private static byte[] Simple(params (int X, int Y, bool On)[][] rings)
    {
        var all = rings.SelectMany(r => r).ToArray();
        int end = -1;
        var body = Join(U16(rings.Length, all.Min(p => p.X), all.Min(p => p.Y), all.Max(p => p.X), all.Max(p => p.Y)), U16(rings.Select(r => end += r.Length).ToArray()), U16(0),
            all.Select(p => (byte)(p.On ? 1 : 0)).ToArray(),
            U16(all.Select((p, i) => p.X - (i > 0 ? all[i - 1].X : 0)).ToArray()), U16(all.Select((p, i) => p.Y - (i > 0 ? all[i - 1].Y : 0)).ToArray()));
        return body.Length % 2 == 0 ? body : [.. body, 0];
    }

    private static (int, int, bool)[] Box(int x0, int y0, int x1, int y1) => [(x0, y0, true), (x0, y1, true), (x1, y1, true), (x1, y0, true)];
    /// <summary>Only control points: the curve goes through the middle of each side.</summary>
    private static (int, int, bool)[] Round(int x0, int y0, int x1, int y1, bool turned = false)
    {
        (int, int, bool)[] r = [(x0, y0, false), (x0, y1, false), (x1, y1, false), (x1, y0, false)];
        return turned ? r.Reverse().ToArray() : r;
    }

    public static byte[] TrueType(int embedding = 0)
    {
        byte[][] glyphs = [[], Simple(Box(100, 0, 500, 700)), Simple(Box(100, 0, 300, 700), Box(100, 200, 500, 500)),
            [.. U16(-1, 200, 0, 600, 700, 3, 1, 100, 50)], Simple(Round(50, 0, 550, 500), Round(150, 100, 450, 400, turned: true)), [], Simple(Box(0, 0, 600, 800))];
        var loca = new List<uint> { 0 };
        foreach (var g in glyphs) loca.Add(loca[^1] + (uint)g.Length);
        return File("\0\u0001\0\0", ("glyf", Join(glyphs)), ("loca", U32(loca.ToArray())), ("OS/2", Join(U16(4, 0, 0, 0, embedding), new byte[80])));
    }

    /// <summary>The same letters as OpenType with cubic curves, subroutines and flex.</summary>
    public static byte[] OpenType()
    {
        static byte[] N(params int[] v) => v.SelectMany(x => new byte[] { 28, (byte)(x >> 8), (byte)x }).ToArray();
        static byte[] Index(params byte[][] items)
        {
            if (items.Length == 0) return U16(0);
            var offsets = new List<int> { 1 };
            foreach (var i in items) offsets.Add(offsets[^1] + i.Length);
            return Join(U16(items.Length), [2], U16(offsets.ToArray()), Join(items));
        }
        static byte[] Box(int x, int y, int w, int h) => Join(N(x, y), [21], N(h), [7], N(w, -h), [6]); // rmoveto vlineto hlineto
        byte[] box = [.. Box(100, 0, 400, 700), 11];
        byte[] Ring(int x, int y, int r, int up = 1) // up = -1 runs the other way round, which makes a hole
        {
            int k = (int)(r * 0.5523f), c = r - k, uk = k * up, uc = c * up;
            return Join(N(x, y), [21], N(0, uk, c, uc, k, 0, k, 0, c, -uc, 0, -uk, 0, -uk, -c, -uc, -k, 0, -k, 0, -c, uc, 0, uk), [8]);
        }
        var letters = Index([14], [.. N(700, -107), 10, 14], [.. Box(100, 0, 200, 700), .. Box(-200, 200, 400, 300), 14],
            [.. Box(200, 50, 400, 700), 14], [.. Ring(50, 250, 250), .. Ring(100, 0, 150, up: -1), 14], [14], [.. Box(0, 0, 600, 800), 14]);
        var local = Index(box);
        byte[] names = Index("Test"u8.ToArray()), strings = Index(), global = Index();
        // Offsets are written with a fixed length, so the size of the top part is known before.
        static byte[] Long(int v) => Join([29], U32((uint)v));
        int topLength = 5 + 1 + 5 + 5 + 1, start = 4 + names.Length + (2 + 1 + 4 + topLength) + strings.Length + global.Length;
        byte[] own = [.. Long(6), 19];
        var top = Join(Long(start), [17], Long(own.Length), Long(start + letters.Length), [18]);
        return File("OTTO", ("CFF ", Join([1, 0, 4, 2], names, Index(top), strings, global, letters, own, local)));
    }

    private static byte[] File(string kind, params (string Tag, byte[] Data)[] outlines)
    {
        int glyphs = Characters.Length + 1;
        var cmap = Join(U16(0, 1, 3, 10), U32(12), U16(12, 0), U32((uint)(16 + Characters.Length * 12), 0, (uint)Characters.Length),
            Join(Characters.Select((c, i) => (c, i)).OrderBy(p => p.c).Select(p => U32(p.c, p.c, (uint)p.i + 1)).ToArray()));
        var head = new byte[54];
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), 1000);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(50), 1);
        var hhea = Join(U32(0x00010000), U16(800, -200, 100), new byte[24], U16(1));
        var tables = outlines.Concat([("cmap", cmap), ("head", head), ("hhea", hhea), ("hmtx", Join(U16(Advance, 0), new byte[glyphs * 2])), ("maxp", Join(U32(0x00005000), U16(glyphs)))]).ToList();
        int at = 12 + tables.Count * 16;
        var list = new List<byte>(Join(Encoding.Latin1.GetBytes(kind), U16(tables.Count, 0, 0, 0)));
        foreach (var (tag, data) in tables) { list.AddRange(Join(Encoding.ASCII.GetBytes(tag), U32(0, (uint)at, (uint)data.Length))); at += data.Length; }
        return [.. list, .. tables.SelectMany(t => t.Item2)];
    }
}
