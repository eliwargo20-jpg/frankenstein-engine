using System.Numerics;

namespace Tessera.Rendering2D;

/// <summary>
/// The outlines of an OpenType font in the Compact Font Format: a program for each letter, written in Type 2 charstrings. The program
/// can only draw; its length, depth and stack are limited.
/// </summary>
internal sealed class CffOutlines
{
    private const int MaxSteps = 200_000, MaxDepth = 10, MaxStack = 513;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly (int Start, int Length)[] _letters, _global;
    private readonly (int Start, int Length)[][] _local;
    private readonly byte[]? _fontOf; // which local subroutines a letter uses, in fonts made of several

    public CffOutlines(ReadOnlyMemory<byte> data)
    {
        _data = data;
        int at = Byte(2);
        Index(ref at); // names
        var tops = Index(ref at);
        Index(ref at); // strings
        _global = Index(ref at);
        if (tops.Length == 0) throw Damaged();
        var top = Dict(tops[0]);
        if (top.TryGetValue(1206, out var type) && type is [var t, ..] && t != 2) throw new InvalidDataException("The letters of this font are of an old kind that can't be read.");
        int letters = Number(top, 17);
        _letters = Index(ref letters);
        if (top.ContainsKey(1236)) // made of several fonts
        {
            int list = Number(top, 1236), select = Number(top, 1237);
            _local = Index(ref list).Select(f => Local(Dict(f))).ToArray();
            _fontOf = Select(select, _letters.Length);
        }
        else _local = [Local(top)];
    }

    private static InvalidDataException Damaged() => new("This font is damaged.");

    private byte Byte(int at) => at >= 0 && at < _data.Length ? _data.Span[at] : throw Damaged();
    private int U16(int at) => Byte(at) << 8 | Byte(at + 1);

    private static int Number(Dictionary<int, double[]> dict, int key) => dict.TryGetValue(key, out var v) && v.Length > 0 && v[^1] is >= 0 and < int.MaxValue ? (int)v[^1] : throw Damaged();

    private (int Start, int Length)[] Index(ref int at)
    {
        int count = U16(at);
        at += 2;
        if (count == 0) return [];
        int size = Byte(at++);
        if (size is < 1 or > 4) throw Damaged();
        int offsets = at, start = at + (count + 1) * size - 1;
        long Read(int i) { long v = 0; for (int b = 0; b < size; b++) v = v << 8 | Byte(offsets + i * size + b); return v; }
        var items = new (int, int)[count];
        long from = Read(0);
        for (int i = 0; i < count; i++)
        {
            long to = Read(i + 1);
            if (from < 1 || to < from || start + to > _data.Length) throw Damaged();
            items[i] = ((int)(start + from), (int)(to - from));
            from = to;
        }
        at = (int)(start + from);
        return items;
    }

