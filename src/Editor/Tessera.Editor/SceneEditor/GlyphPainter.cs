using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Tessera.Rendering2D;
using PixelRect = Tessera.Rendering2D.PixelRect;
using TsColor = Tessera.Core.Color;

namespace Tessera.Editor.SceneEditor;

/// <summary>
/// Draws the built-in font and the fonts of the project in the editor views. The game's shader turns the distance-field atlas into sharp
/// letters; Avalonia has no such shader, so each glyph is converted once per color into a small bitmap and cached.
/// </summary>
internal sealed class GlyphPainter : IDisposable
{
    private const int Scale = 2; // bitmap pixels per atlas pixel, so letters stay sharp when the view is zoomed in
    private const int MaxCached = 2000;

    private readonly Dictionary<(string Font, PixelRect Source, uint Rgb), WriteableBitmap> _glyphs = new();
    private byte[]? _atlas;
    private int _width;
    private (byte[] Pixels, int Width) _from;

    /// <summary>Draws one quad of a font. Corners are view pixels, in <see cref="SpriteDraw"/> order.</summary>
    public void Draw(DrawingContext ctx, AssetManagement.AssetDatabase assets, in SpriteDraw d, Point bottomLeft, Point topRight, Point topLeft)
    {
        if (d.Source is not { Width: > 0, Height: > 0 } source) return;
        var glyph = Glyph(assets, d.TextureId!, source, d.Color);
        double w = source.Width * Scale, h = source.Height * Scale;
        var m = new Matrix((topRight.X - topLeft.X) / w, (topRight.Y - topLeft.Y) / w, (bottomLeft.X - topLeft.X) / h, (bottomLeft.Y - topLeft.Y) / h, topLeft.X, topLeft.Y);
        // Aliased quad edges: the pieces of a rounded box touch exactly, without faint lines between them.
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality, EdgeMode = EdgeMode.Aliased }))
        using (ctx.PushTransform(m))
        using (ctx.PushOpacity(d.Color.A))
            ctx.DrawImage(glyph, new Rect(0, 0, w, h), new Rect(0, 0, w, h));
    }

    private WriteableBitmap Glyph(AssetManagement.AssetDatabase assets, string font, PixelRect r, TsColor color)
    {
        var key = (font, r, (uint)(color.R8 << 16 | color.G8 << 8 | color.B8));
        if (_glyphs.TryGetValue(key, out var cached)) return cached;
        if (_glyphs.Count >= MaxCached) Clear();
        if (ProjectFonts.ByTexture(assets, font) is { } own) _from = (own.Pixels, FileFont.AtlasWidth);
        else { LoadAtlas(); _from = (_atlas!, _width); }
        int w = r.Width * Scale, h = r.Height * Scale;
        var pixels = new byte[w * h * 4];
        float edge = BuiltInFont.Default.Spread * 2 * Scale; // stored value 0..1 to distance in bitmap pixels
        for (int y = 0, o = 0; y < h; y++)
            for (int x = 0; x < w; x++, o += 4)
            {
                float a = Math.Clamp((Sample(r, (x + 0.5f) / Scale - 0.5f, (y + 0.5f) / Scale - 0.5f) / 255f - 0.5f) * edge + 0.5f, 0, 1);
                pixels[o] = (byte)(color.B8 * a);
                pixels[o + 1] = (byte)(color.G8 * a);
                pixels[o + 2] = (byte)(color.R8 * a);
                pixels[o + 3] = (byte)(255 * a);
            }
        var bitmap = new WriteableBitmap(new PixelSize(w, h), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bitmap.Lock())
            for (int y = 0; y < h; y++) Marshal.Copy(pixels, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
        _glyphs[key] = bitmap;
        return bitmap;
    }

    /// <summary>Bilinear atlas value at a position inside the region (clamped to it).</summary>
    private float Sample(PixelRect r, float x, float y)
    {
        x = Math.Clamp(x, 0, r.Width - 1);
        y = Math.Clamp(y, 0, r.Height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, r.Width - 1), y1 = Math.Min(y0 + 1, r.Height - 1);
        float At(int px, int py) => _from.Pixels[(r.Y + py) * _from.Width + r.X + px];
        float top = At(x0, y0) + (At(x1, y0) - At(x0, y0)) * (x - x0), bottom = At(x0, y1) + (At(x1, y1) - At(x0, y1)) * (x - x0);
        return top + (bottom - top) * (y - y0);
    }

    private void LoadAtlas()
    {
        if (_atlas is not null) return;
        using var stream = BuiltInFont.OpenAtlas();
        var image = StbImageSharp.ImageResult.FromStream(stream, StbImageSharp.ColorComponents.Grey); // the same decoder the game uses
        (_width, _atlas) = (image.Width, image.Data);
    }

    /// <summary>The rectangle around everything an object draws with the font, or null when it draws no text.</summary>
    public static (Vector2 Min, Vector2 Max)? BoundsOf(RenderQueue2D queue, EntityComponentSystem.GameObject owner)
    {
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var d in queue.Sprites)
        {
            if (d.Owner != owner || !TextFont.IsFont(d.TextureId)) continue;
            min = Vector2.Min(min, Vector2.Min(Vector2.Min(d.C0, d.C1), Vector2.Min(d.C2, d.C3)));
            max = Vector2.Max(max, Vector2.Max(Vector2.Max(d.C0, d.C1), Vector2.Max(d.C2, d.C3)));
        }
        return min.X <= max.X ? (min, max) : null;
    }

    private void Clear()
    {
        foreach (var b in _glyphs.Values) b.Dispose();
        _glyphs.Clear();
    }

    public void Dispose() => Clear();
}
