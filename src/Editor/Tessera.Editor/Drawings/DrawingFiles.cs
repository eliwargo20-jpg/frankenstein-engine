using System.Numerics;
using System.Text;
using SkiaSharp;
using Tessera.Drawings;

namespace Tessera.Editor.Drawings;

public enum ExportWhat { ThisCostume, Selection, EachCostume, OneSheet }
public enum ExportFormat { Png, Jpeg, Webp, Svg }

/// <summary>How drawings are written as pictures for other programs.</summary>
public sealed record ExportOptions(ExportWhat What = ExportWhat.ThisCostume, ExportFormat Format = ExportFormat.Png, float Scale = 1, Rgba Background = default, int Gap = 0, int Quality = 90)
{
    public string Extension => Format switch { ExportFormat.Jpeg => ".jpg", ExportFormat.Webp => ".webp", ExportFormat.Svg => ".svg", _ => ".png" };
}

/// <summary>Pictures from other programs into costumes, and costumes into picture files. It has no controls.</summary>
public static class DrawingFiles
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".svg"];

    /// <param name="Width">Size of the canvas the costumes are for.</param>
    /// <param name="Height">Size of the canvas the costumes are for.</param>
    /// <param name="Costumes">One, or one for each picture of an animation.</param>
    /// <param name="Notes">What the person should know, such as that the picture was made smaller.</param>
    public sealed record Imported(int Width, int Height, List<Costume> Costumes, List<string> Notes);

    /// <summary>Reads a picture file. Without a canvas size, the canvas is as large as the picture.</summary>
    /// <exception cref="InvalidDataException">The file is not a picture that can be read.</exception>
    public static Imported Read(string fileName, byte[] bytes, (int Width, int Height)? canvas = null, bool crisp = false)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        return Path.GetExtension(fileName).Equals(".svg", StringComparison.OrdinalIgnoreCase) ? ReadSvg(name, bytes, canvas) : Place(name, DrawingRenderer.Decode(bytes), canvas, crisp);
    }

    private static Imported ReadSvg(string name, byte[] bytes, (int, int)? canvas)
    {
        var svg = SvgReader.Read(new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true).ReadToEnd());
        var notes = new List<string>();
        if (svg.LeftOut.Count > 0) notes.Add($"\"{name}\" uses things that can't be edited here, so they were left out: {string.Join(", ", svg.LeftOut)}.");
        if (svg.Items.Count == 0) throw new InvalidDataException("There are no shapes in this SVG file that can be used here.");
        float scale = Math.Min(1, Drawing.MaxSize / Math.Max(svg.Width, svg.Height));
        var (w, h) = canvas ?? ((int)Math.Max(1, MathF.Ceiling(svg.Width * scale)), (int)Math.Max(1, MathF.Ceiling(svg.Height * scale)));
        scale = Math.Min(1, Math.Min(w / svg.Width, h / svg.Height));
        if (scale < 1) notes.Add($"\"{name}\" was made smaller to fit the canvas.");
        var move = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation((w - svg.Width * scale) / 2, (h - svg.Height * scale) / 2);
        var c = Costume.Empty(CostumeKind.Vector, name, w, h);
        foreach (var i in svg.Items) { i.Transform(move); c.Layers[0].Items.Add(i); }
        return new(w, h, [c], notes);
    }

    /// <summary>Puts pictures in the middle of the canvas. Larger ones are made smaller; none is made larger.</summary>
    public static Imported Place(string name, IReadOnlyList<PixelImage> pictures, (int Width, int Height)? canvas, bool crisp)
    {
        int pw = pictures.Max(p => p.Width), ph = pictures.Max(p => p.Height);
        double scale = Math.Min(1, (double)Drawing.MaxSize / Math.Max(pw, ph));
        var (w, h) = canvas ?? ((int)Math.Max(1, pw * scale), (int)Math.Max(1, ph * scale));
        scale = Math.Min(1, Math.Min((double)w / pw, (double)h / ph));
        var notes = new List<string>();
        if (scale < 1) notes.Add($"\"{name}\" is {pw} x {ph} pixels, so it was made smaller to fit the canvas.");
        var costumes = pictures.Select(p =>
        {
            var fit = scale < 1 ? DrawingRenderer.Resize(p, Math.Max(1, (int)(p.Width * scale)), Math.Max(1, (int)(p.Height * scale)), crisp) : p;
            return Costume.Of(fit.OnCanvas(w, h, (w - fit.Width) / 2, (h - fit.Height) / 2), name);
        }).ToList();
        return new(w, h, costumes, notes);
    }

    /// <summary>Cuts a sprite sheet into its pictures, row by row. Empty places at the end are left out.</summary>
    public static List<PixelImage> CutSheet(PixelImage sheet, int width, int height, int margin = 0, int spacing = 0, bool dropEmptyEnd = true)
    {
        var made = new List<PixelImage>();
        for (int y = margin; y + height <= sheet.Height - margin; y += height + spacing)
            for (int x = margin; x + width <= sheet.Width - margin; x += width + spacing)
                made.Add(sheet.OnCanvas(width, height, -x, -y));
        while (dropEmptyEnd && made.Count > 1 && made[^1].IsBlank) made.RemoveAt(made.Count - 1);
        return made;
    }

    /// <summary>Makes the files: one, or one for each costume. The names have no folder.</summary>
    /// <exception cref="InvalidDataException">These options don't work for this drawing; the message says why.</exception>
    public static List<(string Name, byte[] Bytes)> Write(Drawing d, string costumeId, IReadOnlyCollection<string> selection, PixelMask? mask, ExportOptions o)
    {
        if (d.Costume(costumeId) is not { } now) return [];
        if (o.What == ExportWhat.OneSheet)
        {
            if (o.Format == ExportFormat.Svg) throw new InvalidDataException("An SVG file holds one costume. Choose another format, or one file for each costume.");
            return [(FileName(d.Name) + o.Extension, Encode(Sheet(d, o), o))];
        }
        if (o.What == ExportWhat.Selection) (d, now) = Selected(d, now, selection, mask) ?? throw new InvalidDataException("Nothing is selected.");
        var made = new List<(string, byte[])>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in o.What == ExportWhat.EachCostume ? d.Costumes : [now])
        {
            var stem = FileName(c.Name);
            for (int n = 2; !used.Add(stem); n++) stem = $"{FileName(c.Name)}-{n}";
            made.Add((stem + o.Extension, o.Format == ExportFormat.Svg ? Svg(c, d) : Encode(Scaled(c, d, o), o)));
        }
        return made;
    }

    private static byte[] Svg(Costume c, Drawing d) => c.Kind == CostumeKind.Vector ? new UTF8Encoding(false).GetBytes(SvgWriter.Write(c, d.Width, d.Height))
        : throw new InvalidDataException($"\"{c.Name}\" is made of pixels, and SVG files are made of shapes. Choose PNG, or right-click the costume and choose Copy as Shapes first.");

    private static PixelImage Scaled(Costume c, Drawing d, ExportOptions o)
    {
        int w = (int)MathF.Round(d.Width * o.Scale), h = (int)MathF.Round(d.Height * o.Scale);
        if (w < 1 || h < 1 || w > SheetLayout.MaxSheet || h > SheetLayout.MaxSheet) throw new InvalidDataException($"The picture would be {w} x {h} pixels. The most is {SheetLayout.MaxSheet} x {SheetLayout.MaxSheet}. Choose a smaller size.");
        if (o.Scale == 1) return DrawingRenderer.Render(c, w, h, d.Crisp);
        // Pixel art keeps its square pixels; shapes are drawn again in the new size, so they stay sharp.
        if (d.Crisp) return DrawingRenderer.Resize(DrawingRenderer.Render(c, d.Width, d.Height, true), w, h, true);
        return DrawingRenderer.Render(w, h, k => { k.Scale((float)w / d.Width, (float)h / d.Height); DrawingRenderer.Draw(k, c, false, smooth: true); });
    }

    private static PixelImage Sheet(Drawing d, ExportOptions o)
    {
        int w = (int)MathF.Round(d.Width * o.Scale), h = (int)MathF.Round(d.Height * o.Scale);
        if (w < 1 || h < 1 || SheetLayout.For(d.Costumes.Count, w + o.Gap, h + o.Gap) is not { } l) throw new InvalidDataException("The costumes don't fit in one picture. Choose a smaller size, or one file for each costume.");
        var all = new PixelImage(l.Width, l.Height);
        for (int i = 0; i < d.Costumes.Count; i++) PixelTools.Paste(all, Scaled(d.Costumes[i], d, o), i % l.Columns * (w + o.Gap), i / l.Columns * (h + o.Gap));
        return all;
    }

    private static byte[] Encode(PixelImage p, ExportOptions o)
    {
        // JPEG has no see-through pixels; without a background they would turn black.
        var back = o.Background.A == 0 && o.Format == ExportFormat.Jpeg ? Rgba.White : o.Background;
        if (back.A > 0)
        {
            var on = p;
            p = DrawingRenderer.Render(p.Width, p.Height, c => c.Clear(back.Sk()));
            PixelTools.Paste(p, on, 0, 0);
        }
        return DrawingRenderer.Encode(p, o.Format switch { ExportFormat.Jpeg => SKEncodedImageFormat.Jpeg, ExportFormat.Webp => SKEncodedImageFormat.Webp, _ => SKEncodedImageFormat.Png }, o.Quality);
    }

    /// <summary>Only what is selected, on a canvas of its size.</summary>
    private static (Drawing, Costume)? Selected(Drawing d, Costume c, IReadOnlyCollection<string> selection, PixelMask? mask)
    {
        var part = new Drawing { Name = d.Name, Width = d.Width, Height = d.Height, Crisp = d.Crisp };
        if (c.Kind == CostumeKind.Bitmap)
        {
            if (mask?.Bounds() is not { } b) return null;
            (part.Width, part.Height) = (b.Width, b.Height);
            part.Costumes.Add(Costume.Of(PixelTools.Cut(DrawingRenderer.Render(c, d.Width, d.Height, d.Crisp), mask, keep: true), c.Name));
            return (part, part.Costumes[0]);
        }
        var only = c.Clone();
        foreach (var l in only.Layers) l.Items.RemoveAll(i => !selection.Contains(i.Id));
        DrawBox? box = new DrawGroupItem(only.Layers.SelectMany(l => l.Items)).Bounds;
        if (box is not { } all) return null;
        // An outline reaches half its width out of the shape, and sharp corners further.
        float line = only.Layers.SelectMany(l => l.Items).SelectMany(i => i.AndInside()).OfType<DrawPathItem>().Select(p => p.Stroke.Visible ? p.Stroke.Width : 0).DefaultIfEmpty().Max();
        all = all.Grow(line);
        part.Costumes.Add(only);
        int x = (int)MathF.Floor(all.Min.X), y = (int)MathF.Floor(all.Min.Y);
        part.ResizeCanvas(Math.Clamp((int)MathF.Ceiling(all.Max.X) - x, 1, Drawing.MaxSize), Math.Clamp((int)MathF.Ceiling(all.Max.Y) - y, 1, Drawing.MaxSize), -x, -y);
        return (part, only);
    }

    private static string FileName(string name)
    {
        var ok = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
        return ok.Length == 0 ? "costume" : ok;
    }
}
