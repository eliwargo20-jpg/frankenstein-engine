using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Rendering2D;

namespace Tessera.Rendering3D;

/// <summary>
/// The light on a surface, calculated like the game's shader (SceneRenderer3D) does, but without shadows. Change both together:
/// the editor's 3D view and the material preview promise what the game shows.
/// </summary>
internal sealed class SurfaceShading
{
    private readonly RenderQueue3D _queue;
    private readonly Vector3 _ambient, _eye;
    private readonly Vector3[] _lights;

    public SurfaceShading(RenderQueue3D queue, Vector3 eye)
    {
        (_queue, _eye) = (queue, eye);
        _ambient = ToLinear(queue.Ambient);
        _lights = queue.Lights.Select(l => ToLinear(l.Color)).ToArray();
    }

    public static Vector3 ToLinear(Vector3 c) => new(MathF.Pow(MathF.Max(0, c.X), 2.2f), MathF.Pow(MathF.Max(0, c.Y), 2.2f), MathF.Pow(MathF.Max(0, c.Z), 2.2f));
    public static Vector3 ToLinear(Color c) => ToLinear(new Vector3(c.R, c.G, c.B));

    /// <summary>
    /// The linear light a point sends to the eye, in two parts: what the surface's picture is multiplied with, and what comes on top of it.
    /// Reflections use the base color without the picture to decide how strong they are; their color has the picture.
    /// </summary>
    public (Vector3 Pictured, Vector3 Own) At(in SurfaceData s, Vector3 albedo, Vector3 position, Vector3 n)
    {
        var v = _eye - position;
        v = v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitZ;
        float metallic = s.Metallic, rough = Math.Clamp(s.Roughness, 0.04f, 1f), a = rough * rough, plain = 0.04f * (1 - metallic);
        var tinted = albedo * metallic;
        var f0 = new Vector3(plain) + tinted;

        float edge = Pow5(1 - MathF.Max(Vector3.Dot(n, v), 0)), fill = 1.2f - rough * 0.6f;
        var pictured = _ambient * albedo * (1 - metallic) + _ambient * tinted * (1 - edge) * fill;
        var own = _ambient * (new Vector3(plain * (1 - edge)) + Vector3.Max(new Vector3(1 - rough), f0) * edge) * fill;

        for (int i = 0; i < _lights.Length; i++)
        {
            var light = _queue.Lights[i];
            Vector3 l;
            float atten = 1;
            if (light.Type == LightType.Directional) l = -light.Direction;
            else
            {
                var d = light.Position - position;
                float dist = d.Length();
                if (dist > light.Range) continue;
                l = d / MathF.Max(dist, 1e-4f);
                float x = dist / light.Range;
                atten = 1 - x * x;
                atten *= atten;
                if (light.Type == LightType.Spot)
                    atten *= Math.Clamp((Vector3.Dot(-l, light.Direction) - light.CosOuter) / MathF.Max(light.CosInner - light.CosOuter, 1e-4f), 0, 1);
            }
            float ndl = Vector3.Dot(n, l);
            if (ndl <= 0) continue;
            var half = l + v;
            var h = half.LengthSquared() > 1e-12f ? Vector3.Normalize(half) : n;
            float ndh = MathF.Max(Vector3.Dot(n, h), 0), ndv = MathF.Max(Vector3.Dot(n, v), 1e-4f), vdh = MathF.Max(Vector3.Dot(v, h), 0);
            float dd = ndh * ndh * (a * a - 1) + 1;
            float spread = a * a / (MathF.PI * dd * dd);
            float k = (rough + 1) * (rough + 1) / 8;
            float hidden = ndv / (ndv * (1 - k) + k) * (ndl / (ndl * (1 - k) + k));
            float mirror = spread * hidden / MathF.Max(4 * ndv * ndl, 1e-4f), grazing = Pow5(1 - vdh);
            var fresnel = f0 * (1 - grazing) + new Vector3(grazing);
            var c = _lights[i] * (MathF.PI * ndl * atten);
            pictured += c * ((Vector3.One - fresnel) * (1 - metallic) * albedo / MathF.PI + tinted * (mirror * (1 - grazing)));
            own += c * (mirror * (plain * (1 - grazing) + grazing));
        }
        return (pictured, own + ToLinear(s.Emissive));
    }

    private static float Pow5(float x) { float x2 = x * x; return x2 * x2 * x; }

    // Going back to screen colors needs a power for every pixel, so the results are looked up. The steps are even in the
    // square root, because the eye sees dark steps best.
    private const int Steps = 4096;
    private const float LitMax = 5f / 3; // where the tone curve reaches white
    /// <summary>Screen brightness (0 to 255) of lit surfaces, with the game's gentle tone curve, and of surfaces that ignore light.</summary>
    public static readonly byte[] Lit = Table(LitMax, x => x / (x + 1) * 1.6f), Unlit = Table(LitMax, x => x);

    private static byte[] Table(float max, Func<float, float> curve)
    {
        var t = new byte[Steps + 1];
        for (int i = 0; i <= Steps; i++)
        {
            float root = i / (float)Steps;
            t[i] = (byte)(MathF.Pow(Math.Clamp(curve(root * root * max), 0, 1), 1 / 2.2f) * 255 + 0.5f);
        }
        return t;
    }

    public static uint Screen(byte[] table, Vector3 linear)
    {
        var r = Vector3.SquareRoot(Vector3.Clamp(linear / LitMax, Vector3.Zero, Vector3.One)) * Steps;
        return 0xFF000000u | (uint)table[(int)(r.X + 0.5f)] << 16 | (uint)table[(int)(r.Y + 0.5f)] << 8 | table[(int)(r.Z + 0.5f)];
    }
}

/// <summary>A decoded picture on a 3D surface. It repeats, like in the game.</summary>
public sealed class SurfacePicture(ImagePixels pixels, TextureFilter filter)
{
    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(i => MathF.Pow(i / 255f, 2.2f)).ToArray();

    /// <summary>The linear color at a texture coordinate.</summary>
    public Vector3 Sample(float u, float v)
    {
        if (!float.IsFinite(u) || !float.IsFinite(v)) return Vector3.One;
        int w = pixels.Width, h = pixels.Height;
        float x = (u - MathF.Floor(u)) * w, y = (v - MathF.Floor(v)) * h;
        if (filter == TextureFilter.Point) { var p = At(Math.Min((int)x, w - 1), Math.Min((int)y, h - 1)); return Light(p); }
        x -= 0.5f; y -= 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        int x1 = x0 + 1 >= w ? 0 : x0 + 1, y1 = y0 + 1 >= h ? 0 : y0 + 1;
        if (x0 < 0) x0 = w - 1;
        if (y0 < 0) y0 = h - 1;
        return Light(Vector3.Lerp(Vector3.Lerp(At(x0, y0), At(x1, y0), fx), Vector3.Lerp(At(x0, y1), At(x1, y1), fx), fy));
    }

    private Vector3 At(int x, int y)
    {
        int i = (y * pixels.Width + x) * 4;
        return new Vector3(pixels.Rgba[i], pixels.Rgba[i + 1], pixels.Rgba[i + 2]);
    }

    private static Vector3 Light(Vector3 bytes) => new(Linear[(int)(bytes.X + 0.5f)], Linear[(int)(bytes.Y + 0.5f)], Linear[(int)(bytes.Z + 0.5f)]);
}
