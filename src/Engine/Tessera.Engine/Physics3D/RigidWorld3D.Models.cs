using System.Numerics;
using Jitter2.Collision;
using Jitter2.Collision.Shapes;
using Jitter2.LinearMath;

namespace Tessera.Physics3D;

/// <summary>Models that collide by their real surface.</summary>
public sealed partial class RigidWorld3D
{
    private readonly Sides _sides = new();

    /// <summary>
    /// One shape for each triangle, scaled like the object. A piece with open edges, such as a single wall or a hill without an
    /// underside, gets a second one that looks the other way, so that it holds from both sides.
    /// </summary>
    private RigidBodyShape[] TrianglesOf(Looks looks)
    {
        var surface = looks.Surface!;
        // The middle of the box around the model is known, so this is where the collider's own offset puts the points.
        var offset = looks.Center - surface.Bounds.Center * looks.Scale;
        var points = Array.ConvertAll(surface.Points, p => Vec(p * looks.Scale + offset));
        var (closed, open) = Pieces(surface);
        if (looks.Scale.X * looks.Scale.Y * looks.Scale.Z < 0) (closed, open) = (Turned(closed), Turned(open));
        var shapes = new List<RigidBodyShape>((closed.Length + open.Length * 2) / 3);
        void Add(int[] corners, bool oneSide)
        {
            if (corners.Length == 0) return;
            var mesh = new TriangleMesh(points, corners, ignoreDegenerated: true);
            shapes.AddRange(TriangleShape.CreateAllShapes(mesh));
            if (oneSide) _sides.Open.Add(mesh, true);
        }
        try
        {
            Add(closed, oneSide: false);
            Add(open, oneSide: true);
            Add(Turned(open), oneSide: true);
        }
        catch (ArgumentException) { return []; } // broken numbers in the file: the box around it is used
        return shapes.ToArray();
    }

    /// <summary>
    /// The triangles of the pieces that are closed all around, such as a box, and of those that are not. Models have several points at
    /// one place where the color or the light changes; here they are one.
    /// </summary>
    private static (int[] Closed, int[] Open) Pieces(ModelSurface surface)
    {
        var points = surface.Points;
        var known = new Dictionary<Vector3, int>(points.Length);
        var same = new int[points.Length];
        for (int i = 0; i < points.Length; i++) same[i] = known.TryGetValue(points[i], out int first) ? first : known[points[i]] = i;
        var corners = Array.ConvertAll(surface.Corners, c => same[c]);

        var piece = new int[points.Length];
        for (int i = 0; i < piece.Length; i++) piece[i] = i;
        int PieceOf(int point)
        {
            while (piece[point] != point) point = piece[point] = piece[piece[point]];
            return point;
        }
        // In a closed piece, every edge is used as often in one direction as in the other.
        var edges = new Dictionary<(int, int), int>(corners.Length);
        for (int i = 0; i + 2 < corners.Length; i += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = corners[i + k], b = corners[i + (k + 1) % 3];
                if (a == b) continue;
                piece[PieceOf(a)] = PieceOf(b);
                System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(edges, a < b ? (a, b) : (b, a), out _) += a < b ? 1 : -1;
            }
        var isOpen = new HashSet<int>();
        foreach (var (edge, count) in edges) if (count != 0) isOpen.Add(PieceOf(edge.Item1));
        if (isOpen.Count == 0) return (corners, []);
        List<int> closed = [], open = [];
        for (int i = 0; i + 2 < corners.Length; i += 3) (isOpen.Contains(PieceOf(corners[i])) ? open : closed).AddRange([corners[i], corners[i + 1], corners[i + 2]]);
        return (closed.ToArray(), open.ToArray());
    }

    private static int[] Turned(int[] corners)
    {
        var turned = (int[])corners.Clone();
        for (int i = 0; i + 2 < turned.Length; i += 3) (turned[i + 1], turned[i + 2]) = (turned[i + 2], turned[i + 1]);
        return turned;
    }

    /// <summary>
    /// Lets things slide over the edges between two triangles without getting caught there, and decides which side of an open surface holds.
    /// </summary>
    private sealed class Sides : INarrowPhaseFilter
    {
        private readonly TriangleEdgeCollisionFilter _edges = new();
        /// <summary>The meshes that come in pairs, one for each side.</summary>
        public System.Runtime.CompilerServices.ConditionalWeakTable<TriangleMesh, object> Open { get; } = new();

        public bool Filter(RigidBodyShape a, RigidBodyShape b, ref JVector pointA, ref JVector pointB, ref JVector normal, ref float depth)
        {
            if (a is not TriangleShape && b is not TriangleShape) return true;
            if (a is TriangleShape x && Behind(x, b) || b is TriangleShape y && Behind(y, a)) return false;
            return _edges.Filter(a, b, ref pointA, ref pointB, ref normal, ref depth);
        }

        /// <summary>
        /// True for something on the other side of an open surface: the triangle that looks the other way holds it there. It is also there
        /// when it is behind the next triangle around an inner edge, like someone on a floor who touches the inside of the floor's rim.
        /// </summary>
        private bool Behind(TriangleShape triangle, RigidBodyShape other)
        {
            var mesh = triangle.Mesh;
            if (!Open.TryGetValue(mesh, out _)) return false;
            triangle.GetWorldVertices(out var p, out var q, out var r);
            var box = other.WorldBoundingBox;
            var middle = (box.Min + box.Max) * 0.5f;
            if (JVector.Dot(middle - p, (q - p) % (r - p)) < 0) return true;
            ref readonly var t = ref mesh.Indices[triangle.Index];
            if (triangle.RigidBody is not { } body) return false;
            var place = JVector.ConjugatedTransform(middle - body.Position, body.Orientation);
            return BehindNext(mesh, t, t.NeighborA, place) || BehindNext(mesh, t, t.NeighborB, place) || BehindNext(mesh, t, t.NeighborC, place);
        }

        private static bool BehindNext(TriangleMesh mesh, in TriangleMesh.Triangle t, int next, in JVector place)
        {
            if (next < 0) return false;
            ref readonly var n = ref mesh.Indices[next];
            int far = n.IndexA != t.IndexA && n.IndexA != t.IndexB && n.IndexA != t.IndexC ? n.IndexA : n.IndexB != t.IndexA && n.IndexB != t.IndexB && n.IndexB != t.IndexC ? n.IndexB : n.IndexC;
            var corner = mesh.Vertices[n.IndexA];
            // An inner edge: the next triangle comes toward the side where this one looks. A nearly flat one doesn't count.
            return JVector.Dot(mesh.Vertices[far] - mesh.Vertices[t.IndexA], t.Normal) > 0 && JVector.Dot(n.Normal, t.Normal) < 0.7f && JVector.Dot(place - corner, n.Normal) < 0;
        }
    }
}
