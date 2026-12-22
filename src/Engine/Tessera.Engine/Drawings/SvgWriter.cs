using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml;

namespace Tessera.Drawings;

/// <summary>Writes a vector costume as an SVG picture for browsers and other drawing programs.</summary>
public static class SvgWriter
{
    private const string Ns = "http://www.w3.org/2000/svg";

    public static string Write(Costume costume, int width, int height)
    {
        if (costume.Kind != CostumeKind.Vector) throw new ArgumentException("Only vector costumes can be written as SVG.");
        var text = new Utf8Writer();
        using (var x = XmlWriter.Create(text, new XmlWriterSettings { Indent = true }))
        {
            x.WriteStartElement("svg", Ns);
            x.WriteAttributeString("width", N(width));
            x.WriteAttributeString("height", N(height));
            x.WriteAttributeString("viewBox", $"0 0 {N(width)} {N(height)}");
            int gradients = 0;
            foreach (var layer in costume.Layers)
            {
                if (!layer.Visible) continue;
                x.WriteStartElement("g", Ns);
                x.WriteAttributeString("id", layer.Id);
                Opacity(x, layer.Opacity);
                if (layer.Blend != LayerBlend.Normal) x.WriteAttributeString("style", "mix-blend-mode:" + (layer.Blend == LayerBlend.Add ? "plus-lighter" : layer.Blend.ToString().ToLowerInvariant()));
                foreach (var i in layer.Items) Item(x, i, ref gradients);
                x.WriteEndElement();
            }
            x.WriteEndElement();
        }
        return text.ToString();
    }

    private sealed class Utf8Writer() : StringWriter(CultureInfo.InvariantCulture) { public override Encoding Encoding => Encoding.UTF8; }

    private static string N(float v) => Math.Round(v, 3).ToString(CultureInfo.InvariantCulture);
    private static void Opacity(XmlWriter x, float o) { if (o < 1) x.WriteAttributeString("opacity", N(o)); }

    private static void Item(XmlWriter x, DrawItem item, ref int gradients)
    {
        switch (item)
        {
            case DrawGroupItem g:
                x.WriteStartElement("g", Ns);
                Opacity(x, g.Opacity);
                foreach (var i in g.Items) Item(x, i, ref gradients);
                x.WriteEndElement();
                break;
            case DrawTextItem t:
                var m = t.Matrix;
                x.WriteStartElement("text", Ns);
                x.WriteAttributeString("transform", $"matrix({N(m.M11)} {N(m.M12)} {N(m.M21)} {N(m.M22)} {N(m.M31)} {N(m.M32)})");
                x.WriteAttributeString("font-family", t.Font);
                x.WriteAttributeString("font-size", N(t.FontSize));
                if (t.Bold) x.WriteAttributeString("font-weight", "bold");
                if (t.Italic) x.WriteAttributeString("font-style", "italic");
                Paint(x, "fill", t.Color);
                Opacity(x, t.Opacity);
                x.WriteAttributeString("xml", "space", null, "preserve");
                var lines = t.Text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    x.WriteStartElement("tspan", Ns);
                    x.WriteAttributeString("x", "0");
                    x.WriteAttributeString("y", N(t.FontSize * (1 + i * DrawTextItem.LineHeight)));
                    x.WriteString(lines[i]);
                    x.WriteEndElement();
                }
                x.WriteEndElement();
                break;
            case DrawPathItem p:
                string? gradient = null;
                if (p.Fill.Kind is PaintKind.Linear or PaintKind.Radial && p.Bounds is { } box)
                {
                    bool round = p.Fill.Kind == PaintKind.Radial;
                    var (from, to) = p.Fill.Line(box);
                    gradient = $"gradient{++gradients}";
                    x.WriteStartElement(round ? "radialGradient" : "linearGradient", Ns);
                    x.WriteAttributeString("id", gradient);
                    x.WriteAttributeString("gradientUnits", "userSpaceOnUse");
                    foreach (var (name, value) in round ? new[] { ("cx", from.X), ("cy", from.Y), ("r", Vector2.Distance(from, to)) } : [("x1", from.X), ("y1", from.Y), ("x2", to.X), ("y2", to.Y)])
                        x.WriteAttributeString(name, N(value));
                    foreach (var (at, color) in new[] { ("0", p.Fill.A), ("1", p.Fill.B) })
                    {
                        x.WriteStartElement("stop", Ns);
                        x.WriteAttributeString("offset", at);
                        Paint(x, "stop-color", color, "stop-opacity");
                        x.WriteEndElement();
                    }
                    x.WriteEndElement();
                }
                x.WriteStartElement("path", Ns);
                x.WriteAttributeString("d", PathData(p.Contours));
                x.WriteAttributeString("fill-rule", "evenodd");
                if (gradient is not null) x.WriteAttributeString("fill", $"url(#{gradient})");
                else if (p.Fill.Kind == PaintKind.None) x.WriteAttributeString("fill", "none");
                else Paint(x, "fill", p.Fill.A);
                if (p.Stroke.Visible)
                {
                    Paint(x, "stroke", p.Stroke.Color);
                    x.WriteAttributeString("stroke-width", N(p.Stroke.Width));
                    x.WriteAttributeString("stroke-linecap", p.Stroke.Cap switch { LineCap.Flat => "butt", LineCap.Square => "square", _ => "round" });
                    x.WriteAttributeString("stroke-linejoin", p.Stroke.Join switch { LineJoin.Sharp => "miter", LineJoin.Cut => "bevel", _ => "round" });
                    if (p.Stroke.Dashes is { } dashes) x.WriteAttributeString("stroke-dasharray", $"{N(dashes.On)} {N(dashes.Off)}");
                }
                Opacity(x, p.Opacity);
                x.WriteEndElement();
                break;
        }
    }

    private static void Paint(XmlWriter x, string name, Rgba c, string? opacity = null)
    {
        x.WriteAttributeString(name, (c with { A = 255 }).ToString());
        if (c.A < 255) x.WriteAttributeString(opacity ?? name + "-opacity", N(c.A / 255f));
    }

    public static string PathData(IEnumerable<DrawContour> contours)
    {
        var s = new StringBuilder();
        void Point(Vector2 p) => s.Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(' ');
        foreach (var c in contours)
        {
            if (c.Nodes.Count == 0) continue;
            s.Append("M ");
            Point(c.Nodes[0].At);
            for (int i = 0; i < c.Segments; i++)
            {
                var (_, b, d, e) = c.Segment(i);
                if (c.IsStraight(i)) { s.Append("L "); Point(e); }
                else { s.Append("C "); Point(b); Point(d); Point(e); }
            }
            if (c.Closed) s.Append("Z ");
        }
        return s.ToString().TrimEnd();
    }
}
