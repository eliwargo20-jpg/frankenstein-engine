using System.Numerics;
using Tessera.Core;

namespace Tessera.Rendering3D;

/// <summary>
/// A small CPU rasterizer for <see cref="RenderQueue3D"/>: depth buffer, back-face culling, near-plane clipping and
/// per-vertex lighting (ambient, directional, point and spot lights with a soft specular highlight). Used by the editor's
/// 3D viewport and by tests; the game uses the OpenGL renderer (textures and shadows are GPU-only).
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
        Span<Vertex> poly = stackalloc Vertex[8];
        Span<Vertex> tmp = stackalloc Vertex[8];
        foreach (var draw in queue.Draws)
        {
            var mesh = draw.Mesh;
            var mvp = draw.World * viewProj;
            Matrix4x4.Invert(draw.World, out var inv);
            var normalMatrix = Matrix4x4.Transpose(inv);
            var surface = draw.Surface;
            var tint = Highlight?.Invoke(draw);
            var baseColor = tint ?? surface.BaseColor;
            bool flip = draw.World.GetDeterminant() < 0;
            var lit = new Vector3[3];
            for (int i = draw.Part.Start; i + 2 < draw.Part.Start + draw.Part.Count; i += 3)
            {
                int i0 = mesh.Indices[i], i1 = mesh.Indices[i + 1], i2 = mesh.Indices[i + 2];
                if (flip) (i1, i2) = (i2, i1);
                int count = 3;
                poly[0] = MakeVertex(mesh, i0, draw.World, mvp, normalMatrix, queue, surface, baseColor, cameraPosition);
                poly[1] = MakeVertex(mesh, i1, draw.World, mvp, normalMatrix, queue, surface, baseColor, cameraPosition);
                poly[2] = MakeVertex(mesh, i2, draw.World, mvp, normalMatrix, queue, surface, baseColor, cameraPosition);
                count = ClipNear(poly, count, tmp);
                if (count < 3) continue;
                for (int k = 1; k + 1 < count; k++) Rasterize(tmp[0], tmp[k], tmp[k + 1]);
            }
        }
    }

    private struct Vertex
    {
        public Vector4 Clip;
        public Vector3 Color;
    }

    private static Vertex MakeVertex(Mesh mesh, int index, Matrix4x4 world, Matrix4x4 mvp, Matrix4x4 normalMatrix, RenderQueue3D queue,
        SurfaceData surface, Color baseColor, Vector3 cameraPosition)
    {
        var p = mesh.Positions[index];
        var clip = Vector4.Transform(new Vector4(p, 1), mvp);
        var albedo = new Vector3(baseColor.R, baseColor.G, baseColor.B);
        Vector3 color;
        if (surface.Unlit) color = albedo;
        else
        {
            var wp = Vector3.Transform(p, world);
            var n = Vector3.TransformNormal(mesh.Normals[index], normalMatrix);
            n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
            var toEye = cameraPosition - wp;
            toEye = toEye.LengthSquared() > 1e-12f ? Vector3.Normalize(toEye) : Vector3.UnitZ;
            float shininess = 2 + (1 - surface.Roughness) * (1 - surface.Roughness) * 120;
            float specStrength = (1 - surface.Roughness) * 0.6f;
            var specTint = Vector3.Lerp(Vector3.One, albedo, surface.Metallic);
            var diffuseWeight = 1 - surface.Metallic * 0.8f;
            color = queue.Ambient * albedo;
            foreach (var l in queue.Lights)
            {
                Vector3 toLight; float atten = 1;
                if (l.Type == LightType.Directional) toLight = -l.Direction;
                else
                {
                    var d = l.Position - wp;
                    float dist = d.Length();
                    if (dist > l.Range) continue;
                    toLight = dist > 1e-6f ? d / dist : Vector3.UnitY;
                    float x = dist / l.Range;
                    atten = MathF.Max(0, 1 - x * x);
                    atten *= atten;
                    if (l.Type == LightType.Spot)
                    {
                        float cos = Vector3.Dot(-toLight, l.Direction);
                        atten *= Math.Clamp((cos - l.CosOuter) / MathF.Max(1e-4f, l.CosInner - l.CosOuter), 0, 1);
                    }
                }
                float ndl = MathF.Max(0, Vector3.Dot(n, toLight));
                if (ndl <= 0) continue;
                var h = Vector3.Normalize(toLight + toEye);
                float spec = MathF.Pow(MathF.Max(0, Vector3.Dot(n, h)), shininess) * specStrength;
                color += l.Color * atten * (albedo * ndl * diffuseWeight + specTint * spec * ndl);
            }
            color += new Vector3(surface.Emissive.R, surface.Emissive.G, surface.Emissive.B);
        }
        return new Vertex { Clip = clip, Color = color };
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
                output[n++] = new Vertex { Clip = Vector4.Lerp(a.Clip, b.Clip, t), Color = Vector3.Lerp(a.Color, b.Color, t) };
            }
        }
        return n;
    }

    private void Rasterize(Vertex a, Vertex b, Vertex c)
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
        TrianglesDrawn++;
        float invArea = 1f / area;
        // Perspective-correct color: interpolate color/w and 1/w.
        float w0 = 1 / a.Clip.W, w1 = 1 / b.Clip.W, w2 = 1 / c.Clip.W;
        var c0 = a.Color * w0; var c1 = b.Color * w1; var c2 = c.Color * w2;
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
                if (z < 0 || z > 1 || z >= _depth[row + x]) continue;
                _depth[row + x] = z;
                float iw = e0 * w0 + e1 * w1 + e2 * w2;
                var col = (c0 * e0 + c1 * e1 + c2 * e2) / iw;
                Pixels[row + x] = Pack(Tone(col.X), Tone(col.Y), Tone(col.Z));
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

    private static float Tone(float v) => v <= 0 ? 0 : v >= 1 ? 1 : v;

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
