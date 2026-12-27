using System.Numerics;
using Tessera.Core;

namespace Tessera.Rendering3D;

/// <summary>
/// A small CPU rasterizer for <see cref="RenderQueue3D"/>: depth buffer, back-face culling, near-plane clipping and
/// the game's light formulas at every corner (<see cref="SurfaceShading"/>), and pictures on surfaces. Used by the editor's 3D
/// view, the material preview and tests; the game uses the OpenGL renderer, which lights every pixel and has shadows.
/// Output pixels are 0xAARRGGBB.
/// </summary>
public sealed class SoftwareRenderer3D
{
    private float[] _depth = [];
    public int Width { get; private set; }
    public int Height { get; private set; }
    public uint[] Pixels { get; private set; } = [];
    public int TrianglesDrawn { get; private set; }

    /// <summary>Optional per-draw color override (editor selection highlight).</summary>
    public Func<MeshDraw, Color?>? Highlight { get; set; }

    /// <summary>Gives the picture of a texture asset, or null when there is none (then the surface is plain, like in the game).</summary>
    public Func<string, SurfacePicture?>? Pictures { get; set; }

    /// <summary>Reads a picture that came with a model, or gives null when it can't be read.</summary>
    public Func<ModelPicture, SurfacePicture?>? ModelPictures { get; set; }

    public void Resize(int width, int height)
    {
        width = Math.Clamp(width, 1, 8192);
        height = Math.Clamp(height, 1, 8192);
        if (width == Width && height == Height) return;
        Width = width; Height = height;
        Pixels = new uint[width * height];
        _depth = new float[width * height];
    }

    public void Render(RenderQueue3D queue, Matrix4x4 view, Matrix4x4 projection, Vector3 cameraPosition, Color background)
    {
        uint clear = Pack(background.R, background.G, background.B);
        Array.Fill(Pixels, clear);
        Array.Fill(_depth, float.MaxValue);
        TrianglesDrawn = 0;
        var viewProj = view * projection;
        var shading = new SurfaceShading(queue, cameraPosition);
        foreach (var draw in queue.Draws) if (draw is { InPicture: true, SeeThrough: false }) Draw(draw, Round.Solid, 1);
        foreach (var thing in queue.SeeThrough(cameraPosition))
        {
            foreach (var draw in thing) Draw(draw, Round.DepthOnly, 1);
            foreach (var draw in thing) Draw(draw, Round.SeeThrough, draw.Surface.BaseColor.A);
        }

        void Draw(MeshDraw draw, Round round, float alpha)
        {
            Span<Vertex> poly = stackalloc Vertex[3];
            Span<Vertex> tmp = stackalloc Vertex[8];
            var mesh = draw.Mesh;
            if (draw.Part.Count <= 0) return;
            var mvp = draw.World * viewProj;
            if (!draw.Bounds.IsEmpty && draw.Bounds != default && !draw.Bounds.CanBeSeen(viewProj)) return;
            Matrix4x4.Invert(draw.World, out var inv);
            var normalMatrix = Matrix4x4.Transpose(inv);
            var surface = draw.Surface;
            var albedo = SurfaceShading.ToLinear(Highlight?.Invoke(draw) ?? surface.BaseColor);
            var picture = surface.TextureId is { } id ? Pictures?.Invoke(id) : surface.Picture is { } own ? ModelPictures?.Invoke(own) : null;
            var table = surface.Unlit ? SurfaceShading.Unlit : SurfaceShading.Lit;
            bool flip = draw.World.GetDeterminant() < 0;
            var (points, normals) = draw.Pose?.Corners() ?? (mesh.Positions, mesh.Normals);
            // Triangles share corners, so each one is lit once.
            if (_corners.Length < mesh.Positions.Length) (_corners, _lit) = (new Vertex[mesh.Positions.Length], new int[mesh.Positions.Length]);
            if (_draw == int.MaxValue) { _draw = 0; Array.Clear(_lit); }
            _draw++;
            for (int i = draw.Part.Start; i + 2 < draw.Part.Start + draw.Part.Count; i += 3)
            {
                int i0 = mesh.Indices[i], i1 = mesh.Indices[i + 1], i2 = mesh.Indices[i + 2];
                if (flip) (i1, i2) = (i2, i1);
                poly[0] = Corner(i0); poly[1] = Corner(i1); poly[2] = Corner(i2);
                int count = ClipNear(poly, 3, tmp);
                for (int k = 1; k + 1 < count; k++) Rasterize(tmp[0], tmp[k], tmp[k + 1], picture, table, round, alpha);
            }

            Vertex Corner(int index)
            {
                if (_lit[index] == _draw) return _corners[index];
                _lit[index] = _draw;
                return _corners[index] = MakeVertex(points[index], normals[index], mesh.UVs[index], draw.World, mvp, normalMatrix, shading, surface, albedo);
            }
        }
    }

