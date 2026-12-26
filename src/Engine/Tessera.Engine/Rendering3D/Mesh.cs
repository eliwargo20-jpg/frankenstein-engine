using System.Numerics;
using Tessera.Core;

namespace Tessera.Rendering3D;

/// <summary>A range of a mesh's index buffer drawn with one material.</summary>
public readonly record struct SubMesh(int Start, int Count, int MaterialIndex)
{
    /// <summary>The name of the part of a glTF model that this belongs to, such as "Helmet". A <see cref="MeshRenderer"/> can hide it.</summary>
    public string? Part { get; init; }
}

/// <summary>Material information that came with a model file (used when the MeshRenderer has no material of its own).</summary>
public sealed record MeshMaterialInfo(string Name, Color BaseColor, float Metallic = 0, float Roughness = 0.6f, ModelPicture? Picture = null);

/// <summary>
/// Triangle mesh in model space: positions, normals, texture coordinates and 32-bit indices (counter-clockwise front
/// faces). Meshes are immutable after loading and shared by every renderer that uses them.
/// </summary>
public sealed class Mesh
{
    public const int MaxVertices = 4_000_000;

    public Mesh(string name, Vector3[] positions, Vector3[]? normals, Vector2[]? uvs, int[] indices, IReadOnlyList<SubMesh>? subMeshes = null,
        IReadOnlyList<MeshMaterialInfo>? materials = null, ModelRig? rig = null)
    {
        if (indices.Length % 3 != 0) throw new ArgumentException("Index count must be a multiple of 3.");
        if (positions.Length > MaxVertices) throw new ArgumentException($"Meshes are limited to {MaxVertices} vertices.");
        foreach (var i in indices)
            if ((uint)i >= (uint)positions.Length) throw new ArgumentException($"Index {i} is out of range (vertex count {positions.Length}).");
        Name = name;
        Positions = positions;
        Indices = indices;
        Normals = normals is not null && normals.Length == positions.Length ? normals : ComputeNormals(positions, indices);
        UVs = uvs is not null && uvs.Length == positions.Length ? uvs : new Vector2[positions.Length];
        SubMeshes = subMeshes is { Count: > 0 } ? subMeshes : [new SubMesh(0, indices.Length, 0)];
        Materials = materials ?? [];
        Rig = rig;
        PartNames = SubMeshes.Select(s => s.Part).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Bounds = BoundingBox.FromPoints(positions);
    }

    public string Name { get; }
    public Vector3[] Positions { get; }
    public Vector3[] Normals { get; }
    public Vector2[] UVs { get; }
    public int[] Indices { get; }
    public IReadOnlyList<SubMesh> SubMeshes { get; }
    public IReadOnlyList<MeshMaterialInfo> Materials { get; }
    public BoundingBox Bounds { get; }
    /// <summary>The skeleton and the animations, when the model has animations.</summary>
    public ModelRig? Rig { get; }
    /// <summary>The parts that can be hidden. Empty for shapes and .obj files.</summary>
    public IReadOnlyList<string> PartNames { get; }
    public int TriangleCount => Indices.Length / 3;

    /// <summary>Smooth vertex normals from area-weighted face normals.</summary>
    public static Vector3[] ComputeNormals(Vector3[] positions, int[] indices)
    {
        var n = new Vector3[positions.Length];
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            n[a] += face; n[b] += face; n[c] += face;
        }
        for (int i = 0; i < n.Length; i++)
            n[i] = n[i].LengthSquared() > 1e-20f ? Vector3.Normalize(n[i]) : Vector3.UnitY;
        return n;
    }
}

