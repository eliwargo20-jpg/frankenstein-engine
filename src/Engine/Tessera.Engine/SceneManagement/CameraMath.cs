using System.Numerics;
using Tessera.EntityComponentSystem;

namespace Tessera.SceneManagement;

/// <summary>Camera math shared by the runtime renderer and the editor viewport (no graphics API dependency).</summary>
public static class CameraMath
{
    /// <summary>Finds the camera the game renders through: the first active primary camera, else the first active camera.</summary>
    public static Camera? FindMainCamera(Scene scene)
    {
        Camera? fallback = null;
        foreach (var o in scene.Objects)
        {
            if (!scene.IsActiveInHierarchy(o)) continue;
            var cam = o.GetComponent<Camera>();
            if (cam is null) continue;
            if (cam.Primary) return cam;
            fallback ??= cam;
        }
        return fallback;
    }

    /// <summary>View matrix: inverse of the camera's world matrix, ignoring scale.</summary>
    public static Matrix4x4 View(Scene scene, GameObject cameraObject)
    {
        var world = scene.GetWorldMatrix(cameraObject);
        Matrix4x4.Decompose(world, out _, out var rot, out var pos);
        if (cameraObject.GetComponent<Camera>() is { } camera) pos += new Vector3(camera.ShakeOffset, 0);
        var noScale = Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(pos);
        return Matrix4x4.Invert(noScale, out var inv) ? inv : Matrix4x4.Identity;
    }

    /// <summary>Projection matrix for the given aspect ratio (width / height).</summary>
    public static Matrix4x4 Projection(Camera camera, float aspect)
    {
        aspect = aspect <= 0 || !float.IsFinite(aspect) ? 1 : aspect;
        if (camera.Projection == CameraProjection.Perspective)
        {
            var fov = Math.Clamp(camera.FieldOfView, 1f, 179f) * MathF.PI / 180f;
            var near = MathF.Max(camera.NearClip, 0.0001f);
            var far = MathF.Max(camera.FarClip, near + 0.001f);
            return Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, near, far);
        }
        var h = MathF.Max(camera.OrthographicSize, 0.01f);
        var w = h * aspect;
        return Matrix4x4.CreateOrthographicOffCenter(-w, w, -h, h, -1000f, 1000f);
    }

    /// <summary>World-space corners (bottom-left, bottom-right, top-right, top-left) of a sprite.</summary>
    public static void SpriteCorners(Matrix4x4 world, Vector2 size, Vector2 pivot, Span<Vector2> corners)
    {
        var x0 = -pivot.X * size.X; var y0 = -pivot.Y * size.Y;
        var x1 = x0 + size.X; var y1 = y0 + size.Y;
        corners[0] = Transform(new Vector2(x0, y0), world);
        corners[1] = Transform(new Vector2(x1, y0), world);
        corners[2] = Transform(new Vector2(x1, y1), world);
        corners[3] = Transform(new Vector2(x0, y1), world);
    }

    private static Vector2 Transform(Vector2 p, Matrix4x4 m) => new(p.X * m.M11 + p.Y * m.M21 + m.M41, p.X * m.M12 + p.Y * m.M22 + m.M42);

}
