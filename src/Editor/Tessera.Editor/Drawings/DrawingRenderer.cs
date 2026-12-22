using System.Numerics;
using SkiaSharp;
using Tessera.Drawings;

namespace Tessera.Editor.Drawings;

/// <summary>Draws costumes with Skia: on the screen and into pictures. The same code does both, so the game shows what you drew.</summary>
public static class DrawingRenderer
{
    private const int Chunk = 256, ChunkTiles = Chunk / PixelImage.TileSize;

    public static SKColor Sk(this Rgba c) => new(c.R, c.G, c.B, c.A);
    public static SKPoint Sk(this Vector2 v) => new(v.X, v.Y);
    private static SKMatrix Sk(this Matrix3x2 m) => new(m.M11, m.M21, m.M31, m.M12, m.M22, m.M32, 0, 0, 1);

    // ------------------------------------------------------------------------------------------------ shapes

    public static SKPath ToPath(IEnumerable<DrawContour> contours)
    {
        var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        foreach (var c in contours)
        {
            if (c.Nodes.Count == 0) continue;
            path.MoveTo(c.Nodes[0].At.Sk());
            if (c.Nodes.Count == 1) path.LineTo(c.Nodes[0].At.Sk() + new SKPoint(0.001f, 0)); // a dot
            for (int i = 0; i < c.Segments; i++)
            {
                var (_, b, d, e) = c.Segment(i);
                if (c.IsStraight(i)) path.LineTo(e.Sk()); else path.CubicTo(b.Sk(), d.Sk(), e.Sk());
            }
            if (c.Closed) path.Close();
        }
        return path;
    }

    /// <summary>The outlines of a Skia path, for results of joining and cutting shapes.</summary>
    public static List<DrawContour> FromPath(SKPath path)
    {
        var list = new List<DrawContour>();
        DrawContour? c = null;
        using var walk = path.CreateRawIterator();
        var p = new SKPoint[4];
        static Vector2 V(SKPoint s) => new(s.X, s.Y);
        void Curve(Vector2 b, Vector2 d, Vector2 e)
        {
            c!.Nodes[^1] = c.Nodes[^1] with { Out = b - c.Nodes[^1].At };
            c.Nodes.Add(new(e, d - e));
        }
        void Quad(Vector2 a, Vector2 q, Vector2 e) => Curve(a + (q - a) * (2 / 3f), e + (q - e) * (2 / 3f), e);
        for (SKPathVerb verb; (verb = walk.Next(p)) != SKPathVerb.Done;)
            switch (verb)
            {
                case SKPathVerb.Move: list.Add(c = new DrawContour()); c.Nodes.Add(new(V(p[0]))); break;
                case SKPathVerb.Line: c!.Nodes.Add(new(V(p[1]))); break;
                case SKPathVerb.Quad: Quad(V(p[0]), V(p[1]), V(p[2])); break;
                case SKPathVerb.Cubic: Curve(V(p[1]), V(p[2]), V(p[3])); break;
                case SKPathVerb.Conic:
                    var quads = SKPath.ConvertConicToQuads(p[0], p[1], p[2], walk.ConicWeight(), 1);
                    for (int i = 0; i + 2 < quads.Length; i += 2) Quad(V(quads[i]), V(quads[i + 1]), V(quads[i + 2]));
                    break;
                case SKPathVerb.Close:
                    c!.Closed = true;
                    if (c.Nodes.Count > 1 && Vector2.Distance(c.Nodes[0].At, c.Nodes[^1].At) < 0.01f)
                    {
                        c.Nodes[0] = c.Nodes[0] with { In = c.Nodes[^1].In };
                        c.Nodes.RemoveAt(c.Nodes.Count - 1);
                    }
                    break;
            }
        list.RemoveAll(o => o.Nodes.Count < 2);
        foreach (var o in list)
            for (int i = 0; i < o.Nodes.Count; i++)
                if (o.Nodes[i] is var n && n.In != default && n.Out != default && Vector2.Dot(Vector2.Normalize(n.In), Vector2.Normalize(n.Out)) < -0.995f) o.Nodes[i] = n with { Smooth = true };
        return list;
    }

