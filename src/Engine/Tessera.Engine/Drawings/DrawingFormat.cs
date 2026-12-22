using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Drawings;

/// <summary>
/// Reads and writes <c>.drawing.json</c> files. Reading is strict: when any part is wrong or not known, nothing is opened, so a
/// half-read drawing can never be saved over the whole one.
/// </summary>
public static class DrawingFormat
{
    private static readonly string[] RootKeys = ["formatVersion", "id", "name", "texture", "width", "height", "crisp", "origin", "costumes"];
    private static readonly string[] CostumeKeys = ["id", "name", "kind", "layers"];
    private static readonly string[] LayerKeys = ["id", "name", "visible", "locked", "opacity", "blend", "items", "pixels"];
    private static readonly string[] PathKeys = ["type", "id", "opacity", "fill", "stroke", "contours"];
    private static readonly string[] TextKeys = ["type", "id", "opacity", "text", "font", "fontSize", "bold", "italic", "color", "matrix", "size"];
    private static readonly string[] GroupKeys = ["type", "id", "opacity", "items"];

    // ------------------------------------------------------------------------------------------------ writing

    public static string Serialize(Drawing d) => Json.Format(new JsonObject
    {
        ["formatVersion"] = EngineInfo.FormatVersion,
        ["id"] = d.Id,
        ["name"] = d.Name,
        ["texture"] = d.Texture,
        ["width"] = d.Width,
        ["height"] = d.Height,
        ["crisp"] = d.Crisp,
        ["origin"] = Json.Vec(d.Origin),
        ["costumes"] = new JsonArray(d.Costumes.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id,
            ["name"] = c.Name,
            ["kind"] = c.Kind.ToString(),
            ["layers"] = new JsonArray(c.Layers.Select(l =>
            {
                var o = new JsonObject { ["id"] = l.Id, ["name"] = l.Name, ["visible"] = l.Visible, ["locked"] = l.Locked, ["opacity"] = Json.R(l.Opacity), ["blend"] = l.Blend.ToString() };
                if (l.Pixels is { } p) o["pixels"] = p.Encode();
                else o["items"] = Write(l.Items);
                return (JsonNode)o;
            }).ToArray()),
        }).ToArray()),
    });

    private static JsonArray Write(IEnumerable<DrawItem> items) => new(items.Select(i => (JsonNode)Write(i)).ToArray());

    private static JsonObject Write(DrawItem item)
    {
        var o = new JsonObject { ["type"] = item switch { DrawPathItem => "path", DrawTextItem => "text", _ => "group" }, ["id"] = item.Id, ["opacity"] = Json.R(item.Opacity) };
        switch (item)
        {
            case DrawPathItem p:
                o["fill"] = new JsonObject { ["kind"] = p.Fill.Kind.ToString(), ["a"] = p.Fill.A.ToString(), ["b"] = p.Fill.B.ToString(), ["angle"] = Json.R(p.Fill.Angle) };
                o["stroke"] = new JsonObject { ["color"] = p.Stroke.Color.ToString(), ["width"] = Json.R(p.Stroke.Width), ["cap"] = p.Stroke.Cap.ToString(), ["join"] = p.Stroke.Join.ToString(), ["dash"] = p.Stroke.Dash.ToString() };
                o["contours"] = new JsonArray(p.Contours.Select(c => (JsonNode)new JsonObject
                {
                    ["closed"] = c.Closed,
                    // x, y, in x, in y, out x, out y, smooth
                    ["nodes"] = new JsonArray(c.Nodes.Select(n => (JsonNode)new JsonArray(Json.R(n.At.X), Json.R(n.At.Y), Json.R(n.In.X), Json.R(n.In.Y), Json.R(n.Out.X), Json.R(n.Out.Y), n.Smooth ? 1 : 0)).ToArray()),
                }).ToArray());
                break;
            case DrawTextItem t:
                (o["text"], o["font"], o["fontSize"], o["bold"], o["italic"], o["color"]) = (t.Text, t.Font, Json.R(t.FontSize), t.Bold, t.Italic, t.Color.ToString());
                var m = t.Matrix;
                o["matrix"] = new JsonArray(Json.R(m.M11), Json.R(m.M12), Json.R(m.M21), Json.R(m.M22), Json.R(m.M31), Json.R(m.M32));
                o["size"] = Json.Vec(t.Size);
                break;
            case DrawGroupItem g: o["items"] = Write(g.Items); break;
        }
        return o;
    }

    // ------------------------------------------------------------------------------------------------ reading

    /// <summary>Reads a drawing, or returns null and says what is wrong.</summary>
    public static Drawing? Deserialize(string text, IssueList issues)
    {
        int before = Errors(issues);
        var root = Json.ParseObject(text, issues);
        if (root is null || !FormatMigrations.Migrate(DocumentKind.Drawing, root, issues, out _)) return null;
        Json.CheckUnknownKeys(root, RootKeys, "", issues, "a drawing");
        var d = new Drawing();
        if (Json.ReadId(root, "id", "", issues, true) is { } id) d.Id = id;
        d.Name = Json.ReadString(root, "name", "", issues, false, d.Id) ?? d.Id;
        if (Json.ReadId(root, "texture", "", issues, true) is { } texture) d.Texture = texture;
        d.Width = Json.ReadInt(root, "width", "", issues, 256, 1, Drawing.MaxSize);
        d.Height = Json.ReadInt(root, "height", "", issues, 256, 1, Drawing.MaxSize);
        d.Crisp = Json.ReadBool(root, "crisp", "", issues, false);
        if (root["origin"] is { } origin && Numbers(origin, 2, "origin", issues) is { } at) d.Origin = Vector2.Clamp(new(at[0], at[1]), default, Vector2.One);
        if (Errors(issues) > before) return null; // the size is needed for the pixels
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (o, path) in Objects(root, "costumes", "", issues, Drawing.MaxCostumes))
        {
            Json.CheckUnknownKeys(o, CostumeKeys, path, issues, "a costume");
            var c = new Costume { Kind = Choice<CostumeKind>(o, "kind", path, issues), Id = OwnId(o, path, issues, used), Name = Json.ReadString(o, "name", path, issues, false) ?? "costume" };
            int items = 0;
            foreach (var (l, layerPath) in Objects(o, "layers", path, issues, Drawing.MaxLayers))
            {
                Json.CheckUnknownKeys(l, LayerKeys, layerPath, issues, "a layer");
                var layer = new DrawLayer
                {
                    Id = OwnId(l, layerPath, issues, used), Name = Json.ReadString(l, "name", layerPath, issues, false) ?? "Layer", Visible = Json.ReadBool(l, "visible", layerPath, issues, true),
                    Locked = Json.ReadBool(l, "locked", layerPath, issues, false), Opacity = Opacity(l, layerPath, issues), Blend = Choice<LayerBlend>(l, "blend", layerPath, issues),
                };
                if (c.Kind == CostumeKind.Bitmap)
                {
                    if (l.ContainsKey("items")) issues.Error(DrawingIssueCodes.Invalid, "A bitmap costume has pixels, not shapes.", Json.Join(layerPath, "items"));
                    try { layer.Pixels = Json.ReadString(l, "pixels", layerPath, issues, false) is { Length: > 0 } pixels ? PixelImage.Decode(d.Width, d.Height, pixels) : new PixelImage(d.Width, d.Height); }
                    catch (Exception ex) when (ex is FormatException or InvalidDataException) { issues.Error(DrawingIssueCodes.Invalid, $"The pixels of layer '{layer.Name}' can't be read: {ex.Message}", Json.Join(layerPath, "pixels")); }
                }
                else
                {
                    if (l.ContainsKey("pixels")) issues.Error(DrawingIssueCodes.Invalid, "A vector costume has shapes, not pixels.", Json.Join(layerPath, "pixels"));
                    layer.Items.AddRange(ReadItems(l, layerPath, issues, used, 0, ref items));
                }
                c.Layers.Add(layer);
            }
            if (c.Layers.Count == 0) issues.Error(DrawingIssueCodes.Invalid, "A costume needs at least one layer.", Json.Join(path, "layers"));
            d.Costumes.Add(c);
        }
        if (d.Costumes.Count == 0) issues.Error(DrawingIssueCodes.Invalid, "A drawing needs at least one costume.", "costumes");
        return Errors(issues) > before ? null : d;
    }

    private static List<DrawItem> ReadItems(JsonObject from, string path, IssueList issues, HashSet<string> used, int depth, ref int count)
    {
        var list = new List<DrawItem>();
        if (depth > Drawing.MaxDepth) { issues.Error(DrawingIssueCodes.Invalid, $"Groups can be at most {Drawing.MaxDepth} deep.", path); return list; }
        foreach (var (o, at) in Objects(from, "items", path, issues, Drawing.MaxItems))
        {
            if (++count > Drawing.MaxItems) { issues.Error(DrawingIssueCodes.Invalid, $"A costume can have at most {Drawing.MaxItems} shapes.", at); return list; }
            DrawItem item;
            switch (Json.ReadString(o, "type", at, issues, true))
            {
                case "path": Json.CheckUnknownKeys(o, PathKeys, at, issues, "a shape"); item = ReadPath(o, at, issues); break;
                case "text": Json.CheckUnknownKeys(o, TextKeys, at, issues, "a text"); item = ReadText(o, at, issues); break;
                case "group":
                    Json.CheckUnknownKeys(o, GroupKeys, at, issues, "a group");
                    item = new DrawGroupItem(ReadItems(o, at, issues, used, depth + 1, ref count));
                    break;
                case { } other: issues.Error(DrawingIssueCodes.Invalid, $"This version doesn't know the shape type \"{other}\".", Json.Join(at, "type"), "Use path, text or group."); continue;
                default: continue;
            }
            item.Id = OwnId(o, at, issues, used);
            item.Opacity = Opacity(o, at, issues);
            list.Add(item);
        }
        return list;
    }

    private static DrawPathItem ReadPath(JsonObject o, string path, IssueList issues)
    {
        var item = new DrawPathItem();
        if (o["fill"] is JsonObject f)
            item.Fill = new(Choice<PaintKind>(f, "kind", Json.Join(path, "fill"), issues), Color(f, "a", path, issues), Color(f, "b", path, issues), Number(f, "angle", path, issues, 0));
        if (o["stroke"] is JsonObject s)
        {
            var at = Json.Join(path, "stroke");
            item.Stroke = new(Color(s, "color", at, issues), Math.Clamp(Number(s, "width", at, issues, 0), 0, 10000), Choice<LineCap>(s, "cap", at, issues), Choice<LineJoin>(s, "join", at, issues), Choice<LineDash>(s, "dash", at, issues));
        }
        foreach (var (c, at) in Objects(o, "contours", path, issues, 100_000))
        {
            var contour = new DrawContour { Closed = Json.ReadBool(c, "closed", at, issues, false) };
            if (c["nodes"] is JsonArray nodes)
                for (int i = 0; i < nodes.Count; i++)
                    if (Numbers(nodes[i], 7, $"{at}.nodes[{i}]", issues) is { } n) contour.Nodes.Add(new(new(n[0], n[1]), new(n[2], n[3]), new(n[4], n[5]), n[6] != 0));
                    else break;
            else issues.Error(IssueCodes.MissingField, "Missing required field \"nodes\".", at);
            item.Contours.Add(contour);
        }
        return item;
    }

    private static DrawTextItem ReadText(JsonObject o, string path, IssueList issues)
    {
        var t = new DrawTextItem
        {
            Text = Json.ReadString(o, "text", path, issues, true) ?? "", Font = Json.ReadString(o, "font", path, issues, false, "Arial")!, FontSize = Math.Clamp(Number(o, "fontSize", path, issues, 32), 1, 2000),
            Bold = Json.ReadBool(o, "bold", path, issues, false), Italic = Json.ReadBool(o, "italic", path, issues, false), Color = Color(o, "color", path, issues),
        };
        if (Numbers(o["matrix"], 6, Json.Join(path, "matrix"), issues) is { } m) t.Matrix = new(m[0], m[1], m[2], m[3], m[4], m[5]);
        if (Numbers(o["size"], 2, Json.Join(path, "size"), issues) is { } s) t.Size = new(s[0], s[1]);
        return t;
    }

    // ---- small readers

    private static int Errors(IssueList issues) => issues.Items.Count(i => i.Severity == IssueSeverity.Error);

    private static List<(JsonObject, string)> Objects(JsonObject from, string key, string path, IssueList issues, int most)
    {
        var list = new List<(JsonObject, string)>();
        var at = path.Length == 0 ? key : $"{path}.{key}";
        if (from[key] is not { } node) return list;
        if (node is not JsonArray array) { issues.Error(IssueCodes.WrongType, $"\"{key}\" must be a list, but got {Json.Describe(node)}.", at); return list; }
        if (array.Count > most) { issues.Error(DrawingIssueCodes.Invalid, $"\"{key}\" can have at most {most} entries.", at); return list; }
        for (int i = 0; i < array.Count; i++)
            if (array[i] is JsonObject o) list.Add((o, $"{at}[{i}]"));
            else issues.Error(IssueCodes.WrongType, $"This must be an object, but got {Json.Describe(array[i])}.", $"{at}[{i}]");
        return list;
    }

    private static string OwnId(JsonObject o, string path, IssueList issues, HashSet<string> used)
    {
        var id = Json.ReadId(o, "id", path, issues, true);
        if (id is not null && !used.Add(id)) issues.Error(DrawingIssueCodes.Invalid, $"The id '{id}' is used twice in this drawing.", Json.Join(path, "id"), "Give each costume, layer and shape its own id.");
        return id ?? Ids.New();
    }

    private static T Choice<T>(JsonObject o, string key, string path, IssueList issues) where T : struct, Enum
    {
        var text = Json.ReadString(o, key, path, issues, false);
        if (text is null) return default;
        if (Enum.TryParse<T>(text, true, out var v) && Enum.IsDefined(v)) return v;
        issues.Error(DrawingIssueCodes.Invalid, $"This version doesn't know \"{text}\".", Json.Join(path, key), $"Use {string.Join(", ", Enum.GetNames<T>())}.");
        return default;
    }

    private static Rgba Color(JsonObject o, string key, string path, IssueList issues)
    {
        var text = Json.ReadString(o, key, path, issues, false);
        if (text is null) return Rgba.Black;
        if (Rgba.TryParse(text, out var c)) return c;
        issues.Error(DrawingIssueCodes.Invalid, $"\"{text}\" is not a color.", Json.Join(path, key), "Use \"#RRGGBB\" or \"#RRGGBBAA\".");
        return Rgba.Black;
    }

    private static float Opacity(JsonObject o, string path, IssueList issues) => Math.Clamp(Number(o, "opacity", path, issues, 1), 0, 1);

    private static float Number(JsonObject o, string key, string path, IssueList issues, float fallback)
    {
        if (o[key] is not { } node) return fallback;
        if (Json.TryNumber(node, out var d) && float.IsFinite((float)d)) return (float)d;
        issues.Error(IssueCodes.WrongType, $"\"{key}\" must be a number, but got {Json.Describe(node)}.", Json.Join(path, key));
        return fallback;
    }

    private static float[]? Numbers(JsonNode? node, int count, string path, IssueList issues)
    {
        if (node is JsonArray a && a.Count == count)
        {
            var values = new float[count];
            int i = 0;
            for (; i < count; i++)
            {
                if (!Json.TryNumber(a[i], out var d) || !float.IsFinite((float)d)) break;
                values[i] = (float)d;
            }
            if (i == count) return values;
        }
        issues.Error(IssueCodes.WrongType, $"This must be a list of {count} numbers.", path);
        return null;
    }
}
