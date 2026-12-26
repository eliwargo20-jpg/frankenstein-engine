using System.Numerics;
using Tessera.EntityComponentSystem;

namespace Tessera.SceneManagement;

/// <summary>
/// Directions and places in 3D, shared by blocks and components. Rotation is what <see cref="Transform.Rotation"/> holds: degrees around
/// x (up/down), y (left/right) and z (tilt), turned in that order. Forward is -Z, right is +X, up is +Y.
/// </summary>
public static class Space3D
{
    /// <summary>A direction of the object ("forward", "right", …) in the world, with length 1.</summary>
    public static Vector3 Direction(Scene scene, GameObject o, Vector3 local)
    {
        var d = Vector3.TransformNormal(local, scene.GetWorldMatrix(o));
        return d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : local;
    }

    /// <summary>Puts an object at a place in the world, also when it is inside another object.</summary>
    public static void MoveTo(Scene scene, GameObject o, Vector3 world) => MoveBy(scene, o, world - scene.GetWorldMatrix(o).Translation);

    public static void MoveBy(Scene scene, GameObject o, Vector3 delta)
    {
        if (o.Transform is { } t && IsFinite(delta)) t.Position += ToParent(scene, o, delta);
    }

    /// <summary>The rotation that points an object's forward side along a direction in the world, or null for a direction without length.</summary>
    public static Vector3? LookRotation(Scene scene, GameObject o, Vector3 direction)
    {
        var d = ToParent(scene, o, direction);
        return d.LengthSquared() < 1e-12f || !IsFinite(d) ? null : LookRotation(d);
    }

    public static Vector3 LookRotation(Vector3 direction)
    {
        var d = Vector3.Normalize(direction);
        // Straight up or down has no left or right.
        float yaw = d.X * d.X + d.Z * d.Z < 1e-10f ? 0 : MathF.Atan2(-d.X, -d.Z);
        return new Vector3(MathF.Asin(Math.Clamp(d.Y, -1f, 1f)), yaw, 0) * (180f / MathF.PI);
    }

    /// <summary>The same rotation as <see cref="Transform.Rotation"/> in degrees.</summary>
    public static Quaternion ToQuaternion(Vector3 degrees)
    {
        const float half = MathF.PI / 360f;
        Quaternion x = new(MathF.Sin(degrees.X * half), 0, 0, MathF.Cos(degrees.X * half));
        Quaternion y = new(0, MathF.Sin(degrees.Y * half), 0, MathF.Cos(degrees.Y * half));
        Quaternion z = new(0, 0, MathF.Sin(degrees.Z * half), MathF.Cos(degrees.Z * half));
        return Quaternion.Normalize(z * y * x); // around x first
    }

    /// <summary>What <see cref="Transform.Rotation"/> has to be for a rotation.</summary>
    public static Vector3 ToDegrees(Quaternion rotation)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        float flat = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12), y = MathF.Atan2(-m.M13, flat);
        // Straight up or down, x and z turn the same way: use x only.
        var r = flat < 1e-5f ? new Vector3(MathF.Atan2(-m.M32, m.M22), y, 0) : new Vector3(MathF.Atan2(m.M23, m.M33), y, MathF.Atan2(m.M12, m.M11));
        return r * (180f / MathF.PI);
    }

    /// <summary>A direction on the ground for a stick or WASD (x = right, y = forward) as the player sees it: up on the stick walks away from the camera.</summary>
    public static Vector3 WalkDirection(Scene scene, Vector2 move)
    {
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
        Vector3 forward = -Vector3.UnitZ, right = Vector3.UnitX;
        if (CameraMath.FindMainCamera(scene)?.GameObject is { } camera)
        {
            var world = scene.GetWorldMatrix(camera);
            var f = Vector3.TransformNormal(-Vector3.UnitZ, world);
            if (f.X * f.X + f.Z * f.Z < 1e-6f) f = Vector3.TransformNormal(Vector3.UnitY, world); // looks straight down: up in the picture
            f.Y = 0;
            if (f.LengthSquared() > 1e-6f)
            {
                forward = Vector3.Normalize(f);
                right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            }
        }
        return right * move.X + forward * move.Y;
    }

    private static Vector3 ToParent(Scene scene, GameObject o, Vector3 world) =>
        scene.Find(o.ParentId) is { } parent && Matrix4x4.Invert(scene.GetWorldMatrix(parent), out var inverse) ? Vector3.TransformNormal(world, inverse) : world;

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