/// <summary>Axis-aligned bounding box.</summary>
public readonly record struct BoundingBox(Vector3 Min, Vector3 Max)
{
    public static readonly BoundingBox Empty = new(new Vector3(float.MaxValue), new Vector3(float.MinValue));
    public bool IsEmpty => Min.X > Max.X;
    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => IsEmpty ? Vector3.Zero : Max - Min;

    public static BoundingBox FromPoints(IEnumerable<Vector3> points)
    {
        var b = Empty;
        foreach (var p in points) b = b.Include(p);
        return b;
    }

    /// <summary>
    /// False when the box is certainly outside the picture of this view and projection. May be true for a box just outside a corner.
    /// Like OpenGL, it lets through what is a little nearer than the near plane.
    /// </summary>
    public bool CanBeSeen(in Matrix4x4 viewProjection)
    {
        int outside = 0b111111; // the sides of the picture that all corners are beyond
        for (int i = 0; i < 8 && outside != 0; i++)
        {
            var c = Vector4.Transform(new Vector3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z), viewProjection);
            outside &= (c.X < -c.W ? 1 : 0) | (c.X > c.W ? 2 : 0) | (c.Y < -c.W ? 4 : 0) | (c.Y > c.W ? 8 : 0) | (c.Z < -c.W ? 16 : 0) | (c.Z > c.W ? 32 : 0);
        }
        return outside == 0;
    }

    public BoundingBox Include(Vector3 p) => new(Vector3.Min(Min, p), Vector3.Max(Max, p));
    public BoundingBox Include(BoundingBox o) => o.IsEmpty ? this : IsEmpty ? o : new(Vector3.Min(Min, o.Min), Vector3.Max(Max, o.Max));

    /// <summary>The box enclosing this box after transforming its 8 corners.</summary>
    public BoundingBox Transform(Matrix4x4 m)
    {
        if (IsEmpty) return this;
        var r = Empty;
        for (int i = 0; i < 8; i++)
            r = r.Include(Vector3.Transform(new Vector3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z), m));
        return r;
    }
}

/// <summary>Built-in shapes for <see cref="MeshRenderer"/> (no model file needed).</summary>
public enum PrimitiveShape { Cube, Sphere, Plane, Cylinder, Capsule, Cone }

/// <summary>Generates the built-in primitive meshes (unit size, centered at the origin; the plane lies in XZ facing +Y).</summary>
public static class MeshPrimitives
{
    private static readonly Dictionary<PrimitiveShape, Mesh> Cache = new();

