using System.Numerics;
using Silk.NET.OpenGL;
using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.Rendering.Rendering2D;

/// <summary>
/// Renders the 2D content of a scene through its main camera. Content comes from every <see cref="ISpriteSource2D"/>
/// component (SpriteRenderer, Tilemap, particles…) via a reused <see cref="RenderQueue2D"/>.
/// </summary>
public sealed class SceneRenderer2D : IDisposable
{
    private readonly GL _gl;
    private readonly SpriteBatch _batch;
    private readonly TextureCache _textures;
    private readonly AssetDatabase _assets;
    private readonly RenderQueue2D _queue = new();

    public SceneRenderer2D(GL gl, AssetDatabase assets)
    {
        _gl = gl;
        _assets = assets;
        _batch = new SpriteBatch(gl);
        _textures = new TextureCache(gl, assets);
        _queue.Assets = assets;
    }

    public int LastDrawCalls => _batch.DrawCalls;
    public int LastSpriteCount => _batch.QuadsDrawn;

    /// <summary>Optional hook to add debug lines (e.g. physics colliders) after sprites are collected.</summary>
    public Action<Scene, RenderQueue2D>? DebugOverlay { get; set; }

    /// <summary>Clears and draws the scene into a viewport of the given pixel size.</summary>
    public void Render(Scene scene, int width, int height)
    {
        _gl.Viewport(0, 0, (uint)Math.Max(1, width), (uint)Math.Max(1, height));
        var camera = CameraMath.FindMainCamera(scene);
        var bg = camera?.BackgroundColor ?? new Core.Color(0.1f, 0.1f, 0.12f);
        _gl.ClearColor(bg.R, bg.G, bg.B, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        var aspect = height > 0 ? (float)width / height : 1f;
        Matrix4x4 viewProj;
        if (camera?.GameObject is { } camObj)
            viewProj = CameraMath.View(scene, camObj) * CameraMath.Projection(camera, aspect);
        else
            viewProj = CameraMath.Projection(new Camera(), aspect); // no camera: default 2D view at origin

        _queue.Aspect = aspect;
        _queue.Projection3D = null;
        _queue.View = ViewOf(viewProj);
        _queue.Build(scene);
        DebugOverlay?.Invoke(scene, _queue);

        _batch.ResetCounts();
        _batch.Begin(viewProj);
        DrawSprites(screen: false);
        Span<Vector2> corners = stackalloc Vector2[4];
        foreach (var line in _queue.Lines)
        {
            var dir = line.B - line.A;
            if (dir.LengthSquared() < 1e-12f) continue;
            var n = Vector2.Normalize(new Vector2(-dir.Y, dir.X)) * (line.Width * 0.5f);
            corners[0] = line.A - n; corners[1] = line.B - n; corners[2] = line.B + n; corners[3] = line.A + n;
            _batch.Draw(null, corners, line.Color);
        }
        _batch.End();
        DrawScreenPass(aspect);
    }

    /// <summary>
    /// Draws the texts and speech bubbles of a 3D scene on top of the finished 3D image. Texts in the world become labels
    /// at their projected position: always facing the camera, the same size at any distance, never hidden by 3D objects.
    /// </summary>
    public void RenderOverlay(Scene scene, int width, int height)
    {
        var aspect = height > 0 ? (float)width / height : 1f;
        var camera = CameraMath.FindMainCamera(scene);
        _queue.Aspect = aspect;
        _queue.Projection3D = camera?.GameObject is { } o ? CameraMath.View(scene, o) * CameraMath.Projection(camera, aspect) : Matrix4x4.Identity;
        _queue.View = null;
        _queue.Build(scene);
        _batch.ResetCounts();
        DrawScreenPass(aspect);
    }

    /// <summary>The smallest upright rectangle around what the camera sees (it can be turned).</summary>
    private static Vector4? ViewOf(Matrix4x4 viewProjection)
    {
        if (!Matrix4x4.Invert(viewProjection, out var inverse)) return null;
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < 4; i++)
        {
            var p = Vector4.Transform(new Vector4((i & 1) * 2 - 1, (i >> 1) * 2 - 1, 0, 1), inverse);
            var at = new Vector2(p.X, p.Y) / p.W;
            if (!float.IsFinite(at.X) || !float.IsFinite(at.Y)) return null;
            (min, max) = (Vector2.Min(min, at), Vector2.Max(max, at));
        }
        return new Vector4(min, max.X, max.Y);
    }

    private void DrawScreenPass(float aspect)
    {
        if (_queue.Sprites.Count == 0 || !_queue.Sprites[^1].Screen) return; // screen content is sorted last
        _batch.Begin(RenderQueue2D.ScreenProjection(aspect));
        DrawSprites(screen: true);
        _batch.End();
    }

    private void DrawSprites(bool screen)
    {
        Span<Vector2> corners = stackalloc Vector2[4];
        foreach (var d in _queue.Sprites)
        {
            if (d.Screen != screen) continue;
            var tex = _textures.Get(d.TextureId);
            var uv = new Vector4(0, 0, 1, 1);
            if (tex is not null && (d.Frame >= 0 || d.Source is not null))
            {
                var r = SpriteSheet.Resolve(d, _assets.Get(d.TextureId)?.Meta, tex.Width, tex.Height);
                // Inset sub-rectangles by half a texel so bilinear filtering never samples the neighbouring frame/tile.
                // Glyphs have their own empty border instead.
                float ix = r.Width > 1 && !tex.IsDistanceField ? 0.5f : 0f, iy = r.Height > 1 && !tex.IsDistanceField ? 0.5f : 0f;
                uv = new Vector4((r.X + ix) / tex.Width, (r.Y + iy) / tex.Height, (r.X + r.Width - ix) / tex.Width, (r.Y + r.Height - iy) / tex.Height);
            }
            if (d.Part is { } part) uv = new Vector4(uv.X + (uv.Z - uv.X) * part.Left, uv.Y, uv.X + (uv.Z - uv.X) * part.Right, uv.W);
            corners[0] = d.C0; corners[1] = d.C1; corners[2] = d.C2; corners[3] = d.C3;
            _batch.Blend = d.Blend;
            _batch.SetEffects(d.Effects, uv, tex is null ? Vector2.One : new Vector2((uv.Z - uv.X) * tex.Width, (uv.W - uv.Y) * tex.Height));
            _batch.Draw(tex, corners, d.Color, uv, d.FlipX, d.FlipY);
        }
        _batch.Blend = SpriteBlend.Alpha;
        _batch.SetEffects(null, default, default);
    }

    public void Dispose()
    {
        _textures.Dispose();
        _batch.Dispose();
    }
}
