using System.Numerics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using Tessera.Drawings;
using Drawing = Tessera.Drawings.Drawing;

namespace Tessera.Editor.Drawings;

/// <summary>What is shown behind the see-through parts of a drawing.</summary>
public enum Backdrop { Checkers, Dark, Light, Solid, Grid }

/// <summary>A recorded costume. The screen may still draw it on its own thread after a newer one was made, so it counts its users.</summary>
public sealed class SharedPicture(SKPicture picture)
{
    private int _users = 1;
    public SKPicture Picture => picture;

    /// <summary>Returns false when it is already gone.</summary>
    public bool Take()
    {
        for (int n = Volatile.Read(ref _users); n > 0; n = Volatile.Read(ref _users))
            if (Interlocked.CompareExchange(ref _users, n + 1, n) == n) return true;
        return false;
    }

    public void Release() { if (Interlocked.Decrement(ref _users) == 0) picture.Dispose(); }
}

/// <summary>Records costumes for the views and keeps the recordings until the costume changes.</summary>
public sealed class CostumePictures(DrawingStore store)
{
    private sealed record Entry(long Version, SharedPicture Picture);
    private const int Most = 12;
    private readonly Dictionary<(string Costume, bool Smooth), Entry> _known = new();
    private readonly Dictionary<string, DrawingRenderer.LayerImages> _images = new(StringComparer.Ordinal);
    private string? _drawing;

    /// <summary>The recording of a costume. <paramref name="smooth"/> softens pixels, for views that show it smaller.</summary>
    public SharedPicture? Get(Drawing d, Costume c, bool smooth)
    {
        if (_drawing != d.Id) { Clear(); _drawing = d.Id; }
        long version = store.VersionOf(d.Id, c.Id);
        if (_known.TryGetValue((c.Id, smooth), out var e) && e.Version == version) return e.Picture;
        if (e is null && _known.Count >= Most) { Clear(); _drawing = d.Id; } // such as while all costumes play
        if (!_images.TryGetValue(c.Id, out var images)) _images[c.Id] = images = new();
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, d.Width, d.Height));
        if (d.Crisp && c.Kind == CostumeKind.Vector)
        {
            // Shown in the pixels it will have, not in those of the screen.
            var pixels = DrawingRenderer.Render(c, d.Width, d.Height, true);
            using var once = new DrawingRenderer.LayerImages();
            DrawingRenderer.Draw(canvas, Costume.Of(pixels, c.Name), true, once, smooth);
        }
        else DrawingRenderer.Draw(canvas, c, d.Crisp, images, smooth);
        var made = new SharedPicture(recorder.EndRecording());
        e?.Picture.Release();
        _known[(c.Id, smooth)] = new(version, made);
        return made;
    }

    public void Clear()
    {
        foreach (var e in _known.Values) e.Picture.Release();
        foreach (var i in _images.Values) i.Dispose();
        _known.Clear();
        _images.Clear();
    }

    /// <summary>A small picture of a costume, for lists.</summary>
    public static Bitmap Thumbnail(Costume c, int width, int height, bool crisp, int size)
    {
        float scale = Math.Min((float)size / width, (float)size / height);
        int w = Math.Max(1, (int)MathF.Round(width * scale)), h = Math.Max(1, (int)MathF.Round(height * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            DrawingRenderer.Draw(canvas, c, crisp, null, smooth: scale < 1);
        }
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, bitmap.GetPixels(), new PixelSize(w, h), new Avalonia.Vector(96, 96), bitmap.RowBytes);
    }
}

/// <summary>Draws a costume into a view with Skia: the backdrop, the costume and the faint neighbours.</summary>
public sealed class CostumeDrawing : ICustomDrawOperation
{
    private readonly List<(SharedPicture Picture, float Opacity)> _pictures;
    private readonly SKMatrix _matrix;
    private readonly SKRect _page;
    private readonly Backdrop _backdrop;
    private readonly SKColor _solid;
    private bool _gone;

    public Rect Bounds { get; }

    public CostumeDrawing(Rect bounds, Matrix3x2 view, int width, int height, IEnumerable<(SharedPicture, float)> pictures, Backdrop backdrop, Rgba solid)
    {
        Bounds = bounds;
        _matrix = new SKMatrix(view.M11, view.M21, view.M31, view.M12, view.M22, view.M32, 0, 0, 1);
        _page = new SKRect(0, 0, width, height);
        _pictures = pictures.Where(p => p.Item1.Take()).ToList();
        (_backdrop, _solid) = (backdrop, solid.Sk());
    }

    private static SKColor Hex(string s) => SKColor.Parse(s);

    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
        using var lease = feature.Lease();
        var c = lease.SkCanvas;
        int save = c.Save();
        c.ClipRect(new SKRect((float)Bounds.X, (float)Bounds.Y, (float)Bounds.Right, (float)Bounds.Bottom));
        var m = _matrix;
        // The page's corners on the screen, also when it is turned.
        using (var page = new SKPath())
        {
            page.AddRect(_page);
            page.Transform(m);
            c.Save();
            c.ClipPath(page, antialias: true);
            Paint(c);
            c.Restore();
        }
        c.Concat(ref m);
        c.ClipRect(_page);
        foreach (var (picture, opacity) in _pictures)
        {
            if (opacity >= 1) { c.DrawPicture(picture.Picture); continue; }
            using var faint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(opacity * 255)) };
            c.SaveLayer(faint);
            c.DrawPicture(picture.Picture);
            c.Restore();
        }
        c.RestoreToCount(save);
    }

    private void Paint(SKCanvas c)
    {
        switch (_backdrop)
        {
            case Backdrop.Light: c.DrawColor(Hex(Tokens.TextHex)); break;
            case Backdrop.Dark: c.DrawColor(Hex(Tokens.PanelHex)); break;
            case Backdrop.Solid: c.DrawColor(_solid); break;
            default:
                // Squares stay the same size on the screen, however close the view is.
                const int size = 8;
                using (var tile = new SKBitmap(size * 2, size * 2))
                {
                    tile.Erase(Hex(_backdrop == Backdrop.Grid ? Tokens.ElevatedHex : Tokens.BorderHex));
                    using (var t = new SKCanvas(tile))
                    using (var p = new SKPaint { Color = Hex(_backdrop == Backdrop.Grid ? Tokens.BorderHex : Tokens.SelectedHex) })
                    {
                        if (_backdrop == Backdrop.Grid) { t.DrawRect(0, 0, size * 2, 1, p); t.DrawRect(0, 0, 1, size * 2, p); }
                        else { t.DrawRect(0, 0, size, size, p); t.DrawRect(size, size, size, size, p); }
                    }
                    using var shader = SKShader.CreateBitmap(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, SKMatrix.CreateTranslation(_matrix.TransX, _matrix.TransY));
                    using var paint = new SKPaint { Shader = shader };
                    c.DrawPaint(paint);
                }
                break;
        }
    }

    public bool HitTest(Point p) => false;
    public bool Equals(ICustomDrawOperation? other) => false;

    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        foreach (var (p, _) in _pictures) p.Release();
    }
}
