using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Tessera.Drawings;

/// <summary>
/// Reads the shapes of an SVG picture so that they can be edited: paths, the basic shapes, groups, text, colors and simple gradients.
/// What it doesn't know (filters, masks, patterns, embedded pictures, …) is left out and listed. Nothing outside the file is ever loaded.
/// </summary>
public static partial class SvgReader
{
    public const int MaxCharacters = 20_000_000;

    /// <param name="Items">The shapes, from back to front.</param>
    /// <param name="Width">Size of the picture.</param>
    /// <param name="Height">Size of the picture.</param>
    /// <param name="LeftOut">What could not be read, in plain words.</param>
    public sealed record Result(List<DrawItem> Items, float Width, float Height, IReadOnlyList<string> LeftOut);

    private sealed record Style(DrawPaint Fill, string? FillUrl, Rgba Stroke, float StrokeWidth, LineCap Cap, LineJoin Join, LineDash Dash, float FillOpacity, float StrokeOpacity,
        string Font, float FontSize, bool Bold, bool Italic, Rgba Current);

    /// <summary>Throws <see cref="InvalidDataException"/> when the text is not an SVG picture.</summary>
    public static Result Read(string svg)
    {
        if (svg.Length > MaxCharacters) throw new InvalidDataException("The SVG file is too large.");
        XElement root;
        try
        {
            // No DTD and no resolver: a file must not make the editor read other files or expand endlessly.
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxCharacters });
            root = XDocument.Load(reader).Root!;
        }
        catch (XmlException ex) { throw new InvalidDataException($"This is not a valid SVG file: {ex.Message}"); }
        if (root.Name.LocalName != "svg") throw new InvalidDataException("This is not an SVG picture.");

        var box = Numbers(root.Attribute("viewBox")?.Value);
        float width = Length(root, "width", box.Count == 4 ? box[2] : 300), height = Length(root, "height", box.Count == 4 ? box[3] : 150);
        if (root.Attribute("width")?.Value.Contains('%') == true && box.Count == 4) width = box[2];
        if (root.Attribute("height")?.Value.Contains('%') == true && box.Count == 4) height = box[3];
        if (!(width > 0) || !(height > 0)) throw new InvalidDataException("The SVG picture has no size.");
        var matrix = Matrix3x2.Identity;
        if (box.Count == 4 && box[2] > 0 && box[3] > 0)
        {
            float scale = Math.Min(width / box[2], height / box[3]);
            matrix = Matrix3x2.CreateTranslation(-box[0], -box[1]) * Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation((width - box[2] * scale) / 2, (height - box[3] * scale) / 2);
        }
        var work = new Work(root);
        var items = work.Children(root, work.Apply(root, new(DrawPaint.Solid(Rgba.Black), null, default, 1, LineCap.Flat, LineJoin.Sharp, LineDash.Solid, 1, 1, "Arial", 16, false, false, Rgba.Black)), 0);
        foreach (var i in items) i.Transform(matrix);
        return new(items, width, height, work.LeftOut.Order().ToList());
    }

    private sealed class Work(XElement root)
    {
        public readonly HashSet<string> LeftOut = [];
        private readonly Dictionary<string, XElement> _byId = root.DescendantsAndSelf().Where(e => e.Attribute("id") is not null).GroupBy(e => e.Attribute("id")!.Value).ToDictionary(g => g.Key, g => g.First());
        private int _count;

        public List<DrawItem> Children(XElement parent, Style style, int depth)
        {
            var list = new List<DrawItem>();
            if (depth > Drawing.MaxDepth) { LeftOut.Add("groups that are too deep in other groups"); return list; }
            foreach (var e in parent.Elements())
                if (One(e, style, depth) is { } made) list.Add(made);
            return list;
        }

        private DrawItem? One(XElement e, Style parent, int depth)
        {
            if (++_count > Drawing.MaxItems) { LeftOut.Add($"everything after the first {Drawing.MaxItems} shapes"); return null; }
            if (Get(e, "display") == "none" || Get(e, "visibility") == "hidden") return null;
            var style = Apply(e, parent);
            foreach (var name in new[] { "filter", "mask", "clip-path" }) if (Get(e, name) is { } v && v != "none") LeftOut.Add(name switch { "filter" => "filters", "mask" => "masks", _ => "clip paths" });
            DrawItem? item;
            switch (e.Name.LocalName)
            {
                case "g" or "a" or "svg" or "switch":
                    var inside = Children(e, style, depth + 1);
                    item = inside.Count switch { 0 => null, 1 when Opacity(e) >= 1 => inside[0], _ => new DrawGroupItem(inside) };
                    break;
                case "path": item = Shape(style, Path(e.Attribute("d")?.Value ?? "")); break;
                case "rect":
                {
                    float x = Length(e, "x"), y = Length(e, "y"), r = Math.Max(Length(e, "rx"), Length(e, "ry"));
                    item = Shape(style, [DrawShapes.Rectangle(new(new(x, y), new(x + Length(e, "width"), y + Length(e, "height"))), r)]);
                    break;
                }
                case "circle" or "ellipse":
                {
                    var c = new Vector2(Length(e, "cx"), Length(e, "cy"));
                    var r = e.Name.LocalName == "circle" ? new Vector2(Length(e, "r")) : new Vector2(Length(e, "rx"), Length(e, "ry"));
                    item = Shape(style, [DrawShapes.Ellipse(new(c - r, c + r))]);
                    break;
                }
                case "line": item = Shape(style, [DrawShapes.Line(new(Length(e, "x1"), Length(e, "y1")), new(Length(e, "x2"), Length(e, "y2")))]); break;
                case "polyline" or "polygon":
                    var n = Numbers(e.Attribute("points")?.Value);
                    item = n.Count < 4 ? null : Shape(style, [new DrawContour(e.Name.LocalName == "polygon", Enumerable.Range(0, n.Count / 2).Select(i => new DrawNode(new(n[i * 2], n[i * 2 + 1]))))]);
                    break;
                case "text":
                    var text = string.Join("\n", e.Elements().Any(t => t.Name.LocalName == "tspan") ? e.Elements().Where(t => t.Name.LocalName == "tspan").Select(t => t.Value) : [e.Value.Trim()]);
                    if (text.Length == 0) return null;
                    var first = e.Elements().FirstOrDefault(t => t.Name.LocalName == "tspan");
                    item = new DrawTextItem
                    {
                        Text = text, Font = style.Font, FontSize = Math.Clamp(style.FontSize, 1, 2000), Bold = style.Bold, Italic = style.Italic, Color = style.Fill.A,
                        Matrix = Matrix3x2.CreateTranslation(Length(e, "x", first is null ? 0 : Length(first, "x")), Length(e, "y", first is null ? 0 : Length(first, "y")) - style.FontSize),
                        Size = new(text.Split('\n').Max(l => l.Length) * style.FontSize * 0.55f, text.Split('\n').Length * style.FontSize * DrawTextItem.LineHeight),
                    };
                    break;
                case "defs" or "title" or "desc" or "metadata" or "linearGradient" or "radialGradient" or "namedview" or "symbol" or "marker": return null;
                case "image": LeftOut.Add("embedded pictures"); return null;
                case "use": LeftOut.Add("copies made with \"use\""); return null;
                case "style": LeftOut.Add("style sheets"); return null;
                default: LeftOut.Add($"\"{e.Name.LocalName}\""); return null;
            }
            if (item is null) return null;
            item.Opacity *= Opacity(e);
            if (e.Attribute("transform")?.Value is { } t2) item.Transform(Transform(t2));
            return item;
        }

        private static float Opacity(XElement e) => Get(e, "opacity") is { } o && Numbers(o) is [var v, ..] ? Math.Clamp(v, 0, 1) : 1;

        private DrawPathItem? Shape(Style s, List<DrawContour> contours)
        {
            contours.RemoveAll(c => c.Nodes.Count == 0);
            if (contours.Count == 0) return null;
            var fill = s.Fill;
            if (s.FillUrl is { } url) fill = Gradient(url) ?? DrawPaint.None;
            fill = fill with { A = Fade(fill.A, s.FillOpacity), B = Fade(fill.B, s.FillOpacity) };
            return new DrawPathItem(contours) { Fill = fill, Stroke = s.Stroke.A == 0 ? DrawStroke.None : new(Fade(s.Stroke, s.StrokeOpacity), s.StrokeWidth, s.Cap, s.Join, s.Dash) };
        }

        private static Rgba Fade(Rgba c, float o) => c with { A = (byte)MathF.Round(c.A * Math.Clamp(o, 0, 1)) };

        /// <summary>The first and last color of a gradient.</summary>
        private DrawPaint? Gradient(string id)
        {
            if (!_byId.TryGetValue(id, out var g) || g.Name.LocalName is not ("linearGradient" or "radialGradient")) { LeftOut.Add("patterns"); return null; }
            var from = g;
            for (int i = 0; i < 8 && !from.Elements().Any(e => e.Name.LocalName == "stop"); i++)
                if (from.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value.TrimStart('#') is { } next && _byId.TryGetValue(next, out var other)) from = other; else break;
            var stops = from.Elements().Where(e => e.Name.LocalName == "stop").Select(e =>
                Fade(ParseColor(Get(e, "stop-color") ?? "black", Rgba.Black) ?? Rgba.Black, Numbers(Get(e, "stop-opacity")) is [var o, ..] ? o : 1)).ToList();
            if (stops.Count == 0) return null;
            if (stops.Count > 2) LeftOut.Add("the middle colors of gradients");
            if (stops.Count == 1) return DrawPaint.Solid(stops[0]);
            if (g.Name.LocalName == "radialGradient") return new(PaintKind.Radial, stops[0], stops[^1]);
            var d = new Vector2(Length(g, "x2", 1) - Length(g, "x1"), Length(g, "y2") - Length(g, "y1"));
            return new(PaintKind.Linear, stops[0], stops[^1], MathF.Atan2(d.Y, d.X) * 180 / MathF.PI);
        }

        public Style Apply(XElement e, Style s)
        {
            if (Get(e, "color") is { } current && ParseColor(current, s.Current) is { } cc) s = s with { Current = cc };
            if (Get(e, "fill") is { } fill && fill != "inherit")
            {
                if (Url().Match(fill) is { Success: true } m) s = s with { FillUrl = m.Groups[1].Value };
                else s = s with { FillUrl = null, Fill = fill == "none" ? DrawPaint.None : ParseColor(fill, s.Current) is { } c ? DrawPaint.Solid(c) : Unknown(fill, s.Fill) };
            }
            if (Get(e, "stroke") is { } stroke && stroke != "inherit")
            {
                if (Url().IsMatch(stroke)) LeftOut.Add("lines with gradients");
                else s = s with { Stroke = stroke == "none" ? default : ParseColor(stroke, s.Current) ?? Rgba.Black };
            }
            if (Numbers(Get(e, "stroke-width")) is [var w, ..]) s = s with { StrokeWidth = Math.Max(0, w) };
            if (Numbers(Get(e, "fill-opacity")) is [var fo, ..]) s = s with { FillOpacity = fo };
            if (Numbers(Get(e, "stroke-opacity")) is [var so, ..]) s = s with { StrokeOpacity = so };
            if (Get(e, "stroke-linecap") is { } cap) s = s with { Cap = cap switch { "round" => LineCap.Round, "square" => LineCap.Square, _ => LineCap.Flat } };
            if (Get(e, "stroke-linejoin") is { } join) s = s with { Join = join switch { "round" => LineJoin.Round, "bevel" => LineJoin.Cut, _ => LineJoin.Sharp } };
            if (Get(e, "stroke-dasharray") is { } dash) s = s with { Dash = dash == "none" || Numbers(dash) is not [var on, ..] ? LineDash.Solid : on < s.StrokeWidth ? LineDash.Dotted : LineDash.Dashed };
            if (Get(e, "font-family") is { } font) s = s with { Font = font.Split(',')[0].Trim(' ', '"', '\'') };
            if (Numbers(Get(e, "font-size")) is [var size, ..]) s = s with { FontSize = size };
            if (Get(e, "font-weight") is { } weight) s = s with { Bold = weight is "bold" or "bolder" || int.TryParse(weight, out var h) && h >= 600 };
            if (Get(e, "font-style") is { } slant) s = s with { Italic = slant is "italic" or "oblique" };
            return s;

            DrawPaint Unknown(string text, DrawPaint keep) { LeftOut.Add($"the color \"{(text.Length > 30 ? text[..30] : text)}\""); return keep; }
        }
    }

    // ------------------------------------------------------------------------------------------------ small readers

    /// <summary>A property from the style attribute, or else the attribute of that name.</summary>
    private static string? Get(XElement e, string name)
    {
        if (e.Attribute("style")?.Value is { } style)
            foreach (var part in style.Split(';'))
                if (part.Split(':', 2) is [var key, var value] && key.Trim() == name) return value.Replace("!important", "").Trim();
        return e.Attribute(name)?.Value.Trim();
    }

    private static float Length(XElement e, string name, float fallback = 0) => Numbers(e.Attribute(name)?.Value) is [var v, ..] ? v : fallback;

    [GeneratedRegex(@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")] private static partial Regex Number();
    [GeneratedRegex(@"^url\(\s*['""]?#([^'"")]+)['""]?\s*\)")] private static partial Regex Url();
    [GeneratedRegex(@"(\w+)\s*\(([^)]*)\)")] private static partial Regex Function();

    private static List<float> Numbers(string? text)
    {
        var list = new List<float>();
        if (text is not null)
            foreach (Match m in Number().Matches(text))
                if (float.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v)) list.Add(Math.Clamp(v, -1e6f, 1e6f));
        return list;
    }

    private static Rgba? ParseColor(string text, Rgba current)
    {
        text = text.Trim();
        if (text.StartsWith('#'))
        {
            if (text.Length == 5) text = string.Concat(text.Select((c, i) => i == 0 ? "#" : $"{c}{c}"));
            return Rgba.TryParse(text, out var hex) ? hex : null;
        }
        if (text.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) return current;
        if (text.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return default(Rgba);
        if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase) && Numbers(text) is { Count: >= 3 } n)
        {
            float by = text.Contains('%') ? 2.55f : 1;
            byte B(float v) => (byte)Math.Clamp(MathF.Round(v), 0, 255);
            return new(B(n[0] * by), B(n[1] * by), B(n[2] * by), n.Count > 3 ? B(n[3] * 255) : (byte)255);
        }
        var named = System.Drawing.Color.FromName(text);
        return named.IsKnownColor && !named.IsSystemColor ? new(named.R, named.G, named.B, named.A) : null;
    }

    private static Matrix3x2 Transform(string text)
    {
        var all = Matrix3x2.Identity;
        foreach (Match m in Function().Matches(text))
        {
            var n = Numbers(m.Groups[2].Value);
            float A(int i, float fallback = 0) => i < n.Count ? n[i] : fallback;
            const float degrees = MathF.PI / 180;
            all = m.Groups[1].Value switch
            {
                "matrix" when n.Count == 6 => new Matrix3x2(n[0], n[1], n[2], n[3], n[4], n[5]),
                "translate" => Matrix3x2.CreateTranslation(A(0), A(1)),
                "scale" => Matrix3x2.CreateScale(A(0, 1), A(1, A(0, 1))),
                "rotate" => Matrix3x2.CreateRotation(A(0) * degrees, new Vector2(A(1), A(2))),
                "skewX" => Matrix3x2.CreateSkew(A(0) * degrees, 0),
                "skewY" => Matrix3x2.CreateSkew(0, A(0) * degrees),
                _ => Matrix3x2.Identity,
            } * all;
        }
        return all;
    }

    /// <summary>Reads path data. Like browsers, it keeps what comes before a mistake.</summary>
    public static List<DrawContour> Path(string d)
    {
        var list = new List<DrawContour>();
        DrawContour? now = null;
        Vector2 at = default, start = default, handle = default;
        char command = ' ', before = ' ';
        int i = 0;
        void Skip() { while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++; }
        bool Read(out float v)
        {
            Skip();
            var m = Number().Match(d, i);
            v = 0;
            if (!m.Success || m.Index != i) return false;
            i += m.Length;
            return float.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && float.IsFinite(v);
        }
        bool Flag(out bool v) { Skip(); v = i < d.Length && d[i] == '1'; return i < d.Length && d[i++] is '0' or '1'; }
        bool Point(bool relative, out Vector2 p)
        {
            p = default;
            if (!Read(out var x) || !Read(out var y)) return false;
            p = new Vector2(x, y) + (relative ? at : default);
            return true;
        }
        DrawContour Open()
        {
            if (now is not null) return now;
            list.Add(now = new DrawContour());
            now.Nodes.Add(new(at));
            start = at;
            return now;
        }
        void Curve(Vector2 b, Vector2 c, Vector2 to)
        {
            var n = Open().Nodes;
            n[^1] = n[^1] with { Out = b - at };
            n.Add(new(to, c - to));
            at = to;
        }
        while (true)
        {
            Skip();
            if (i >= d.Length) break;
            if (char.IsLetter(d[i])) command = d[i++];
            else if (command is 'Z' or 'z' or ' ') break;
            bool rel = char.IsLower(command);
            char kind = char.ToUpperInvariant(command);
            bool ok = true;
            switch (kind)
            {
                case 'M':
                    if (ok = Point(rel, out var m)) { now = null; at = m; Open(); command = rel ? 'l' : 'L'; }
                    break;
                case 'L': if (ok = Point(rel, out var l)) { Open().Nodes.Add(new(l)); at = l; } break;
                case 'H': if (ok = Read(out var x)) { var p = new Vector2(rel ? at.X + x : x, at.Y); Open().Nodes.Add(new(p)); at = p; } break;
                case 'V': if (ok = Read(out var y)) { var p = new Vector2(at.X, rel ? at.Y + y : y); Open().Nodes.Add(new(p)); at = p; } break;
                case 'C': if (ok = Point(rel, out var c1) & Point(rel, out var c2) & Point(rel, out var c3)) { handle = c2; Curve(c1, c2, c3); } break;
                case 'S': if (ok = Point(rel, out var s2) & Point(rel, out var s3)) { var s1 = before is 'C' or 'S' ? at * 2 - handle : at; handle = s2; Curve(s1, s2, s3); } break;
                case 'Q': if (ok = Point(rel, out var q1) & Point(rel, out var q2)) { handle = q1; Curve(at + (q1 - at) * (2 / 3f), q2 + (q1 - q2) * (2 / 3f), q2); } break;
                case 'T': if (ok = Point(rel, out var t2)) { var t1 = before is 'Q' or 'T' ? at * 2 - handle : at; handle = t1; Curve(at + (t1 - at) * (2 / 3f), t2 + (t1 - t2) * (2 / 3f), t2); } break;
                case 'A':
                    if (ok = Read(out var rx) & Read(out var ry) & Read(out var turn) & Flag(out var large) & Flag(out var sweep) & Point(rel, out var to))
                        foreach (var (a, b, c) in Arc(at, to, Math.Abs(rx), Math.Abs(ry), turn * MathF.PI / 180, large, sweep)) Curve(a, b, c);
                    break;
                case 'Z':
                    if (now is not null)
                    {
                        now.Closed = true;
                        var n = now.Nodes;
                        if (n.Count > 1 && Vector2.Distance(n[^1].At, n[0].At) < 1e-3f) { n[0] = n[0] with { In = n[^1].In }; n.RemoveAt(n.Count - 1); }
                        at = start;
                        now = null;
                    }
                    break;
                default: ok = false; break;
            }
            if (!ok) break;
            before = kind;
        }
        // Points whose handles make one straight line are smooth.
        foreach (var c in list)
            for (int k = 0; k < c.Nodes.Count; k++)
                if (c.Nodes[k] is { } n && n.In != default && n.Out != default && Vector2.Dot(Vector2.Normalize(n.In), Vector2.Normalize(n.Out)) < -0.999f) c.Nodes[k] = n with { Smooth = true };
        return list;
    }

    /// <summary>A part of an ellipse as curves, following the SVG specification (F.6.5).</summary>
    private static IEnumerable<(Vector2, Vector2, Vector2)> Arc(Vector2 from, Vector2 to, float rx, float ry, float turn, bool large, bool sweep)
    {
        if (from == to) yield break;
        if (rx < 1e-6f || ry < 1e-6f) { yield return (from, to, to); yield break; }
        var (sin, cos) = MathF.SinCos(turn);
        var half = (from - to) / 2;
        var p = new Vector2(cos * half.X + sin * half.Y, -sin * half.X + cos * half.Y);
        float fit = p.X * p.X / (rx * rx) + p.Y * p.Y / (ry * ry);
        if (fit > 1) (rx, ry) = (rx * MathF.Sqrt(fit), ry * MathF.Sqrt(fit));
        float down = rx * rx * p.Y * p.Y + ry * ry * p.X * p.X;
        float k = MathF.Sqrt(Math.Max(0, rx * rx * ry * ry / down - 1)) * (large == sweep ? -1 : 1);
        var c = new Vector2(k * rx * p.Y / ry, -k * ry * p.X / rx);
        var center = new Vector2(cos * c.X - sin * c.Y, sin * c.X + cos * c.Y) + (from + to) / 2;
        float a0 = MathF.Atan2((p.Y - c.Y) / ry, (p.X - c.X) / rx), a1 = MathF.Atan2((-p.Y - c.Y) / ry, (-p.X - c.X) / rx), sum = a1 - a0;
        if (sweep && sum < 0) sum += MathF.Tau;
        if (!sweep && sum > 0) sum -= MathF.Tau;
        int parts = Math.Max(1, (int)MathF.Ceiling(Math.Abs(sum) / (MathF.PI / 2) - 0.001f));
        float step = sum / parts, h = 4 / 3f * MathF.Tan(step / 4);
        Vector2 At(float x, float y) => new Vector2(cos * rx * x - sin * ry * y, sin * rx * x + cos * ry * y) + center;
        for (int i = 0; i < parts; i++)
        {
            float a = a0 + step * i, b = a + step;
            var (sa, ca) = MathF.SinCos(a);
            var (sb, cb) = MathF.SinCos(b);
            yield return (At(ca - h * sa, sa + h * ca), At(cb + h * sb, sb - h * cb), i == parts - 1 ? to : At(cb, sb));
        }
    }
}