    public static Mesh Get(PrimitiveShape shape)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(shape, out var m)) return m;
            m = shape switch
            {
                PrimitiveShape.Sphere => Sphere(24, 16),
                PrimitiveShape.Plane => Plane(),
                PrimitiveShape.Cylinder => Cylinder(24, false),
                PrimitiveShape.Cone => Cylinder(24, true),
                PrimitiveShape.Capsule => Capsule(24, 8),
                _ => Cube(),
            };
            Cache[shape] = m;
            return m;
        }
    }

    public static Mesh Cube()
    {
        var p = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var idx = new List<int>();
        void Face(Vector3 normal, Vector3 u, Vector3 v)
        {
            int start = p.Count;
            var c = normal * 0.5f;
            p.Add(c - u * 0.5f - v * 0.5f); p.Add(c + u * 0.5f - v * 0.5f); p.Add(c + u * 0.5f + v * 0.5f); p.Add(c - u * 0.5f + v * 0.5f);
            for (int i = 0; i < 4; i++) n.Add(normal);
            uv.Add(new(0, 1)); uv.Add(new(1, 1)); uv.Add(new(1, 0)); uv.Add(new(0, 0));
            idx.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }
        Face(Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
        Face(-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY);
        Face(Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY);
        Face(-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY);
        Face(Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ);
        Face(-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ);
        return new Mesh("Cube", p.ToArray(), n.ToArray(), uv.ToArray(), idx.ToArray());
    }

    public static Mesh Plane()
    {
        Vector3[] p = [new(-0.5f, 0, 0.5f), new(0.5f, 0, 0.5f), new(0.5f, 0, -0.5f), new(-0.5f, 0, -0.5f)];
        Vector3[] n = [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY];
        Vector2[] uv = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)];
        return new Mesh("Plane", p, n, uv, [0, 1, 2, 0, 2, 3]);
    }

    public static Mesh Sphere(int segments, int rings)
    {
        var p = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var idx = new List<int>();
        for (int r = 0; r <= rings; r++)
        {
            float v = (float)r / rings, phi = v * MathF.PI;
            for (int s = 0; s <= segments; s++)
            {
                float u = (float)s / segments, theta = u * MathF.Tau;
                var dir = new Vector3(MathF.Sin(phi) * MathF.Cos(theta), MathF.Cos(phi), -MathF.Sin(phi) * MathF.Sin(theta));
                p.Add(dir * 0.5f); n.Add(dir); uv.Add(new Vector2(u, v));
            }
        }
        int row = segments + 1;
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < segments; s++)
            {
                int a = r * row + s, b = a + row;
                idx.AddRange([a, b, a + 1, a + 1, b, b + 1]);
            }
        return new Mesh("Sphere", p.ToArray(), n.ToArray(), uv.ToArray(), idx.ToArray());
    }

    /// <summary>Cylinder (or cone) of diameter 1 and height 1.</summary>
    public static Mesh Cylinder(int segments, bool cone)
    {
        var p = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var idx = new List<int>();
        float topR = cone ? 0f : 0.5f;
        float slope = cone ? 0.5f : 0f; // normal tilt for the cone side
        for (int s = 0; s <= segments; s++)
        {
            float u = (float)s / segments, a = u * MathF.Tau;
            var dir = new Vector3(MathF.Cos(a), 0, -MathF.Sin(a));
            var normal = Vector3.Normalize(dir + new Vector3(0, slope, 0));
            p.Add(dir * 0.5f + new Vector3(0, -0.5f, 0)); n.Add(normal); uv.Add(new(u, 1));
            p.Add(dir * topR + new Vector3(0, 0.5f, 0)); n.Add(normal); uv.Add(new(u, 0));
        }
        for (int s = 0; s < segments; s++)
        {
            int a = s * 2;
            idx.AddRange([a, a + 2, a + 1, a + 1, a + 2, a + 3]);
        }
        void Cap(float y, float radius, Vector3 normal, bool flip)
        {
            if (radius <= 0) return;
            int center = p.Count;
            p.Add(new Vector3(0, y, 0)); n.Add(normal); uv.Add(new(0.5f, 0.5f));
            for (int s = 0; s <= segments; s++)
            {
                float a = (float)s / segments * MathF.Tau;
                p.Add(new Vector3(MathF.Cos(a) * radius, y, -MathF.Sin(a) * radius)); n.Add(normal);
                uv.Add(new Vector2(0.5f + MathF.Cos(a) * 0.5f, 0.5f - MathF.Sin(a) * 0.5f));
            }
            for (int s = 0; s < segments; s++)
                if (flip) idx.AddRange([center, center + s + 2, center + s + 1]);
                else idx.AddRange([center, center + s + 1, center + s + 2]);
        }
        Cap(0.5f, topR, Vector3.UnitY, false);
        Cap(-0.5f, 0.5f, -Vector3.UnitY, true);
        return new Mesh(cone ? "Cone" : "Cylinder", p.ToArray(), n.ToArray(), uv.ToArray(), idx.ToArray());
    }

    /// <summary>Capsule of diameter 1 and total height 2 (like a standing character).</summary>
    public static Mesh Capsule(int segments, int capRings)
    {
        var p = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var idx = new List<int>();
        int rings = capRings * 2 + 1;
        for (int r = 0; r <= rings; r++)
        {
            // Top hemisphere rings 0..capRings, bottom capRings+1..rings.
            bool top = r <= capRings;
            float t = top ? (float)r / capRings : (float)(r - capRings - 1) / capRings;
            float phi = top ? t * MathF.PI / 2 : MathF.PI / 2 + t * MathF.PI / 2;
            float yOffset = top ? 0.5f : -0.5f;
            for (int s = 0; s <= segments; s++)
            {
                float u = (float)s / segments, theta = u * MathF.Tau;
                var dir = new Vector3(MathF.Sin(phi) * MathF.Cos(theta), MathF.Cos(phi), -MathF.Sin(phi) * MathF.Sin(theta));
                p.Add(dir * 0.5f + new Vector3(0, yOffset, 0)); n.Add(dir); uv.Add(new Vector2(u, (float)r / rings));
            }
        }
        int row = segments + 1;
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < segments; s++)
            {
                int a = r * row + s, b = a + row;
                idx.AddRange([a, b, a + 1, a + 1, b, b + 1]);
            }
        return new Mesh("Capsule", p.ToArray(), n.ToArray(), uv.ToArray(), idx.ToArray());
    }
}
