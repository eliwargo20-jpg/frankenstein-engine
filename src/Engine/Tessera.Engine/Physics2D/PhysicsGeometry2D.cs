using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Physics2D;

/// <summary>
/// World-space shape math shared by <see cref="PhysicsWorld2D"/>, <see cref="PhysicsDebugDraw"/> and
/// <see cref="Physics2DValidation"/>, so the simulation, the debug overlay and validation agree on collider geometry.
/// </summary>
/// <remarks>
/// A box is a rectangle turned by its object's world rotation; a circle's radius is scaled by the larger absolute world
/// scale. The world scale is taken from the lengths of the world matrix's x/y rows; a mirrored object (negative
/// determinant) gets a negative x scale, so it also mirrors collider offsets.
/// </remarks>
public static class PhysicsGeometry2D
{
    /// <summary>Gets an object's world position (x/y translation) and signed world scale (x/y).</summary>
    public static void GetFrame(Scene scene, GameObject obj, out Vector2 position, out Vector2 scale) =>
        GetFrame(scene, obj, out position, out scale, out _);

    /// <summary>Gets an object's world position, signed world scale and world rotation (radians, counter-clockwise).</summary>
    public static void GetFrame(Scene scene, GameObject obj, out Vector2 position, out Vector2 scale, out float angle) =>
        Decompose(scene.GetWorldMatrix(obj), out position, out scale, out angle);

    /// <summary>Splits a 2D world matrix into position, signed scale and rotation (radians).</summary>
    public static void Decompose(in Matrix4x4 m, out Vector2 position, out Vector2 scale, out float angle)
    {
        position = new Vector2(m.M41, m.M42);
        float sx = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        float sy = MathF.Sqrt(m.M21 * m.M21 + m.M22 * m.M22);
        if (m.M11 * m.M22 - m.M12 * m.M21 < 0) sx = -sx;
        scale = new Vector2(sx, sy);
        angle = sx != 0 ? MathF.Atan2(m.M12 / sx, m.M11 / sx) : sy != 0 ? MathF.Atan2(-m.M21 / sy, m.M22 / sy) : 0f;
        if (!float.IsFinite(angle)) angle = 0;
    }

