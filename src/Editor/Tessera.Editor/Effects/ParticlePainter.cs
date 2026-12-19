using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;
using Tessera.AssetManagement;
using Tessera.Debugging;
using Tessera.Particles;
using Tessera.Projects;
using Tessera.Rendering2D;

namespace Tessera.Editor.Effects;

/// <summary>
/// Draws particles in the editor: thousands of colored quads in a few calls, with the same mixing modes as the game.
/// (Ordinary sprites are drawn one by one by the scene view, which would be too slow here.)
/// </summary>
public sealed class ParticlePainter
{
    private const int MaxQuads = 16000; // one batch is indexed with 16 bits
    private sealed record Picture(SKImage Image, AssetMeta? Meta, bool Smooth);
    private const double FrameTime = 0.025;
    // Seconds one quad takes, measured while drawing (on the drawing thread). Without a graphics card it can be a hundred times more than with one.
    private static double _cost = 5e-6;
    private static Picture? _builtIn;
    private readonly Dictionary<string, Picture?> _pictures = new();

    /// <summary>The last frame was too much for this computer to draw in time, so only a part of it was shown.</summary>
    public bool IsThinned { get; private set; }
    /// <summary>Most quads one call draws on this computer.</summary>
    public static int Budget => (int)Math.Clamp(FrameTime / Volatile.Read(ref _cost), 500, 400000);

    /// <summary>Gives the rest of the editor at least as much time as the preview just took, so a heavy effect never blocks it.</summary>
    public static void Rest(DispatcherTimer timer, TimeSpan worked)
    {
        if (!timer.IsEnabled) return;
        timer.Stop(); // counts from now, not from when this tick was due
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(16, worked.TotalMilliseconds));
        timer.Start();
    }

    private static void Measured(int quads, double seconds)
    {
        if (quads < 300 && seconds < FrameTime) return; // too few to tell
        double old = Volatile.Read(ref _cost), now = seconds / quads;
        Volatile.Write(ref _cost, now > old ? now : old * 0.8 + now * 0.2); // slower at once, faster step by step
    }

    /// <summary>Forgets the images, after files changed.</summary>
    public void Clear() => _pictures.Clear(); // a frame that is still being drawn may use them, so they are not disposed here

    private static Picture BuiltIn => _builtIn ??= new Picture(
        SKImage.FromPixelCopy(new SKImageInfo(ParticleShapes.Width, ParticleShapes.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), ParticleShapes.Pixels, ParticleShapes.Width * 4), null, true);

    private Picture? Find(string? id, GameProject? project)
    {
        if (id is null) return null;
        if (id == ParticleShapes.TextureId) return BuiltIn;
        if (_pictures.TryGetValue(id, out var known)) return known;
        Picture? p = null;
        if (project?.Assets.Get(id) is { } entry)
        {
            try { p = SKImage.FromEncodedData(File.ReadAllBytes(entry.FullPath)) is { } image ? new Picture(image, entry.Meta, entry.Meta.Filter != TextureFilter.Point) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("effects", $"Cannot load {entry.RelativePath}: {ex.Message}"); }
        }
        return _pictures[id] = p;
    }

    /// <summary>Draws the quads from <paramref name="from"/> up to <paramref name="to"/>.</summary>
    /// <param name="ctx">Where to draw.</param>
    /// <param name="sprites">The draw list.</param>
    /// <param name="from">First quad.</param>
    /// <param name="to">Quad after the last one.</param>
    /// <param name="origin">Where the world's 0, 0 is on the screen.</param>
    /// <param name="scale">Pixels for one unit.</param>
    /// <param name="view">Size of the control.</param>
    /// <param name="project">Where images come from.</param>
    public void Draw(DrawingContext ctx, IReadOnlyList<SpriteDraw> sprites, int from, int to, Point origin, double scale, Size view, GameProject? project)
    {
        int total = to - from, budget = Budget;
        IsThinned = total > budget;
        if (IsThinned)
        {
            // Leaves out quads evenly, so the effect keeps its form and the editor keeps answering.
            var some = new SpriteDraw[budget];
            for (int i = 0; i < budget; i++) some[i] = sprites[from + (int)((long)i * total / budget)];
            (sprites, from, to) = (some, 0, budget);
        }
        for (int start = from; start < to;)
        {
            var first = sprites[start];
            int end = start + 1;
            while (end < to && end - start < MaxQuads && sprites[end].TextureId == first.TextureId && sprites[end].Blend == first.Blend) end++;
            var picture = Find(first.TextureId, project);
            int n = end - start;
            var positions = new SKPoint[n * 4];
            var texture = new SKPoint[n * 4];
            var colors = new SKColor[n * 4];
            var indices = new ushort[n * 6];
            for (int i = 0; i < n; i++)
            {
                var d = sprites[start + i];
                int v = i * 4;
                positions[v] = At(d.C0); positions[v + 1] = At(d.C1); positions[v + 2] = At(d.C2); positions[v + 3] = At(d.C3);
                if (picture is not null)
                {
                    var r = SpriteSheet.Resolve(d, picture.Meta, picture.Image.Width, picture.Image.Height);
                    float l = r.X, t = r.Y, rr = r.X + r.Width, b = r.Y + r.Height;
                    if (d.Part is { } part) (l, rr) = (l + r.Width * part.Left, l + r.Width * part.Right);
                    if (d.FlipX) (l, rr) = (rr, l);
                    if (d.FlipY) (t, b) = (b, t);
                    texture[v] = new(l, b); texture[v + 1] = new(rr, b); texture[v + 2] = new(rr, t); texture[v + 3] = new(l, t);
                }
                colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = new SKColor(d.Color.R8, d.Color.G8, d.Color.B8, d.Color.A8);
                int k = i * 6;
                (indices[k], indices[k + 1], indices[k + 2], indices[k + 3], indices[k + 4], indices[k + 5]) = ((ushort)v, (ushort)(v + 1), (ushort)(v + 2), (ushort)v, (ushort)(v + 2), (ushort)(v + 3));
            }
            ctx.Custom(new Batch(new Rect(view), positions, texture, colors, indices, picture, first.Blend));
            start = end;
        }

        SKPoint At(Vector2 p) => new((float)(origin.X + p.X * scale), (float)(origin.Y - p.Y * scale));
    }

    private sealed class Batch(Rect bounds, SKPoint[] positions, SKPoint[] texture, SKColor[] colors, ushort[] indices, Picture? picture, SpriteBlend blend) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            long began = Stopwatch.GetTimestamp();
            using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, positions, picture is null ? null : texture, colors, indices);
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false, FilterQuality = picture is { Smooth: false } ? SKFilterQuality.None : SKFilterQuality.Low };
            using var shader = picture?.Image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            paint.Shader = shader;
            paint.BlendMode = blend switch { SpriteBlend.Additive => SKBlendMode.Plus, SpriteBlend.Multiply => SKBlendMode.Multiply, SpriteBlend.Screen => SKBlendMode.Screen, _ => SKBlendMode.SrcOver };
            lease.SkCanvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
            Measured(positions.Length / 4, Stopwatch.GetElapsedTime(began).TotalSeconds);
        }
    }
}