    private enum Round { Solid, DepthOnly, SeeThrough }

    private Vertex[] _corners = [];
    /// <summary>The draw in which each corner was lit last.</summary>
    private int[] _lit = [];
    private int _draw;

    private struct Vertex
    {
        public Vector4 Clip;
        /// <summary>Linear light: what the picture is multiplied with, and what comes on top.</summary>
        public Vector3 Pictured, Own;
        public Vector2 Uv;
    }

    private static Vertex MakeVertex(Vector3 p, Vector3 normal, Vector2 uv, Matrix4x4 world, Matrix4x4 mvp, Matrix4x4 normalMatrix, SurfaceShading shading, in SurfaceData surface, Vector3 albedo)
    {
        var vertex = new Vertex { Clip = Vector4.Transform(new Vector4(p, 1), mvp), Uv = uv * surface.Tiling, Pictured = albedo };
        if (surface.Unlit) return vertex;
        var n = Vector3.TransformNormal(normal, normalMatrix);
        n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
        (vertex.Pictured, vertex.Own) = shading.At(surface, albedo, Vector3.Transform(p, world), n);
        return vertex;
    }

    /// <summary>Clips a polygon against the near plane (w &gt; small epsilon, z &gt; -w is handled by w for perspective).</summary>
    private static int ClipNear(Span<Vertex> input, int count, Span<Vertex> output)
    {
        const float eps = 1e-4f;
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            var a = input[i];
            var b = input[(i + 1) % count];
            // System.Numerics projections map the near plane to clip z = 0 (depth range 0..1), so "in front" is z >= 0.
            float da = a.Clip.Z, db = b.Clip.Z;
            bool ina = da >= 0 && a.Clip.W > eps, inb = db >= 0 && b.Clip.W > eps;
            if (ina && n < output.Length) output[n++] = a;
            if (ina != inb && n < output.Length)
            {
                float t = da / (da - db);
                output[n++] = new Vertex { Clip = Vector4.Lerp(a.Clip, b.Clip, t), Pictured = Vector3.Lerp(a.Pictured, b.Pictured, t), Own = Vector3.Lerp(a.Own, b.Own, t), Uv = Vector2.Lerp(a.Uv, b.Uv, t) };
            }
        }
        return n;
    }

    private void Rasterize(in Vertex a, in Vertex b, in Vertex c, SurfacePicture? picture, byte[] table, Round round, float alpha)
    {
        if (a.Clip.W <= 0 || b.Clip.W <= 0 || c.Clip.W <= 0) return;
        Vector3 Screen(Vector4 clip) => new((clip.X / clip.W * 0.5f + 0.5f) * Width, (1 - (clip.Y / clip.W * 0.5f + 0.5f)) * Height, clip.Z / clip.W);
        var p0 = Screen(a.Clip); var p1 = Screen(b.Clip); var p2 = Screen(c.Clip);
        float area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X);
        if (area >= 0) return; // back face (screen y points down, so counter-clockwise front faces have negative area)
        int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X))));
        int maxX = Math.Min(Width - 1, (int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))));
        int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y))));
        int maxY = Math.Min(Height - 1, (int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))));
        if (minX > maxX || minY > maxY) return;
        if (round != Round.DepthOnly) TrianglesDrawn++;
        float invArea = 1f / area;
        // Perspective-correct color: interpolate color/w and 1/w.
        float w0 = 1 / a.Clip.W, w1 = 1 / b.Clip.W, w2 = 1 / c.Clip.W;
        // Without a picture both parts of the light are one.
        var c0 = (picture is null ? a.Pictured + a.Own : a.Pictured) * w0; var c1 = (picture is null ? b.Pictured + b.Own : b.Pictured) * w1; var c2 = (picture is null ? c.Pictured + c.Own : c.Pictured) * w2;
        var o0 = a.Own * w0; var o1 = b.Own * w1; var o2 = c.Own * w2;
        var t0 = a.Uv * w0; var t1 = b.Uv * w1; var t2 = c.Uv * w2;
        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            int row = y * Width;
            for (int x = minX; x <= maxX; x++)
            {
                float px = x + 0.5f;
                float e0 = ((p2.X - p1.X) * (py - p1.Y) - (p2.Y - p1.Y) * (px - p1.X)) * invArea;
                float e1 = ((p0.X - p2.X) * (py - p2.Y) - (p0.Y - p2.Y) * (px - p2.X)) * invArea;
                float e2 = 1 - e0 - e1;
                if (e0 < 0 || e1 < 0 || e2 < 0) continue;
                float z = e0 * p0.Z + e1 * p1.Z + e2 * p2.Z;
                if (z < 0 || z > 1 || (round == Round.SeeThrough ? z > _depth[row + x] : z >= _depth[row + x])) continue;
                // A bit nearer once it is mixed in: a pixel on the edge of two triangles belongs to both, and must not be mixed twice.
                _depth[row + x] = round == Round.SeeThrough ? z - 2e-6f : z;
                if (round == Round.DepthOnly) continue;
                float iw = e0 * w0 + e1 * w1 + e2 * w2;
                var col = (c0 * e0 + c1 * e1 + c2 * e2) / iw;
                if (picture is not null)
                {
                    var uv = (t0 * e0 + t1 * e1 + t2 * e2) / iw;
                    col = col * picture.Sample(uv.X, uv.Y) + (o0 * e0 + o1 * e1 + o2 * e2) / iw;
                }
                uint on = SurfaceShading.Screen(table, col);
                Pixels[row + x] = round == Round.Solid ? on : Mix(Pixels[row + x], on, alpha);
            }
        }
    }

    /// <summary>
    /// Draws a depth-tested, alpha-blended world-space line after <see cref="Render"/> (editor grid). Lines behind meshes are hidden.
    /// </summary>
    public void Line(Vector3 a, Vector3 b, Matrix4x4 viewProj, Color color)
    {
        var ca = Vector4.Transform(new Vector4(a, 1), viewProj);
        var cb = Vector4.Transform(new Vector4(b, 1), viewProj);
        if (ca.Z < 0 && cb.Z < 0) return;
        if (ca.Z < 0) ca = Vector4.Lerp(ca, cb, -ca.Z / (cb.Z - ca.Z));
        else if (cb.Z < 0) cb = Vector4.Lerp(cb, ca, -cb.Z / (ca.Z - cb.Z));
        if (ca.W <= 1e-5f || cb.W <= 1e-5f) return;
        Vector3 S(Vector4 c) => new((c.X / c.W * 0.5f + 0.5f) * Width, (1 - (c.Y / c.W * 0.5f + 0.5f)) * Height, c.Z / c.W);
        var p0 = S(ca); var p1 = S(cb);
        // Clip to the screen rectangle (Liang-Barsky) so near-plane endpoints far off-screen don't spread the samples thin.
        float t0 = 0, t1 = 1, ddx = p1.X - p0.X, ddy = p1.Y - p0.Y;
        bool Clip(float p, float q)
        {
            if (MathF.Abs(p) < 1e-9f) return q >= 0;
            float r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
        if (!Clip(-ddx, p0.X) || !Clip(ddx, Width - 1 - p0.X) || !Clip(-ddy, p0.Y) || !Clip(ddy, Height - 1 - p0.Y)) return;
        var q0 = Vector3.Lerp(p0, p1, t0); var q1 = Vector3.Lerp(p0, p1, t1);
        p0 = q0; p1 = q1;
        float dx = p1.X - p0.X, dy = p1.Y - p0.Y;
        int steps = (int)MathF.Min(MathF.Ceiling(MathF.Max(MathF.Abs(dx), MathF.Abs(dy))), 20000);
        if (steps <= 0) return;
        float alpha = Math.Clamp(color.A, 0, 1);
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            int x = (int)(p0.X + dx * t), y = (int)(p0.Y + dy * t);
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) continue;
            float z = p0.Z + (p1.Z - p0.Z) * t;
            int k = y * Width + x;
            // Depth is nonlinear and bunched near 1 far away, so allow a small relative margin: lines lying on a surface stay visible.
            if (z > _depth[k] + (1 - _depth[k]) * 0.02f + 1e-6f) continue;
            uint dst = Pixels[k];
            float r = ((dst >> 16) & 0xFF) / 255f, g = ((dst >> 8) & 0xFF) / 255f, bl = (dst & 0xFF) / 255f;
            Pixels[k] = Pack(r + (color.R - r) * alpha, g + (color.G - g) * alpha, bl + (color.B - bl) * alpha);
        }
    }

    private static uint Mix(uint under, uint over, float alpha)
    {
        uint a = (uint)(alpha * 256), b = 256 - a;
        return 0xFF000000u | ((under & 0xFF00FF) * b + (over & 0xFF00FF) * a >> 8) & 0xFF00FF | ((under & 0xFF00) * b + (over & 0xFF00) * a >> 8) & 0xFF00;
    }

    private static uint Pack(float r, float g, float b) =>
        0xFF000000u | ((uint)(Math.Clamp(r, 0, 1) * 255 + 0.5f) << 16) | ((uint)(Math.Clamp(g, 0, 1) * 255 + 0.5f) << 8) | (uint)(Math.Clamp(b, 0, 1) * 255 + 0.5f);

    /// <summary>Projects a world point to pixel coordinates; null when behind the camera.</summary>
    public static Vector2? Project(Vector3 world, Matrix4x4 viewProj, int width, int height)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), viewProj);
        if (clip.W <= 1e-4f) return null;
        return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * width, (1 - (clip.Y / clip.W * 0.5f + 0.5f)) * height);
    }
}