    /// <summary>The paint for the outline of a shape.</summary>
    public static SKPaint StrokePaint(DrawStroke s, bool crisp = false)
    {
        var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, Color = s.Color.Sk(), StrokeWidth = s.Width, IsAntialias = !crisp, StrokeMiter = 6,
            StrokeCap = s.Dash == LineDash.Dotted ? SKStrokeCap.Round : s.Cap switch { LineCap.Flat => SKStrokeCap.Butt, LineCap.Square => SKStrokeCap.Square, _ => SKStrokeCap.Round },
            StrokeJoin = s.Join switch { LineJoin.Sharp => SKStrokeJoin.Miter, LineJoin.Cut => SKStrokeJoin.Bevel, _ => SKStrokeJoin.Round },
        };
        if (s.Dashes is { } d) paint.PathEffect = SKPathEffect.CreateDash([d.On, d.Off], 0);
        return paint;
    }

    public static SKPaint FillPaint(DrawPaint fill, DrawBox box, bool crisp = false)
    {
        var paint = new SKPaint { Style = SKPaintStyle.Fill, Color = fill.A.Sk(), IsAntialias = !crisp };
        if (fill.Kind is not (PaintKind.Linear or PaintKind.Radial)) return paint;
        var (from, to) = fill.Line(box);
        SKColor[] colors = [fill.A.Sk(), fill.B.Sk()];
        paint.Color = SKColors.Black;
        paint.Shader = fill.Kind == PaintKind.Radial ? SKShader.CreateRadialGradient(from.Sk(), Vector2.Distance(from, to), colors, null, SKShaderTileMode.Clamp)
            : SKShader.CreateLinearGradient(from.Sk(), to.Sk(), colors, null, SKShaderTileMode.Clamp);
        return paint;
    }

    public static SKPaint TextPaint(DrawTextItem t, bool crisp = false) => new()
    {
        Color = t.Color.Sk(), IsAntialias = !crisp, TextSize = t.FontSize, SubpixelText = true,
        Typeface = SKTypeface.FromFamilyName(t.Font, t.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, t.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright),
    };

    /// <summary>Sets the size of a text from its letters. Call it after changing the text or its font.</summary>
    public static void Measure(DrawTextItem t)
    {
        using var paint = TextPaint(t);
        var lines = t.Text.Split('\n');
        t.Size = new(Math.Max(1, lines.Max(l => paint.MeasureText(l))), lines.Length * t.FontSize * DrawTextItem.LineHeight);
    }

    /// <summary>The letters as a shape.</summary>
    public static SKPath TextPath(DrawTextItem t)
    {
        using var paint = TextPaint(t);
        var all = new SKPath();
        var lines = t.Text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            using var line = paint.GetTextPath(lines[i], 0, t.FontSize * (1 + i * DrawTextItem.LineHeight));
            all.AddPath(line);
        }
        all.Transform(t.Matrix.Sk());
        return all;
    }

    public static void Draw(SKCanvas canvas, DrawItem item, bool crisp = false)
    {
        bool faded = item.Opacity < 1;
        if (faded)
        {
            using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)MathF.Round(item.Opacity * 255)) };
            canvas.SaveLayer(layer);
        }
        switch (item)
        {
            case DrawGroupItem g:
                foreach (var i in g.Items) Draw(canvas, i, crisp);
                break;
            case DrawPathItem p when p.Bounds is { } box:
                using (var path = ToPath(p.Contours))
                {
                    if (p.Fill.Kind != PaintKind.None)
                    {
                        using var fill = FillPaint(p.Fill, box, crisp);
                        canvas.DrawPath(path, fill);
                    }
                    if (p.Stroke.Visible)
                    {
                        using var stroke = StrokePaint(p.Stroke, crisp);
                        canvas.DrawPath(path, stroke);
                    }
                }
                break;
            case DrawTextItem t:
                using (var paint = TextPaint(t, crisp))
                {
                    canvas.Save();
                    var m = t.Matrix.Sk();
                    canvas.Concat(ref m);
                    var lines = t.Text.Split('\n');
                    for (int i = 0; i < lines.Length; i++) canvas.DrawText(lines[i], 0, t.FontSize * (1 + i * DrawTextItem.LineHeight), paint);
                    canvas.Restore();
                }
                break;
        }
        if (faded) canvas.Restore();
    }

    // ------------------------------------------------------------------------------------------------ whole costumes

    /// <summary>Draws all visible layers.</summary>
    /// <param name="canvas">Where to draw, with 0, 0 at the top left of the costume.</param>
    /// <param name="costume">What to draw.</param>
    /// <param name="crisp">No soft edges.</param>
    /// <param name="images">Keeps the images of pixel layers between calls, or null to make them for this call only.</param>
    /// <param name="smooth">Softens pixels that are shown smaller or bigger than they are.</param>
    public static void Draw(SKCanvas canvas, Costume costume, bool crisp, LayerImages? images = null, bool smooth = false)
    {
        var own = images is null ? new LayerImages() : null;
        foreach (var layer in costume.Layers) if (layer.Visible) Draw(canvas, layer, crisp, images ?? own!, smooth);
        own?.Dispose();
    }

    private static void Draw(SKCanvas canvas, DrawLayer layer, bool crisp, LayerImages images, bool smooth)
    {
        bool special = layer.Opacity < 1 || layer.Blend != LayerBlend.Normal;
        if (special)
        {
            using var paint = new SKPaint
            {
                Color = SKColors.White.WithAlpha((byte)MathF.Round(layer.Opacity * 255)),
                BlendMode = layer.Blend switch { LayerBlend.Multiply => SKBlendMode.Multiply, LayerBlend.Screen => SKBlendMode.Screen, LayerBlend.Add => SKBlendMode.Plus, _ => SKBlendMode.SrcOver },
            };
            canvas.SaveLayer(paint);
        }
        if (layer.Pixels is { } pixels)
        {
            using var paint = new SKPaint { FilterQuality = smooth ? SKFilterQuality.Medium : SKFilterQuality.None };
            foreach (var (image, x, y) in images.Of(layer.Id, pixels)) canvas.DrawImage(image, x, y, paint);
        }
        foreach (var i in layer.Items) Draw(canvas, i, crisp);
        if (special) canvas.Restore();
    }

    /// <summary>The images of pixel layers, in parts, so that a change makes only the touched part again.</summary>
    public sealed class LayerImages : IDisposable
    {
        private sealed record Part(long Stamp, SKImage? Image);
        private readonly Dictionary<string, (int Width, int Height, Part[] Parts)> _layers = new(StringComparer.Ordinal);

        public IEnumerable<(SKImage Image, int X, int Y)> Of(string layer, PixelImage pixels)
        {
            int columns = (pixels.Width + Chunk - 1) / Chunk, rows = (pixels.Height + Chunk - 1) / Chunk;
            if (!_layers.TryGetValue(layer, out var known) || (known.Width, known.Height) != (pixels.Width, pixels.Height))
            {
                Free(known.Parts);
                _layers[layer] = known = (pixels.Width, pixels.Height, new Part[columns * rows]);
            }
            for (int row = 0; row < rows; row++)
            for (int col = 0; col < columns; col++)
            {
                long stamp = 0;
                for (int r = row * ChunkTiles; r < Math.Min(pixels.Rows, (row + 1) * ChunkTiles); r++)
                for (int c = col * ChunkTiles; c < Math.Min(pixels.Columns, (col + 1) * ChunkTiles); c++)
                    stamp = stamp * 1000003 + pixels.Stamp(c, r);
                var part = known.Parts[row * columns + col];
                if (part is null || part.Stamp != stamp)
                {
                    part?.Image?.Dispose(); // pictures that were recorded with it keep it alive
                    known.Parts[row * columns + col] = part = new(stamp, stamp == 0 ? null : Make(pixels, col, row));
                }
                if (part.Image is { } image) yield return (image, col * Chunk, row * Chunk);
            }
        }

        private static SKImage Make(PixelImage pixels, int col, int row)
        {
            int x0 = col * Chunk, y0 = row * Chunk, w = Math.Min(Chunk, pixels.Width - x0), h = Math.Min(Chunk, pixels.Height - y0);
            var data = new byte[w * h * 4];
            for (int y = 0; y < h; y += PixelImage.TileSize)
            for (int x = 0; x < w; x += PixelImage.TileSize)
            {
                if (pixels.Tile((x0 + x) / PixelImage.TileSize, (y0 + y) / PixelImage.TileSize) is not { } tile) continue;
                for (int line = 0; line < PixelImage.TileSize && y + line < h; line++)
                    Buffer.BlockCopy(tile, line * PixelImage.TileSize * 4, data, ((y + line) * w + x) * 4, Math.Min(PixelImage.TileSize, w - x) * 4);
            }
            return SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul), data, w * 4);
        }

        private static void Free(Part[]? parts) { foreach (var p in parts ?? []) p?.Image?.Dispose(); }
        public void Dispose() { foreach (var l in _layers.Values) Free(l.Parts); _layers.Clear(); }
    }

    // ------------------------------------------------------------------------------------------------ into pixels

    /// <summary>The finished pixels of a costume, exactly as they are in the game.</summary>
    public static PixelImage Render(Costume costume, int width, int height, bool crisp)
    {
        // One plain pixel layer goes out unchanged, without rounding of half transparent colors.
        var shown = costume.Layers.Where(l => l.Visible && (l.Pixels is not null || l.Items.Count > 0)).ToList();
        if (shown is [{ Pixels: { } only, Opacity: >= 1, Blend: LayerBlend.Normal }]) return only.Clone();
        return Render(width, height, c => Draw(c, costume, crisp));
    }

    public static PixelImage Render(int width, int height, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            draw(canvas);
        }
        return Pixels(bitmap);
    }

    private static PixelImage Pixels(SKBitmap bitmap)
    {
        var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var data = new byte[info.BytesSize];
        using var map = bitmap.PeekPixels();
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { if (!map.ReadPixels(info, pin.AddrOfPinnedObject(), info.RowBytes)) throw new InvalidOperationException("Could not read the pixels."); }
        finally { pin.Free(); }
        return PixelImage.FromRgba(info.Width, info.Height, data);
    }

    private static SKImage Image(PixelImage p) => SKImage.FromPixelCopy(new SKImageInfo(p.Width, p.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), p.ToRgba(), p.Width * 4);

    /// <summary>A picture moved, turned or stretched, on a canvas of this size.</summary>
    public static PixelImage Transform(PixelImage part, Matrix3x2 matrix, int width, int height, bool crisp)
    {
        if (matrix is { M11: 1, M12: 0, M21: 0, M22: 1 }) // only moved: every pixel stays as it is
            return part.OnCanvas(width, height, (int)MathF.Round(matrix.M31), (int)MathF.Round(matrix.M32));
        return Render(width, height, c =>
        {
            var m = matrix.Sk();
            c.SetMatrix(m);
            using var image = Image(part);
            using var paint = new SKPaint { FilterQuality = crisp ? SKFilterQuality.None : SKFilterQuality.High };
            c.DrawImage(image, 0, 0, paint);
        });
    }

    /// <summary>A picture in another size.</summary>
    public static PixelImage Resize(PixelImage p, int width, int height, bool crisp) =>
        (p.Width, p.Height) == (width, height) ? p : Render(width, height, c =>
        {
            using var image = Image(p);
            using var paint = new SKPaint { FilterQuality = crisp ? SKFilterQuality.None : SKFilterQuality.High };
            c.DrawImage(image, new SKRect(0, 0, width, height), paint);
        });

    // ------------------------------------------------------------------------------------------------ files

    public static byte[] Encode(PixelImage p, SKEncodedImageFormat format = SKEncodedImageFormat.Png, int quality = 95)
    {
        using var image = Image(p);
        using var data = image.Encode(format, quality) ?? throw new InvalidDataException("This kind of picture can't be written.");
        return data.ToArray();
    }

    /// <summary>All costumes side by side, or null when they don't fit in one picture.</summary>
    public static (PixelImage Image, SheetLayout Layout)? Sheet(Drawing d, int gap = 0)
    {
        if (SheetLayout.For(d.Costumes.Count, d.Width + gap, d.Height + gap) is not { } layout) return null;
        var all = new byte[checked(layout.Width * layout.Height * 4)];
        for (int i = 0; i < d.Costumes.Count; i++)
        {
            var one = Render(d.Costumes[i], d.Width, d.Height, d.Crisp).ToRgba();
            int left = i % layout.Columns * (d.Width + gap), top = i / layout.Columns * (d.Height + gap);
            for (int y = 0; y < d.Height; y++) Buffer.BlockCopy(one, y * d.Width * 4, all, ((top + y) * layout.Width + left) * 4, d.Width * 4);
        }
        return (PixelImage.FromRgba(layout.Width, layout.Height, all), layout);
    }

    /// <summary>Reads a picture file: one image, or every frame of an animated GIF or WebP.</summary>
    /// <param name="bytes">The file.</param>
    /// <param name="most">Most frames to read.</param>
    public static List<PixelImage> Decode(byte[] bytes, int most = Drawing.MaxCostumes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("This file is not a picture the editor can read. Use PNG, JPEG, WebP, GIF or SVG.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (info.Width < 1 || info.Height < 1 || info.Width > SheetLayout.MaxSheet || info.Height > SheetLayout.MaxSheet) throw new InvalidDataException($"The picture is {info.Width} x {info.Height} pixels. The most is {SheetLayout.MaxSheet} x {SheetLayout.MaxSheet}.");
        var list = new List<PixelImage>();
        int frames = Math.Clamp(codec.FrameCount, 1, most);
        for (int i = 0; i < frames; i++)
        {
            using var bitmap = new SKBitmap(info);
            var result = codec.FrameCount > 1 ? codec.GetPixels(info, bitmap.GetPixels(), new SKCodecOptions(i)) : codec.GetPixels(info, bitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) throw new InvalidDataException($"The picture is damaged ({result}).");
            list.Add(Pixels(bitmap));
        }
        return list;
    }
}
