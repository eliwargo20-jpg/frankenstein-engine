using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Rendering2D;

/// <summary>Source region of a texture in pixels (origin top-left).</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>How a quad is mixed with what is behind it: covering it, adding light to it, darkening it, or adding light that never burns out to white at once (Screen).</summary>
public enum SpriteBlend { Alpha, Additive, Multiply, Screen }

/// <summary>
/// One textured quad to draw. Corners are world-space in order bottom-left, bottom-right, top-right, top-left.
/// The texture region is either the whole texture (<see cref="Frame"/> = -1, <see cref="Source"/> = null), a sprite-sheet
/// frame index (resolved with <see cref="SpriteSheet"/> once the texture size is known), or an explicit pixel rect.
/// </summary>
public struct SpriteDraw
{
    public string? TextureId;
    public int Frame;
    public PixelRect? Source;
    /// <summary>Which part of the region to use from left (0) to right (1), for pictures that go over several quads. Null = all of it.</summary>
    public (float Left, float Right)? Part;
    public Vector2 C0, C1, C2, C3;
    public Color Color;
    public bool FlipX, FlipY;
    public SpriteBlend Blend;
    /// <summary>Graphic effects the renderer applies to the picture, or null. The ghost effect is already in <see cref="Color"/>.</summary>
    public SpriteEffects? Effects;
    /// <summary>One of very many quads with their own colors (particles). The editor draws these together.</summary>
    public bool Batched;
    /// <summary>Fixed to the screen: drawn above the world. Corners are in screen units (see <see cref="RenderQueue2D.ScreenHeight"/>).</summary>
    public bool Screen;
    public int Layer, Order;
    /// <summary>Insertion order, used as the final sort key (stable hierarchy order).</summary>
    public int Sequence;
    /// <summary>Object that produced the quad (for editor picking); may be null for effects.</summary>
    public GameObject? Owner;
}

/// <summary>A debug line (collider outlines, raycasts) drawn on top of sprites.</summary>
public readonly record struct DebugLine(Vector2 A, Vector2 B, Color Color, float Width = 0.04f);

/// <summary>Implemented by components that draw 2D quads (SpriteRenderer, Tilemap, ParticleEmitter2D, …).</summary>
public interface ISpriteSource2D
{
    /// <summary>Adds this component's quads to the queue. Called once per frame for active objects.</summary>
    void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue);
}

/// <summary>
/// Per-frame list of 2D draws, filled by <see cref="ISpriteSource2D"/> components and consumed by the OpenGL renderer and
/// the editor viewport. Reused between frames to avoid allocations.
/// </summary>
public sealed partial class RenderQueue2D
{
    private readonly List<SpriteDraw> _sprites = new(256);
    private readonly List<DebugLine> _lines = new();
    private int _sequence;

    public IReadOnlyList<SpriteDraw> Sprites => _sprites;
    public IReadOnlyList<DebugLine> Lines => _lines;

    /// <summary>Asset database used by sources to resolve sprite-sheet metadata (may be null in tests).</summary>
    public AssetDatabase? Assets { get; set; }

    /// <summary>The visible part of the world (left, bottom, right, top), so sources can leave out what nobody sees. Null = unknown.</summary>
    public Vector4? View { get; set; }

    /// <summary>True when nothing within <paramref name="radius"/> of <paramref name="center"/> is visible.</summary>
    public bool IsOutsideView(Vector2 center, float radius) =>
        View is { } v && (center.X + radius < v.X || center.Y + radius < v.Y || center.X - radius > v.Z || center.Y - radius > v.W);

    public void Clear()
    {
        _sprites.Clear();
        _lines.Clear();
        _sequence = 0;
        _ui = null;
        ResetOverlays();
    }

    public void Add(SpriteDraw draw)
    {
        draw.Sequence = _sequence++;
        _sprites.Add(draw);
    }

    /// <summary>Adds a quad for a rectangle of <paramref name="size"/> with <paramref name="pivot"/>, transformed by <paramref name="world"/>.</summary>
    public void AddQuad(Matrix4x4 world, Vector2 size, Vector2 pivot, string? textureId, int frame, Color color,
        int layer, int order, GameObject? owner, bool flipX = false, bool flipY = false, PixelRect? source = null, SpriteEffects? effects = null, bool screen = false)
    {
        Span<Vector2> c = stackalloc Vector2[4];
        CameraMath.SpriteCorners(world, size, pivot, c);
        Add(new SpriteDraw
        {
            TextureId = textureId, Frame = frame, Source = source, C0 = c[0], C1 = c[1], C2 = c[2], C3 = c[3],
            Color = color, FlipX = flipX, FlipY = flipY, Layer = layer, Order = order, Owner = owner, Effects = effects, Screen = screen,
        });
    }

