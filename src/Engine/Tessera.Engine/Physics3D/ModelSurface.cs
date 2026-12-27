using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Rendering3D;

namespace Tessera.Physics3D;

/// <summary>
/// The triangles that a <see cref="ModelCollider3D"/> collides with: those of the model or shape that the object draws, without its hidden
/// parts and turned like it. They are in the object's own space, before its scale.
/// </summary>
public sealed class ModelSurface
{
    /// <summary>Models with more triangles than this collide as the box around them.</summary>
    public const int MaxTriangles = 200_000;

    private ModelSurface(Vector3[] points, int[] corners, BoundingBox bounds, bool tooBig) => (Points, Corners, Bounds, TooBig) = (points, corners, bounds, tooBig);

    public Vector3[] Points { get; }
    /// <summary>Three places in <see cref="Points"/> for each triangle, counter-clockwise when seen from outside.</summary>
    public int[] Corners { get; }
    public BoundingBox Bounds { get; }
    /// <summary>True when the model has too many triangles. <see cref="Corners"/> is empty then.</summary>
    public bool TooBig { get; }
    public int TriangleCount => Corners.Length / 3;

    internal static ModelSurface From(Mesh mesh, MeshRenderer renderer)
    {
        var shown = mesh.SubMeshes.Where(s => !renderer.IsPartHidden(s.Part)).ToList();
        var turn = renderer.TurnMatrix;
        var points = turn.IsIdentity ? mesh.Positions : Array.ConvertAll(mesh.Positions, p => Vector3.Transform(p, turn));
        var corners = new int[shown.Sum(s => s.Count / 3 * 3)];
        int at = 0;
        var bounds = BoundingBox.Empty;
        foreach (var part in shown)
            for (int i = part.Start; i < part.Start + part.Count / 3 * 3; i++)
            {
                corners[at++] = mesh.Indices[i];
                bounds = bounds.Include(points[mesh.Indices[i]]);
            }
        bool tooBig = corners.Length / 3 > MaxTriangles;
        return new ModelSurface(points, tooBig ? [] : corners, bounds, tooBig);
    }

    /// <summary>What an object collides with, or null when it draws nothing (yet).</summary>
    public static ModelSurface? Of(GameObject o)
    {
        foreach (var c in o.Components) if (c is MeshRenderer r) return r.Surface;
        return null;
    }
}
