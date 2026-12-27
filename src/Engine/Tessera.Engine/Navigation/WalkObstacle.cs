using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.SceneManagement;

namespace Tessera.Navigation;

/// <summary>How big a walker is, and what it can climb. In 2D only the radius counts.</summary>
/// <param name="Radius">Half of its width.</param>
/// <param name="Height">From its feet to its head.</param>
/// <param name="Step">The highest step it walks up.</param>
/// <param name="MaxSlope">The steepest slope it walks on, in degrees.</param>
public readonly record struct WalkerSize(float Radius, float Height, float Step, float MaxSlope);

/// <summary>One solid collider of the scene as the walkable map sees it: floors to walk on in 3D, and things in the way.</summary>
public sealed class WalkObstacle
{
    private enum Kind { Box, Round, Pill, Pieces, Model, Triangle }

    private Kind _kind;
    private Vector3 _center, _x, _y, _z, _half;
    private Vector2[][] _pieces = [];
    private ModelParts? _parts;
    private float _tan; // of a triangle: how steep it is

    public required GameObject Object { get; init; }
    /// <summary>The upright box around it, in the world.</summary>
    public Vector3 Min { get; private set; }
    /// <inheritdoc cref="Min"/>
    public Vector3 Max { get; private set; }

    // ------------------------------------------------------------------------------------------------- finding them

    /// <summary>
    /// The solid things of a scene that stand still or are moved by blocks: floors, walls, doors and lifts. Things that gravity and hits
    /// move count while they lie still, if they can tip over (crates). Characters never count, because they walk away again.
    /// </summary>
    /// <param name="scene">The scene to look at.</param>
    /// <param name="turned">False for projects with the older 3D physics, where boxes stay upright.</param>
    public static List<WalkObstacle> Collect(Scene scene, bool turned)
    {
        var found = new List<WalkObstacle>();
        var tiles = new List<StaticCollider2D>();
        bool flat = scene.Dimension != SceneDimension.ThreeD;
        foreach (var o in scene.Objects)
        {
            if (!o.Active || !IsSolid(o, flat) || !scene.IsActiveInHierarchy(o) || IsPartOfCharacter(scene, o)) continue;
            foreach (var c in o.Components)
            {
                if (!flat) { if (c is Collider3D { IsTrigger: false } solid) found.Add(From(scene, o, solid, turned)); }
                else if (c is Collider2D { IsTrigger: false } shape) { if (From(scene, o, shape) is { } known) found.Add(known); }
                else if (c is IStaticColliderProvider2D provider)
                {
                    tiles.Clear();
                    provider.GetStaticColliders(scene, tiles);
                    foreach (var t in tiles) if (!t.IsTrigger) found.Add(new WalkObstacle { Object = o }.Box(new(t.Center, 0), new(t.Size / 2, 0), Quaternion.Identity));
                }
            }
        }
        return found;
    }

    private static bool IsSolid(GameObject o, bool flat)
    {
        bool any = false;
        foreach (var c in o.Components)
            switch (c)
            {
                case PathWalker or CharacterController3D or Gameplay.TopDownController2D or Gameplay.PlatformerController2D: return false;
                case Rigidbody3D { BodyType: BodyType3D.Dynamic } body when !flat && !(body.CanRotate && body.Velocity.Length() < 0.2f): return false;
                case Rigidbody2D { BodyType: BodyType2D.Dynamic } body when flat && !(body.CanRotate && body.Velocity.Length() < 0.2f): return false;
                case Collider3D or Collider2D or IStaticColliderProvider2D: any = true; break;
            }
        return any;
    }

    private static bool IsPartOfCharacter(Scene scene, GameObject o)
    {
        int guard = scene.Objects.Count;
        for (var p = scene.Find(o.ParentId); p is not null && guard-- > 0; p = scene.Find(p.ParentId)) if (p.GetComponent<PathWalker>() is not null) return true;
        return o.ParentId is not null && scene.CarrierOf(o) is not null;
    }