    private Dictionary<int, double[]> Dict((int Start, int Length) part)
    {
        var dict = new Dictionary<int, double[]>();
        var values = new List<double>();
        for (int at = part.Start, end = part.Start + part.Length; at < end;)
        {
            int b = Byte(at++);
            if (b <= 21)
            {
                if (b == 12) b = 1200 + Byte(at++);
                dict[b] = values.ToArray();
                values.Clear();
            }
            else if (b == 28) { values.Add((short)U16(at)); at += 2; }
            else if (b == 29) { values.Add(U16(at) << 16 | U16(at + 2)); at += 4; }
            else if (b == 30)
            {
                var text = new System.Text.StringBuilder();
                for (bool more = true; more && text.Length < 64;)
                {
                    int two = Byte(at++);
                    foreach (int n in new[] { two >> 4, two & 15 })
                    {
                        if (n == 15) { more = false; break; }
                        text.Append(n switch { < 10 => ((char)('0' + n)).ToString(), 10 => ".", 11 => "E", 12 => "E-", 14 => "-", _ => "" });
                    }
                }
                values.Add(double.TryParse(text.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0);
            }
            else if (b is >= 32 and <= 246) values.Add(b - 139);
            else if (b is >= 247 and <= 250) values.Add((b - 247) * 256 + Byte(at++) + 108);
            else if (b is >= 251 and <= 254) values.Add(-(b - 251) * 256 - Byte(at++) - 108);
            else throw Damaged();
        }
        return dict;
    }

    private (int, int)[] Local(Dictionary<int, double[]> font)
    {
        if (!font.TryGetValue(18, out var v) || v.Length < 2 || v[0] < 0 || v[1] < 0 || v[0] + v[1] > _data.Length) return [];
        int start = (int)v[1];
        var own = Dict((start, (int)v[0]));
        if (!own.ContainsKey(19)) return [];
        int at = start + Number(own, 19);
        return Index(ref at);
    }

    private byte[] Select(int at, int letters)
    {
        var fonts = new byte[letters];
        if (Byte(at) == 0) { for (int i = 0; i < letters; i++) fonts[i] = Byte(at + 1 + i); return fonts; }
        if (Byte(at) != 3) throw Damaged();
        for (int r = 0, n = U16(at + 1); r < n; r++)
            for (int i = U16(at + 3 + r * 3), end = Math.Min(U16(at + 6 + r * 3), letters); i < end; i++) fonts[i] = Byte(at + 5 + r * 3);
        return fonts;
    }

    public void Draw(int letter, OutlineBuilder path)
    {
        if (letter < 0 || letter >= _letters.Length) return;
        int font = _fontOf?[letter] ?? 0;
        new Pen(this, path, font < _local.Length ? _local[font] : []).Run(_letters[letter], 0);
    }

    /// <summary>Runs the program of one letter.</summary>
    private sealed class Pen(CffOutlines cff, OutlineBuilder path, (int Start, int Length)[] local)
    {
        private readonly List<float> _stack = [];
        private Vector2 _at;
        private int _hints, _steps;

        private void Move(float x, float y) { _at += new Vector2(x, y); path.Move(_at); }
        private void Line(float x, float y) { _at += new Vector2(x, y); path.Line(_at); }
        private void Curve(float ax, float ay, float bx, float by, float cx, float cy)
        {
            var a = _at + new Vector2(ax, ay);
            var b = a + new Vector2(bx, by);
            _at = b + new Vector2(cx, cy);
            path.Cubic(a, b, _at);
        }

        private float S(int i) => i >= 0 && i < _stack.Count ? _stack[i] : throw Damaged();
        private int Pop()
        {
            int v = (int)S(_stack.Count - 1);
            _stack.RemoveAt(_stack.Count - 1);
            return v;
        }

        /// <returns>True when the letter is finished.</returns>
        public bool Run((int Start, int Length) code, int depth)
        {
            if (depth > MaxDepth) throw Damaged();
            for (int at = code.Start, end = code.Start + code.Length; at < end;)
            {
                if (++_steps > MaxSteps) throw Damaged();
                int b = cff.Byte(at++), n = _stack.Count;
                if (b >= 32 || b == 28)
                {
                    if (n >= MaxStack) throw Damaged();
                    if (b == 28) { _stack.Add((short)cff.U16(at)); at += 2; }
                    else if (b <= 246) _stack.Add(b - 139);
                    else if (b <= 250) _stack.Add((b - 247) * 256 + cff.Byte(at++) + 108);
                    else if (b <= 254) _stack.Add(-(b - 251) * 256 - cff.Byte(at++) - 108);
                    else { _stack.Add((cff.U16(at) << 16 | cff.U16(at + 2)) / 65536f); at += 4; }
                    continue;
                }
                switch (b)
                {
                    case 1 or 3 or 18 or 23: _hints += n / 2; break;
                    case 19 or 20: _hints += n / 2; at += (_hints + 7) / 8; break;
                    // A width can come before the first command, so moves take their numbers from the end.
                    case 21: Move(S(n - 2), S(n - 1)); break;
                    case 22: Move(S(n - 1), 0); break;
                    case 4: Move(0, S(n - 1)); break;
                    case 5: for (int i = 0; i + 1 < n; i += 2) Line(S(i), S(i + 1)); break;
                    case 6 or 7:
                        for (int i = 0; i < n; i++) if ((i % 2 == 0) == (b == 6)) Line(S(i), 0); else Line(0, S(i));
                        break;
                    case 8: Curves(0, n); break;
                    case 24: Curves(0, n - 2); Line(S(n - 2), S(n - 1)); break;
                    case 25:
                        for (int i = 0; i + 7 < n; i += 2) Line(S(i), S(i + 1));
                        Curves(n - 6, n);
                        break;
                    case 26: // mostly upright
                        for (int i = n % 4, first = i; i + 3 < n; i += 4) Curve(i == first && first == 1 ? S(0) : 0, S(i), S(i + 1), S(i + 2), 0, S(i + 3));
                        break;
                    case 27: // mostly level
                        for (int i = n % 4, first = i; i + 3 < n; i += 4) Curve(S(i), i == first && first == 1 ? S(0) : 0, S(i + 1), S(i + 2), S(i + 3), 0);
                        break;
                    case 30 or 31:
                        bool level = b == 31;
                        for (int i = 0; i + 3 < n; i += 4, level = !level)
                        {
                            float last = n - i == 5 ? S(i + 4) : 0;
                            if (level) Curve(S(i), 0, S(i + 1), S(i + 2), last, S(i + 3));
                            else Curve(0, S(i), S(i + 1), S(i + 2), S(i + 3), last);
                        }
                        break;
                    case 10 or 29:
                        var subs = b == 10 ? local : cff._global;
                        int which = Pop() + (subs.Length < 1240 ? 107 : subs.Length < 33900 ? 1131 : 32768);
                        if (which < 0 || which >= subs.Length) throw Damaged();
                        if (Run(subs[which], depth + 1)) return true;
                        continue; // the numbers stay
                    case 11: return false;
                    case 14: return true;
                    case 12: Flex(cff.Byte(at++)); break;
                    default: throw Damaged();
                }
                _stack.Clear();
            }
            return false;
        }

        private void Curves(int from, int to) { for (int i = from; i + 5 < to; i += 6) Curve(S(i), S(i + 1), S(i + 2), S(i + 3), S(i + 4), S(i + 5)); }

        private void Flex(int kind)
        {
            switch (kind)
            {
                case 34: Curve(S(0), 0, S(1), S(2), S(3), 0); Curve(S(4), 0, S(5), -S(2), S(6), 0); break;
                case 35: Curves(0, 12); break;
                case 36: Curve(S(0), S(1), S(2), S(3), S(4), 0); Curve(S(5), 0, S(6), S(7), S(8), -(S(1) + S(3) + S(7))); break;
                case 37:
                    float x = S(0) + S(2) + S(4) + S(6) + S(8), y = S(1) + S(3) + S(5) + S(7) + S(9);
                    bool level = MathF.Abs(x) > MathF.Abs(y);
                    Curves(0, 6);
                    Curve(S(6), S(7), S(8), S(9), level ? S(10) : -x, level ? -y : S(10));
                    break;
                default: throw new InvalidDataException("A letter of this font uses a command that can't be drawn.");
            }
        }
    }
}
