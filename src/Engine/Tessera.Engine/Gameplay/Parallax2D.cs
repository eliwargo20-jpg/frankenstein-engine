using System.Numerics;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Gameplay;

/// <summary>
/// Parallax scrolling for background/foreground layers: the layer moves with a fraction of the camera's movement.
/// <c>position = origin + (camera - cameraStart) * (1 - scrollFactor)</c>, optionally wrapped horizontally by multiples of
/// <see cref="RepeatWidth"/> so a repeating layer never runs out.
/// </summary>
/// <remarks>
/// <para><b>Ordering with <see cref="CameraFollow2D"/>:</b> both run in OnLateUpdate, and the runtime calls components in
/// object/component order, so a layer listed before the camera would otherwise read last frame's camera position and
/// jitter. Parallax2D therefore calls <see cref="CameraFollow2D.EnsureUpdated"/> on its camera before reading the camera
/// position; the follow runs once per frame, so the result is identical in any order. Likewise
/// <see cref="CameraFollow2D.EnsureStarted"/> is called in OnStart, so <c>cameraStart</c> is always the camera's authored
/// position (before its first snap to the target).</para>
/// <para>The layer's authored position is where it appears while the camera is at its authored position, i.e. what the
/// editor shows inside the camera frame.</para>
/// </remarks>
[ComponentInfo("Parallax2D", Category = "Gameplay",
    Description = "Moves a background layer with a fraction of the camera's movement. scrollFactor 1 = normal world object, 0 = fixed to the camera, 0.5 = half speed. repeatWidth > 0 wraps the layer horizontally for endless backgrounds. Do not parent the layer under the camera.")]
public sealed class Parallax2D : Component
{
    private bool _warnedNoCamera, _warnedUnderCamera;
    private bool _started;
    private GameObject? _camera;

    [Property("Fraction of camera movement the layer ignores per axis: 1 = normal world object, 0 = fixed to the camera, 0.5 = half speed (far away). Values > 1 move faster than the world (foreground).")]
    public Vector2 ScrollFactor { get; set; } = new(0.5f, 0.5f);

    [Property("Camera object to follow. Empty = the main camera.")]
    public EntityRef Camera { get; set; }

    [Property("Width in world units after which the layer's content repeats. > 0 shifts the layer by whole multiples of it to stay near the camera (endless backgrounds). 0 = off.", Min = 0)]
    public float RepeatWidth { get; set; }

    // ---- runtime state (not serialized) ------------------------------------------------------------------------------

    /// <summary>The layer's world x/y when the scene started.</summary>
    public Vector2 Origin { get; private set; }

    /// <summary>The camera's world x/y the layer is relative to (its authored position).</summary>
    public Vector2 CameraStart { get; private set; }

    /// <summary>The camera object currently used, or null.</summary>
    public GameObject? CameraObject => _camera;

    /// <inheritdoc />
    public override void OnStart()
    {
        var obj = GameObject;
        if (obj is null) return;
        _started = true;
        Origin = GameplayMath.GetWorldPosition2D(obj);
        _camera = ResolveCamera();
        if (_camera is null) { CameraStart = Vector2.Zero; return; }
        var follow = _camera.GetComponent<CameraFollow2D>();
        if (follow is not null)
        {
            follow.EnsureStarted();
            CameraStart = follow.InitialPosition;
        }
        else CameraStart = GameplayMath.GetWorldPosition2D(_camera);
        CheckNotUnderCamera(obj);
    }

    /// <inheritdoc />
    public override void OnLateUpdate(float deltaTime)
    {
        var obj = GameObject;
        if (obj is null) return;
        if (!_started) OnStart();
        if (_camera is null || _camera.Scene is null)
        {
            _camera = ResolveCamera();
            if (_camera is null) return;
        }
        _camera.GetComponent<CameraFollow2D>()?.EnsureUpdated(deltaTime);
        var cam = GameplayMath.GetWorldPosition2D(_camera);
        GameplayMath.SetWorldPosition2D(obj, ComputePosition(Origin, CameraStart, cam, ScrollFactor, RepeatWidth));
    }

    /// <summary>
    /// The parallax formula: <c>origin + (camera - cameraStart) * (1 - scrollFactor)</c>, then, when
    /// <paramref name="repeatWidth"/> &gt; 0, shifted horizontally by the whole multiple of <paramref name="repeatWidth"/>
    /// that brings it closest to the camera. Non-finite input returns <paramref name="origin"/>.
    /// </summary>
    public static Vector2 ComputePosition(Vector2 origin, Vector2 cameraStart, Vector2 camera, Vector2 scrollFactor, float repeatWidth)
    {
        if (!GameplayMath.IsFinite(scrollFactor)) scrollFactor = Vector2.One;
        var delta = camera - cameraStart;
        var pos = origin + delta * (Vector2.One - scrollFactor);
        if (!GameplayMath.IsFinite(pos)) return origin;
        if (repeatWidth > 0 && float.IsFinite(repeatWidth))
        {
            var k = MathF.Round((camera.X - pos.X) / repeatWidth);
            if (float.IsFinite(k)) pos.X += k * repeatWidth;
        }
        return pos;
    }

    private GameObject? ResolveCamera()
    {
        var obj = GameObject;
        var scene = obj?.Scene;
        if (scene is null) return null;
        if (!Camera.IsEmpty)
        {
            var found = scene.Find(Camera.Id);
            if (found is not null && found != obj) return found;
            WarnNoCamera(obj!, $"Parallax2D on '{obj!.Name}': camera '{Camera.Id}' is not in the scene; using the main camera instead. Fix: set 'camera' to the id of a camera object, or null for the main camera.");
        }
        var main = CameraMath.FindMainCamera(scene)?.GameObject;
        if (main is null)
            WarnNoCamera(obj!, $"Parallax2D on '{obj!.Name}': the scene has no active camera, so the layer does not move. Fix: add an object with a Camera component.");
        return main;
    }

    private void WarnNoCamera(GameObject obj, string message)
    {
        if (_warnedNoCamera || Game is null) return;
        _warnedNoCamera = true;
        Log.Warn("gameplay", message);
    }

    private void CheckNotUnderCamera(GameObject obj)
    {
        if (_warnedUnderCamera || _camera is null || obj.Scene is null || Game is null) return;
        if (!obj.Scene.IsSelfOrAncestor(_camera.Id, obj.Id)) return;
        _warnedUnderCamera = true;
        Log.Warn("gameplay", $"Parallax2D on '{obj.Name}' is a child of its camera '{_camera.Name}', so its motion is applied twice. Fix: make the layer a root object (parent null).");
    }
}