    private static WalkObstacle From(Scene scene, GameObject o, Collider3D collider, bool turned)
    {
        Matrix4x4.Decompose(scene.GetWorldMatrix(o), out var scale, out var turn, out var at);
        scale = Vector3.Abs(scale);
        if (!turned) turn = Quaternion.Identity;
        var center = at + Vector3.Transform(collider.Center * scale, turn);
        var made = new WalkObstacle { Object = o };
        switch (collider)
        {
            case ModelCollider3D:
                var surface = ModelSurface.Of(o);
                var around = surface is { Bounds.IsEmpty: false } ? surface.Bounds : new Rendering3D.BoundingBox(new(-0.5f), new(0.5f));
                Matrix4x4.Decompose(scene.GetWorldMatrix(o), out var signed, out _, out _);
                made.Box(center + Vector3.Transform(around.Center * signed, turn), Vector3.Abs(around.Size * scale) / 2, turn);
                if (!turned || surface is not { TriangleCount: > 0 } || o.GetComponent<Rigidbody3D>() is { BodyType: BodyType3D.Dynamic }) return made;
                made._kind = Kind.Model;
                made._parts = new ModelParts(surface, Matrix4x4.CreateTranslation(collider.Center * scale / Nonzero(signed)) * scene.GetWorldMatrix(o));
                return made;
            case BoxCollider3D b: return made.Box(center, Vector3.Abs(b.Size * scale) / 2, turn);
            case CapsuleCollider3D p:
                float side = p.Radius * MathF.Max(scale.X, scale.Z);
                var half = new Vector3(side, MathF.Max(p.Height * scale.Y / 2, side), side);
                made.Box(center, half, turn);
                if (MathF.Abs(made._y.Y) > 0.999f) made._kind = Kind.Round;
                return made;
            default:
                made.Box(center, new Vector3((collider as SphereCollider3D)?.Radius ?? 0.5f) * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)), Quaternion.Identity);
                made._kind = Kind.Round;
                return made;
        }
    }

    private static WalkObstacle? From(Scene scene, GameObject o, Collider2D collider)
    {
        PhysicsGeometry2D.GetFrame(scene, o, out var at, out var scale, out float angle);
        if (!PhysicsGeometry2D.TryGetShape(collider, scale, out ColliderShape2D shape, out _)) return null;
        var made = new WalkObstacle { Object = o };
        made.Box(new(at + PhysicsGeometry2D.Rotate(shape.Offset, angle), 0), new(shape.Half, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle));
        made._kind = shape.Kind switch { ColliderKind2D.Circle => Kind.Round, ColliderKind2D.Capsule => Kind.Pill, ColliderKind2D.Polygon => Kind.Pieces, _ => Kind.Box };
        if (shape.Pieces is { } p) made._pieces = p.Pieces;
        return made;
    }

    private WalkObstacle Box(Vector3 center, Vector3 half, Quaternion turn)
    {
        (_center, _half) = (center, half);
        (_x, _y, _z) = (Vector3.Transform(Vector3.UnitX, turn), Vector3.Transform(Vector3.UnitY, turn), Vector3.Transform(Vector3.UnitZ, turn));
        var reach = Vector3.Abs(_x) * half.X + Vector3.Abs(_y) * half.Y + Vector3.Abs(_z) * half.Z;
        (Min, Max) = (center - reach, center + reach);
        return this;
    }

    /// <summary>True when it is where it was, apart from the tiny movements of things that lie still.</summary>
    public bool Same(WalkObstacle other)
    {
        static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-4f;
        return Object == other.Object && _kind == other._kind && _parts?.Surface == other._parts?.Surface && Near(_center, other._center) && Near(_half, other._half) && Near(_x, other._x) && Near(_y, other._y)
            && (_pieces == other._pieces || _pieces.Length == other._pieces.Length && _pieces.Zip(other._pieces).All(p => p.First.AsSpan().SequenceEqual(p.Second)));
    }

    // ------------------------------------------------------------------------------------------------- 3D

    private static Vector3 Nonzero(Vector3 v) => new(v.X == 0 ? 1 : v.X, v.Y == 0 ? 1 : v.Y, v.Z == 0 ? 1 : v.Z);

    /// <summary>The parts of it that are near a piece of the ground: the triangles of a model, or the thing itself.</summary>
    internal IEnumerable<WalkObstacle> Near(Vector2 min, Vector2 max)
    {
        if (Max.X < min.X || Max.Z < min.Y || Min.X > max.X || Min.Z > max.Y) return [];
        return _parts is null ? [this] : _parts.Near(Object, min, max);
    }

    internal static WalkObstacle Triangle(GameObject o, Vector3 a, Vector3 b, Vector3 c)
    {
        var normal = Vector3.Cross(b - a, c - a);
        float up = MathF.Abs(normal.Y) / MathF.Max(normal.Length(), 1e-12f);
        return new WalkObstacle
        {
            Object = o, _kind = Kind.Triangle, _x = a, _y = b, _z = c, _tan = up > 1e-3f ? MathF.Sqrt(MathF.Max(0, 1 - up * up)) / up : float.PositiveInfinity,
            Min = Vector3.Min(a, Vector3.Min(b, c)), Max = Vector3.Max(a, Vector3.Max(b, c)),
        };
    }

    /// <summary>The height of a triangle over a place, seen from straight above.</summary>
    private bool HeightOf(float x, float z, out float height)
    {
        height = 0;
        if (float.IsPositiveInfinity(_tan) || x < Min.X - 1e-3f || x > Max.X + 1e-3f || z < Min.Z - 1e-3f || z > Max.Z + 1e-3f) return false;
        float whole = (_y.X - _x.X) * (_z.Z - _x.Z) - (_z.X - _x.X) * (_y.Z - _x.Z);
        if (MathF.Abs(whole) < 1e-12f) return false;
        float b = ((x - _x.X) * (_z.Z - _x.Z) - (_z.X - _x.X) * (z - _x.Z)) / whole, c = ((_y.X - _x.X) * (z - _x.Z) - (x - _x.X) * (_y.Z - _x.Z)) / whole;
        const float Edge = -1e-4f; // no gap between two triangles
        if (b < Edge || c < Edge || b + c > 1 - Edge) return false;
        height = _x.Y + b * (_y.Y - _x.Y) + c * (_z.Y - _x.Y);
        return true;
    }

    /// <summary>The lowest and highest point of a triangle within a distance from a place, seen from above.</summary>
    private bool Reach(float x, float z, float radius, out float low, out float high)
    {
        (low, high) = (float.MaxValue, float.MinValue);
        if (x + radius < Min.X || x - radius > Max.X || z + radius < Min.Z || z - radius > Max.Z) return false;
        // What is left of the triangle inside a figure with eight sides around the place.
        Span<Vector3> now = stackalloc Vector3[12], next = stackalloc Vector3[12];
        (now[0], now[1], now[2]) = (_x, _y, _z);
        int count = 3;
        for (int side = 0; side < 8 && count > 0; side++)
        {
            float ox = side switch { 0 => 1, 1 => -1, 2 or 3 => 0, 4 or 5 => 0.70710678f, _ => -0.70710678f }, oz = side switch { 0 or 1 => 0, 2 => 1, 3 => -1, 4 or 6 => 0.70710678f, _ => -0.70710678f };
            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                Vector3 a = now[i], b = now[(i + 1) % count];
                float da = (a.X - x) * ox + (a.Z - z) * oz - radius, db = (b.X - x) * ox + (b.Z - z) * oz - radius;
                if (da <= 0) next[kept++] = a;
                if (da < 0 != db < 0 && da != db) next[kept++] = Vector3.Lerp(a, b, da / (da - db));
            }
            var swap = now; now = next; next = swap;
            count = kept;
        }
        for (int i = 0; i < count; i++) (low, high) = (MathF.Min(low, now[i].Y), MathF.Max(high, now[i].Y));
        return count > 0;
    }

    /// <summary>
    /// Where a line straight up at x, z goes through it. <paramref name="tan"/> is the slope of its upper side there; infinite when nobody
    /// can stand on it.
    /// </summary>
    internal bool Pierce(float x, float z, out float low, out float high, out float tan)
    {
        (low, high, tan) = (float.MinValue, float.MaxValue, float.PositiveInfinity);
        if (_kind == Kind.Triangle)
        {
            if (!HeightOf(x, z, out low)) return false;
            (high, tan) = (low, _tan);
            return true;
        }
        var d = new Vector3(x, 0, z) - _center;
        if (_kind == Kind.Round)
        {
            (low, high) = (Min.Y, Max.Y);
            return d.X * d.X + d.Z * d.Z <= _half.X * _half.X;
        }
        float up = 0;
        return Cut(d, _x, _half.X, ref low, ref high, ref up) && Cut(d, _y, _half.Y, ref low, ref high, ref up) && Cut(d, _z, _half.Z, ref low, ref high, ref up)
            && high >= low && Slope(up, out tan);

        static bool Slope(float up, out float tan) { tan = up > 1e-3f ? MathF.Sqrt(MathF.Max(0, 1 - up * up)) / up : float.PositiveInfinity; return true; }
    }

    /// <summary>
    /// The heights at x, z where a body with this radius would touch it. A slope that can be walked on is not made higher by the radius,
    /// so that a ramp is not in its own way.
    /// </summary>
    internal bool Blocks(float x, float z, float radius, float flattest, out float low, out float high)
    {
        (low, high) = (float.MinValue, float.MaxValue);
        if (_kind == Kind.Triangle)
        {
            if (!Reach(x, z, radius, out low, out high)) return false;
            // A slope that can be walked on rises within the radius, but it is not in the way.
            if (1 / MathF.Sqrt(1 + _tan * _tan) >= flattest) high -= radius * _tan;
            return true;
        }
        var d = new Vector3(x, 0, z) - _center;
        if (_kind == Kind.Round)
        {
            (low, high) = (Min.Y, Max.Y);
            float reach = _half.X + radius;
            return d.X * d.X + d.Z * d.Z < reach * reach;
        }
        float Wider(Vector3 axis, float half) => MathF.Abs(axis.Y) >= flattest ? half : half + radius * MathF.Sqrt(axis.X * axis.X + axis.Z * axis.Z);
        float up = 0;
        if (!Cut(d, _x, Wider(_x, _half.X), ref low, ref high, ref up) || !Cut(d, _y, Wider(_y, _half.Y), ref low, ref high, ref up) || !Cut(d, _z, Wider(_z, _half.Z), ref low, ref high, ref up)) return false;
        (low, high) = (MathF.Max(low, Min.Y), MathF.Min(high, Max.Y));
        return high > low;
    }

    /// <summary>Cuts the upright line down to the part between two sides of the box.</summary>
    private static bool Cut(Vector3 d, Vector3 axis, float half, ref float low, ref float high, ref float up)
    {
        float at = Vector3.Dot(d, axis), rise = axis.Y;
        if (MathF.Abs(rise) < 1e-4f) return MathF.Abs(at) <= half;
        float a = (-half - at) / rise, b = (half - at) / rise;
        if (a > b) (a, b) = (b, a);
        low = MathF.Max(low, a);
        if (b < high) (high, up) = (b, MathF.Abs(rise));
        return low <= high;
    }

    // ------------------------------------------------------------------------------------------------- 2D

    /// <summary>True when a body with this radius at a place would touch it.</summary>
    internal bool Blocks(Vector2 at, float radius)
    {
        var d = at - new Vector2(_center.X, _center.Y);
        float x = d.X * _x.X + d.Y * _x.Y, y = d.X * _y.X + d.Y * _y.Y;
        switch (_kind)
        {
            case Kind.Round: return d.Length() < _half.X + radius;
            case Kind.Pill:
                float round = MathF.Min(_half.X, _half.Y);
                return Vector2.Distance(new(x, y), new(Math.Clamp(x, round - _half.X, _half.X - round), Math.Clamp(y, round - _half.Y, _half.Y - round))) < round + radius;
            case Kind.Pieces: return _pieces.Any(p => Distance(p, new(x, y)) < radius);
            default: return MathF.Abs(x) < _half.X + radius && MathF.Abs(y) < _half.Y + radius;
        }
    }

    private static float Distance(Vector2[] piece, Vector2 p)
    {
        bool inside = true;
        float nearest = float.MaxValue;
        for (int i = 0; i < piece.Length; i++)
        {
            Vector2 a = piece[i], side = piece[(i + 1) % piece.Length] - a, to = p - a;
            if (side.X * to.Y - side.Y * to.X < 0) inside = false; // the corners go round counter-clockwise
            nearest = MathF.Min(nearest, (to - side * Math.Clamp(Vector2.Dot(to, side) / MathF.Max(side.LengthSquared(), 1e-12f), 0, 1)).Length());
        }
        return inside ? 0 : nearest;
    }
}
