using System.Numerics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tessera.AssetManagement;
using Tessera.Editor.Effects;
using Tessera.Projects;
using Tessera.Rendering2D;
using AvPoint = Avalonia.Point;
using AvColor = Avalonia.Media.Color;

namespace Tessera.Editor.SceneEditor;

/// <summary>Draws the sprites, texts and particles of a <see cref="RenderQueue2D"/> in an editor view, the way the game shows them.</summary>
internal sealed class SpritePainter
{
    private readonly Dictionary<string, Bitmap?> _bitmaps = new();
    private readonly GlyphPainter _glyphs = new();
    private readonly ParticlePainter _particles = new();

    /// <summary>Forgets the pictures, after files or the project changed.</summary>
    public void Clear()
    {
        foreach (var b in _bitmaps.Values) b?.Dispose();
        _bitmaps.Clear();
        foreach (var tb in _tinted.Values) tb?.Dispose();
        _tinted.Clear();
        _particles.Clear();
    }

    /// <summary>Draws the sprites in their order. <c>toView</c> turns the queue's units into view pixels.</summary>
    public void Draw(DrawingContext ctx, IReadOnlyList<SpriteDraw> sprites, Func<Vector2, AvPoint> toView, double pixelsPerUnit, Size size, GameProject project)
    {
        for (int i = 0; i < sprites.Count; i++)
        {
            var d = sprites[i];
            if (d.Batched)
            {
                int end = i + 1;
                while (end < sprites.Count && sprites[end].Batched) end++;
                _particles.Draw(ctx, sprites, i, end, toView(Vector2.Zero), pixelsPerUnit, size, project);
                i = end - 1;
                continue;
            }
            var s0 = toView(d.C0); var s1 = toView(d.C1); var s2 = toView(d.C2); var s3 = toView(d.C3);
            // Cull quads that are entirely off-screen (large tilemaps).
            double minX = Math.Min(Math.Min(s0.X, s1.X), Math.Min(s2.X, s3.X)), maxX = Math.Max(Math.Max(s0.X, s1.X), Math.Max(s2.X, s3.X));
            double minY = Math.Min(Math.Min(s0.Y, s1.Y), Math.Min(s2.Y, s3.Y)), maxY = Math.Max(Math.Max(s0.Y, s1.Y), Math.Max(s2.Y, s3.Y));
            if (maxX < 0 || maxY < 0 || minX > size.Width || minY > size.Height) continue;
            if (TextFont.IsFont(d.TextureId)) { _glyphs.Draw(ctx, project.Assets, d, s0, s2, s3); continue; }
            var bmp = GetBitmap(project, d.TextureId, out var filter, out var meta);
            var c = d.Color;
            if (bmp is not null && (c.R8 != 255 || c.G8 != 255 || c.B8 != 255)) bmp = GetTinted(d.TextureId!, bmp, c);
            if (bmp is null)
            {
                ctx.DrawGeometry(new SolidColorBrush(AvColor.FromArgb(c.A8, c.R8, c.G8, c.B8)), null, Quad(s0, s1, s2, s3));
                continue;
            }
            // Map source pixels onto the quad: x axis along the top edge, y axis down the left edge.
            var (tl, tr, bl) = (d.FlipX, d.FlipY) switch
            {
                (false, false) => (s3, s2, s0),
                (true, false) => (s2, s3, s1),
                (false, true) => (s0, s1, s3),
                (true, true) => (s1, s0, s2),
            };
            var src = SpriteSheet.Resolve(d, meta, bmp.PixelSize.Width, bmp.PixelSize.Height);
            double w = src.Width, h = src.Height;
            if (w <= 0 || h <= 0) continue;
            var m = new Matrix((tr.X - tl.X) / w, (tr.Y - tl.Y) / w, (bl.X - tl.X) / h, (bl.Y - tl.Y) / h, tl.X, tl.Y);
            using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = filter == TextureFilter.Point ? Avalonia.Media.Imaging.BitmapInterpolationMode.None : Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality }))
            using (ctx.PushTransform(m))
            using (ctx.PushOpacity(c.A))
                ctx.DrawImage(bmp, new Rect(src.X, src.Y, w, h), new Rect(0, 0, w, h));
        }
    }

    private Bitmap? GetBitmap(GameProject project, string? assetId, out TextureFilter filter, out AssetMeta? meta)
    {
        filter = TextureFilter.Linear;
        meta = null;
        if (string.IsNullOrEmpty(assetId)) return null;
        var entry = project.Assets.Get(assetId);
        if (entry is null) return null;
        filter = entry.Meta.Filter;
        meta = entry.Meta;
        if (_bitmaps.TryGetValue(assetId, out var b)) return b;
        try { b = new Bitmap(entry.FullPath); }
        catch (Exception ex) { Debugging.Log.Warn("viewport", $"Cannot load {entry.RelativePath}: {ex.Message}"); b = null; }
        _bitmaps[assetId] = b;
        return b;
    }

    private readonly Dictionary<(string Id, uint Rgb), Bitmap?> _tinted = new();

    /// <summary>
    /// The runtime multiplies texture colour by the sprite's tint; Avalonia can only apply opacity, so tinted textures are
    /// drawn from a cached copy whose pixels are pre-multiplied by the tint's RGB (alpha is applied separately).
    /// </summary>
    private Bitmap GetTinted(string assetId, Bitmap source, Tessera.Core.Color tint)
    {
        var key = (assetId, (uint)(tint.R8 << 16 | tint.G8 << 8 | tint.B8));
        if (_tinted.TryGetValue(key, out var cached)) return cached ?? source;
        if (_tinted.Count >= 128) { foreach (var b in _tinted.Values) b?.Dispose(); _tinted.Clear(); }
        WriteableBitmap? result = null;
        try
        {
            var size = source.PixelSize;
            result = new WriteableBitmap(size, source.Dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using var fb = result.Lock();
            source.CopyPixels(fb, Avalonia.Platform.AlphaFormat.Premul);
            int stride = fb.RowBytes, bytes = stride * size.Height;
            var px = new byte[bytes];
            System.Runtime.InteropServices.Marshal.Copy(fb.Address, px, 0, bytes);
            int rb = tint.R8, gb = tint.G8, bb = tint.B8;
            for (int y = 0; y < size.Height; y++)
                for (int i = y * stride, end = i + size.Width * 4; i < end; i += 4)
                {
                    px[i] = (byte)(px[i] * bb / 255);         // B
                    px[i + 1] = (byte)(px[i + 1] * gb / 255); // G
                    px[i + 2] = (byte)(px[i + 2] * rb / 255); // R
                }
            System.Runtime.InteropServices.Marshal.Copy(px, 0, fb.Address, bytes);
        }
        catch (Exception ex)
        {
            Debugging.Log.Warn("viewport", $"Tint preview unavailable: {ex.Message}");
            result?.Dispose();
            result = null;
        }
        _tinted[key] = result;
        return result ?? source;
    }

    private static StreamGeometry Quad(AvPoint a, AvPoint b, AvPoint c, AvPoint d)
    {
        var g = new StreamGeometry();
        using var s = g.Open();
        s.BeginFigure(a, true); s.LineTo(b); s.LineTo(c); s.LineTo(d); s.EndFigure(true);
        return g;
    }
}