    /// <summary>Turns <paramref name="v"/> counter-clockwise by the angle whose cosine and sine are given.</summary>
    public static Vector2 Rotate(Vector2 v, float cos, float sin) => new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);

    /// <summary>Turns <paramref name="v"/> counter-clockwise by <paramref name="angle"/> radians.</summary>
    public static Vector2 Rotate(Vector2 v, float angle) => angle == 0 ? v : Rotate(v, MathF.Cos(angle), MathF.Sin(angle));

    /// <summary>The angle brought into (-π, π].</summary>
    public static float WrapAngle(float a)
    {
        if (!float.IsFinite(a)) return 0;
        a %= MathF.Tau;
        if (a <= -MathF.PI) a += MathF.Tau;
        else if (a > MathF.PI) a -= MathF.Tau;
        return a;
    }

    /// <summary>
    /// A box turned by a whole number of quarter turns is still axis-aligned: then <paramref name="rotated"/> is false and
    /// <paramref name="half"/> has its sides swapped where needed. Otherwise the box keeps its sides and the cosine and
    /// sine of its angle are returned.
    /// </summary>
    public static void Orient(Vector2 localHalf, float angle, out Vector2 half, out float cos, out float sin, out bool rotated)
    {
        float a = WrapAngle(angle);
        float quarters = a / (MathF.PI / 2);
        float k = MathF.Round(quarters);
        if (MathF.Abs(quarters - k) < 2e-5f)
        {
            half = ((int)k & 1) == 0 ? localHalf : new Vector2(localHalf.Y, localHalf.X);
            cos = 1; sin = 0; rotated = false;
            return;
        }
        half = localHalf;
        cos = MathF.Cos(a); sin = MathF.Sin(a); rotated = true;
    }

    /// <summary>Half size of the axis-aligned box around a box turned by the given cosine and sine.</summary>
    public static Vector2 BoundsHalf(Vector2 half, float cos, float sin)
    {
        float c = MathF.Abs(cos), s = MathF.Abs(sin);
        return new Vector2(c * half.X + s * half.Y, s * half.X + c * half.Y);
    }

    /// <summary>The four corners of a turned box, counter-clockwise.</summary>
    public static void Corners(Vector2 center, Vector2 half, float angle, Span<Vector2> corners)
    {
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        corners[0] = center + Rotate(new Vector2(-half.X, -half.Y), c, s);
        corners[1] = center + Rotate(new Vector2(half.X, -half.Y), c, s);
        corners[2] = center + Rotate(new Vector2(half.X, half.Y), c, s);
        corners[3] = center + Rotate(new Vector2(-half.X, half.Y), c, s);
    }

    /// <summary>
    /// Computes any collider's shape in its object's frame (before the object's rotation): box and capsule half sizes are
    /// size * |scale| / 2, a circle's radius is scaled by the larger of |scale.x| and |scale.y|, a polygon's points by the
    /// scale (and split into convex pieces). The offset is offset * scale.
    /// </summary>
    /// <returns>False when the shape can't be used; <paramref name="problem"/> then says why in plain words.</returns>
    public static bool TryGetShape(Collider2D collider, Vector2 scale, out ColliderShape2D shape, out string? problem)
    {
        shape = default;
        problem = null;
        var offset = collider.Offset * scale;
        var abs = Vector2.Abs(scale);
        if (!IsFinite(offset) || !IsFinite(scale))
        {
            problem = "its offset or the object's scale is not a finite number";
            return false;
        }
        switch (collider)
        {
            case BoxCollider2D box:
            {
                var half = new Vector2(box.Size.X * abs.X, box.Size.Y * abs.Y) * 0.5f;
                if (!(half.X > 0) || !(half.Y > 0) || !IsFinite(half)) { problem = "its size (or the object's scale) is zero, negative or not finite"; return false; }
                shape = new ColliderShape2D(ColliderKind2D.Box, offset, half, 0, null);
                return true;
            }
            case CircleCollider2D circle:
            {
                float r = circle.Radius * MathF.Max(abs.X, abs.Y);
                if (!(r > 0) || !float.IsFinite(r)) { problem = "its radius (or the object's scale) is zero, negative or not finite"; return false; }
                shape = new ColliderShape2D(ColliderKind2D.Circle, offset, new Vector2(r), r, null);
                return true;
            }
            case CapsuleCollider2D capsule:
            {
                var half = new Vector2(capsule.Size.X * abs.X, capsule.Size.Y * abs.Y) * 0.5f;
                if (!(half.X > 0) || !(half.Y > 0) || !IsFinite(half)) { problem = "its size (or the object's scale) is zero, negative or not finite"; return false; }
                shape = new ColliderShape2D(ColliderKind2D.Capsule, offset, half, MathF.Min(half.X, half.Y), null);
                return true;
            }
            case PolygonCollider2D polygon:
            {
                var pieces = PolygonPiecesFor(polygon, scale);
                if (pieces.Error is { } error) { problem = error; return false; }
                var half = Vector2.Max(Vector2.Abs(pieces.Min), Vector2.Abs(pieces.Max));
                shape = new ColliderShape2D(ColliderKind2D.Polygon, offset, half, 0, pieces);
                return true;
            }
            default:
                problem = "it is not a shape physics knows";
                return false;
        }
    }

    /// <summary>The polygon's convex pieces at <paramref name="scale"/>, reused while the points and scale stay the same.</summary>
    public static PolygonPieces2D PolygonPiecesFor(PolygonCollider2D polygon, Vector2 scale)
    {
        var points = polygon.Points;
        var cached = polygon.Pieces;
        if (cached is not null && cached.Scale == scale && cached.Source.AsSpan().SequenceEqual(points)) return cached;
        PolygonPieces2D built;
        if (points.Length > PolygonPieces2D.MaxPoints)
        {
            built = new PolygonPieces2D { Error = $"the outline has {points.Length} points; at most {PolygonPieces2D.MaxPoints} are allowed" };
        }
        else
        {
            Span<Vector2> scaled = points.Length <= 64 ? stackalloc Vector2[points.Length] : new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++) scaled[i] = points[i] * scale;
            built = PolygonPieces2D.Build(scaled);
            if (built.Error is { } e) built.Error = char.ToLowerInvariant(e[0]) + e[1..].TrimEnd('.');
        }
        built.Source = (Vector2[])points.Clone();
        built.Scale = scale;
        polygon.Pieces = built;
        return built;
    }

    /// <summary>The two centres of a capsule's round ends (relative to its centre, before turning) for half size <paramref name="half"/>.</summary>
    public static void CapsuleEnds(Vector2 half, out Vector2 end1, out Vector2 end2, out float radius)
    {
        if (half.X >= half.Y)
        {
            radius = half.Y;
            end1 = new Vector2(-(half.X - radius), 0);
        }
        else
        {
            radius = half.X;
            end1 = new Vector2(0, -(half.Y - radius));
        }
        end2 = -end1;
    }

    /// <summary>
    /// Computes a box or circle collider's shape in its object's frame (before the object's rotation).
    /// Box: half extents = size * |scale| / 2. Circle: radius * max(|scale.x|, |scale.y|). Offset = offset * scale; turn it
    /// by the object's angle (<see cref="Rotate(Vector2, float)"/>) for the world offset.
    /// </summary>
    /// <returns>False when the shape is degenerate or not finite (zero/negative size, zero scale, NaN), and for capsules
    /// and polygons: use <see cref="TryGetShape(Collider2D, Vector2, out ColliderShape2D, out string?)"/> for those.</returns>
    public static bool TryGetShape(Collider2D collider, Vector2 scale, out bool isCircle, out Vector2 offset, out Vector2 halfExtents, out float radius)
    {
        offset = collider.Offset * scale;
        var abs = Vector2.Abs(scale);
        isCircle = false;
        radius = 0;
        halfExtents = default;
        switch (collider)
        {
            case BoxCollider2D box:
                halfExtents = new Vector2(box.Size.X * abs.X, box.Size.Y * abs.Y) * 0.5f;
                if (!(halfExtents.X > 0) || !(halfExtents.Y > 0) || !float.IsFinite(halfExtents.X) || !float.IsFinite(halfExtents.Y)) return false;
                break;
            case CircleCollider2D circle:
                isCircle = true;
                radius = circle.Radius * MathF.Max(abs.X, abs.Y);
                if (!(radius > 0) || !float.IsFinite(radius)) return false;
                halfExtents = new Vector2(radius, radius);
                break;
            default:
                return false;
        }
        return float.IsFinite(offset.X) && float.IsFinite(offset.Y);
    }

    /// <summary>True when both components are finite numbers.</summary>
    public static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
}

/// <summary>What kind of shape a collider is.</summary>
public enum ColliderKind2D
{
    /// <summary>A rectangle.</summary>
    Box,
    /// <summary>A circle.</summary>
    Circle,
    /// <summary>A rectangle with fully rounded ends (a pill).</summary>
    Capsule,
    /// <summary>Any outline, as convex pieces.</summary>
    Polygon,
}

/// <summary>A collider's shape in its object's frame (before the object's rotation), with its scale applied.</summary>
/// <param name="Kind">The kind of shape.</param>
/// <param name="Offset">Centre of the shape relative to the object (scaled offset).</param>
/// <param name="Half">Half size: of the box or capsule; the radius twice for a circle; for a polygon, half the size of
/// the box around the offset that holds it.</param>
/// <param name="Radius">Circle radius, or the radius of a capsule's round ends.</param>
/// <param name="Pieces">A polygon's convex pieces (relative to <paramref name="Offset"/>).</param>
public readonly record struct ColliderShape2D(ColliderKind2D Kind, Vector2 Offset, Vector2 Half, float Radius, PolygonPieces2D? Pieces);
