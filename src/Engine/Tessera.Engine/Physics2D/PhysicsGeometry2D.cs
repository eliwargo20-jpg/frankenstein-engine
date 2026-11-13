using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Physics2D;

/// <summary>
/// World-space shape math shared by <see cref="PhysicsWorld2D"/>, <see cref="PhysicsDebugDraw"/> and
/// <see cref="Physics2DValidation"/>, so the simulation, the debug overlay and validation agree on collider geometry.
/// </summary>
/// <remarks>
/// Rotation is ignored: a box is always an axis-aligned rectangle and a circle's radius is scaled by the larger absolute
/// world scale. The world scale is taken from the lengths of the world matrix's x/y rows; its sign comes from the matrix
/// diagonal, so a mirrored object (negative scale) also mirrors collider offsets.
/// </remarks>
public static class PhysicsGeometry2D
{
    /// <summary>Gets an object's world position (x/y translation) and signed world scale (x/y).</summary>
    public static void GetFrame(Scene scene, GameObject obj, out Vector2 position, out Vector2 scale)
    {
        var m = scene.GetWorldMatrix(obj);
        position = new Vector2(m.M41, m.M42);
        float sx = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        float sy = MathF.Sqrt(m.M21 * m.M21 + m.M22 * m.M22);
        if (m.M11 < 0) sx = -sx;
        if (m.M22 < 0) sy = -sy;
        scale = new Vector2(sx, sy);
    }

    /// <summary>
    /// Computes a collider's world-space shape relative to its object's world position.
    /// Box: half extents = size * |scale| / 2. Circle: radius * max(|scale.x|, |scale.y|). Offset = offset * scale.
    /// </summary>
    /// <returns>False when the shape is degenerate or not finite (zero/negative size, zero scale, NaN).</returns>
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
