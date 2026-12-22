using System.Numerics;
using Tessera.Core;

namespace Tessera.Drawings;

/// <summary>Whether a costume is made of shapes or of pixels.</summary>
public enum CostumeKind { Vector, Bitmap }
public enum LayerBlend { Normal, Multiply, Screen, Add }

/// <summary>One sheet of a costume. It holds shapes or pixels, depending on the costume's kind.</summary>
public sealed class DrawLayer
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Layer 1";
    public bool Visible { get; set; } = true;
    /// <summary>Can't be drawn on until it is unlocked.</summary>
    public bool Locked { get; set; }
    public float Opacity { get; set; } = 1;
    public LayerBlend Blend { get; set; }
    /// <summary>The shapes of a vector layer, from back to front.</summary>
    public List<DrawItem> Items { get; } = [];
    /// <summary>The pixels of a bitmap layer. Null in a vector layer.</summary>
    public PixelImage? Pixels { get; set; }

    public DrawLayer Clone()
    {
        var copy = new DrawLayer { Id = Id, Name = Name, Visible = Visible, Locked = Locked, Opacity = Opacity, Blend = Blend, Pixels = Pixels?.Clone() };
        copy.Items.AddRange(Items.Select(i => i.Clone()));
        return copy;
    }
}

/// <summary>One picture of a drawing, such as "standing" or "jump". In the game it is one frame.</summary>
public sealed class Costume
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "costume1";
    public CostumeKind Kind { get; init; }
    /// <summary>From back to front. There is always at least one.</summary>
    public List<DrawLayer> Layers { get; } = [];

    public DrawLayer? Layer(string? id) => Layers.FirstOrDefault(l => l.Id == id);
    public DrawItem? Item(string id) => Layers.SelectMany(l => l.Items).FirstOrDefault(i => i.Id == id);

    public static Costume Empty(CostumeKind kind, string name, int width, int height)
    {
        var made = new Costume { Kind = kind, Name = name };
        made.Layers.Add(new DrawLayer { Pixels = kind == CostumeKind.Bitmap ? new PixelImage(width, height) : null });
        return made;
    }

    public static Costume Of(PixelImage pixels, string name)
    {
        var made = new Costume { Kind = CostumeKind.Bitmap, Name = name };
        made.Layers.Add(new DrawLayer { Pixels = pixels });
        return made;
    }

    public Costume Clone()
    {
        var copy = new Costume { Id = Id, Name = Name, Kind = Kind };
        copy.Layers.AddRange(Layers.Select(l => l.Clone()));
        return copy;
    }

    /// <summary>A copy to put beside this one, with ids of its own.</summary>
    public Costume Copy(string name)
    {
        var copy = new Costume { Kind = Kind, Name = name };
        foreach (var l in Layers)
        {
            var layer = l.Clone();
            layer.Id = Ids.New();
            foreach (var i in layer.Items.SelectMany(i => i.AndInside())) i.Id = Ids.New();
            copy.Layers.Add(layer);
        }
        return copy;
    }
}

/// <summary>
/// An editable picture with one or more costumes, stored in <c>Drawings/&lt;Name&gt;.drawing.json</c>. Saving also writes an ordinary PNG
/// with all costumes side by side (<see cref="SheetLayout"/>); scenes, animations and games use that one and never read the drawing.
/// </summary>
public sealed class Drawing
{
    public const string FileExtension = ".drawing.json";
    public const string Folder = "Drawings";
    public const int MaxSize = 2048, MaxCostumes = 256, MaxLayers = 64;
    /// <summary>Most items in one costume, and how deep groups can be in groups.</summary>
    public const int MaxItems = 20000, MaxDepth = 16;

    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Drawing";
    /// <summary>The asset id of the PNG made from this drawing. Objects use this id, so it never changes.</summary>
    public string Texture { get; set; } = Ids.New();
    /// <summary>Size of every costume in pixels.</summary>
    public int Width { get; set; } = 256;
    public int Height { get; set; } = 256;
    /// <summary>Pixel art: no soft edges, and the game keeps the pixels sharp when it makes them bigger.</summary>
    public bool Crisp { get; set; }
    /// <summary>The point that stays in place when an object turns, from 0, 0 (top left) to 1, 1 (bottom right).</summary>
    public Vector2 Origin { get; set; } = new(0.5f, 0.5f);
    public List<Costume> Costumes { get; } = [];
    public string? RelativePath { get; set; }

    public Costume? Costume(string? id) => Costumes.FirstOrDefault(c => c.Id == id);

    /// <summary>A copy for undo. Pixels are shared until one of the two is changed.</summary>
    public Drawing Clone()
    {
        var copy = new Drawing { Id = Id, Name = Name, Texture = Texture, Width = Width, Height = Height, Crisp = Crisp, Origin = Origin, RelativePath = RelativePath };
        copy.Costumes.AddRange(Costumes.Select(c => c.Clone()));
        return copy;
    }

    /// <summary>A costume name that is not used yet. Blocks choose costumes by name.</summary>
    public string FreeCostumeName(string wanted, Costume? except = null)
    {
        wanted = wanted.Trim();
        if (wanted.Length == 0) wanted = "costume";
        if (wanted.Length > 60) wanted = wanted[..60];
        bool Taken(string name) => Costumes.Any(c => c != except && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (!Taken(wanted)) return wanted;
        var stem = wanted.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (stem.Length == 0) stem = "costume";
        int n = 2;
        while (Taken(stem + n)) n++;
        return stem + n;
    }

    /// <summary>Changes the size of the canvas. The drawing is not stretched: it moves by <paramref name="dx"/>, <paramref name="dy"/>, and pixels outside are cut off.</summary>
    public void ResizeCanvas(int width, int height, int dx, int dy)
    {
        foreach (var layer in Costumes.SelectMany(c => c.Layers))
        {
            if (layer.Pixels is { } p) layer.Pixels = p.OnCanvas(width, height, dx, dy);
            foreach (var i in layer.Items) i.Transform(Matrix3x2.CreateTranslation(dx, dy));
        }
        (Width, Height) = (width, height);
    }
}

/// <summary>Where the costumes are in the PNG: a grid of equal cells, row by row.</summary>
public readonly record struct SheetLayout(int Columns, int Rows, int Width, int Height)
{
    /// <summary>Biggest picture that every supported graphics card can show.</summary>
    public const int MaxSheet = 8192;

    /// <summary>The layout for that many costumes, or null when they don't fit in one picture.</summary>
    public static SheetLayout? For(int count, int width, int height)
    {
        count = Math.Max(1, count);
        int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt((double)count * height / width)), 1, Math.Max(1, Math.Min(count, MaxSheet / width)));
        int rows = (count + columns - 1) / columns;
        return (long)rows * height > MaxSheet ? null : new(columns, rows, columns * width, rows * height);
    }
}