    public void AddLine(Vector2 a, Vector2 b, Color color, float width = 0.04f) => _lines.Add(new DebugLine(a, b, color, width));

    /// <summary>Sorts world sprites before screen sprites, then by layer, then order, then insertion sequence.</summary>
    public void Sort()
    {
        // Usually only few sources are out of order. Thousands of particles in one layer are then already sorted.
        for (int i = 1; i < _sprites.Count; i++)
            if (Compare(_sprites[i - 1], _sprites[i]) > 0) { _sprites.Sort(static (a, b) => Compare(a, b)); return; }
    }

    private static int Compare(in SpriteDraw a, in SpriteDraw b) =>
        a.Screen != b.Screen ? a.Screen.CompareTo(b.Screen) : a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Sequence.CompareTo(b.Sequence);

    /// <summary>Clears the queue, collects every active <see cref="ISpriteSource2D"/> in hierarchy order, and sorts.</summary>
    public void Build(Scene scene)
    {
        Clear();
        PrepareScreen(scene);
        var profiler = scene.Services?.Get<Debugging.FrameProfiler>() is { Enabled: true } p ? p : null;
        var objects = scene.Objects;
        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            if (!scene.IsActiveInHierarchy(o)) continue;
            var components = o.Components;
            for (int k = 0; k < components.Count; k++)
            {
                if (components[k] is not ISpriteSource2D src) continue;
                if (profiler is null || components[k] is not (Particles.ParticleSystem2D or Particles.ParticleEmitter2D)) { src.CollectSprites(scene, o, this); continue; }
                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                src.CollectSprites(scene, o, this);
                profiler.Add(components[k], System.Diagnostics.Stopwatch.GetTimestamp() - began, drawing: true);
            }
        }
        if (scene.Services?.Get<SceneChanger>() is { Cover: > 0 } fade) AddFade(fade.Cover);
        Sort();
    }
}

/// <summary>Grid sprite-sheet math shared by the runtime renderer, editor and validation.</summary>
public static class SpriteSheet
{
    /// <summary>Number of columns/rows of frames in a sliced texture of the given pixel size.</summary>
    public static (int Columns, int Rows) GridSize(AssetMeta meta, int textureWidth, int textureHeight)
    {
        if (!meta.IsSpriteSheet) return (1, 1);
        int Count(int total, int cell) => Math.Max(0, (total - 2 * meta.SliceMargin + meta.SliceSpacing) / (cell + meta.SliceSpacing));
        return (Count(textureWidth, meta.SliceWidth), Count(textureHeight, meta.SliceHeight));
    }

    /// <summary>Total frames in a sliced texture.</summary>
    public static int FrameCount(AssetMeta meta, int textureWidth, int textureHeight)
    {
        var (c, r) = GridSize(meta, textureWidth, textureHeight);
        if (meta.Costumes.Count > 0) return (int)Math.Min((long)c * r, meta.Costumes.Count); // the last row can have empty cells
        return (int)Math.Min((long)c * r, int.MaxValue); // 65535x65535 one-pixel cells would overflow int
    }

    /// <summary>
    /// Pixel rect of frame <paramref name="index"/> (row-major from the top-left). Returns the whole texture when the
    /// meta is not a sprite sheet, the index is negative, or the index is out of range.
    /// </summary>
    public static PixelRect GetFrameRect(AssetMeta? meta, int textureWidth, int textureHeight, int index)
    {
        var whole = new PixelRect(0, 0, textureWidth, textureHeight);
        if (meta is null || !meta.IsSpriteSheet) return whole;
        // A drawing's picture holds all its costumes; showing them all at once is never what is meant.
        if (meta.Costumes.Count > 0) index = Math.Clamp(index, 0, meta.Costumes.Count - 1);
        if (index < 0) return whole;
        var (cols, rows) = GridSize(meta, textureWidth, textureHeight);
        if (cols == 0 || index >= (long)cols * rows) return whole;
        int cx = index % cols, cy = index / cols;
        return new PixelRect(meta.SliceMargin + cx * (meta.SliceWidth + meta.SliceSpacing),
            meta.SliceMargin + cy * (meta.SliceHeight + meta.SliceSpacing), meta.SliceWidth, meta.SliceHeight);
    }

    /// <summary>Resolves the pixel source of a draw for a texture of the given size.</summary>
    public static PixelRect Resolve(in SpriteDraw d, AssetMeta? meta, int textureWidth, int textureHeight) =>
        d.Source ?? GetFrameRect(meta, textureWidth, textureHeight, d.Frame);
}
