using System.Numerics;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;

namespace Tessera.Gameplay;

/// <summary>
/// Makes a camera follow a target object in 2D: offset, critically damped smoothing, a dead zone, look-ahead in the
/// target's direction of travel and optional level bounds that keep the camera's whole view inside the level.
/// </summary>
/// <remarks>
/// <para>Runs in <see cref="OnLateUpdate"/> so it sees the target's final position for the frame, and snaps to the target
/// in <see cref="OnStart"/>. The camera's world x/y is written (z is kept), so the camera may be parented.</para>
/// <para><b>Ordering:</b> components that depend on the camera's final position (e.g. <see cref="Parallax2D"/>) call
/// <see cref="EnsureUpdated"/> first. The follow update runs at most once per rendered frame
/// (<see cref="SceneManagement.GameTime.FrameCount"/>), so the result does not depend on object or component order.</para>
/// </remarks>
[ComponentInfo("CameraFollow2D", Category = "Gameplay",
    Description = "Put on a Camera object. Follows 'target' with offset, smoothing (smoothTime, 0 = snap), dead zone, look-ahead and optional level bounds that keep the whole view inside boundsMin..boundsMax. Runs after all updates (late update).")]
public sealed class CameraFollow2D : Component
{
    private bool _warnedNoTarget, _warnedNoCamera, _warnedBounds;
    private bool _started;
    private long _updatedFrame = long.MinValue;
    private Vector2 _focus, _smoothVelocity;

    [Property("Object to follow (e.g. the player).")]
    public EntityRef Target { get; set; }

    [Property("Offset from the target in world units (e.g. [0, 1] to look slightly above the player).")]
    public Vector2 Offset { get; set; }

    [Property("Approximate seconds to catch up with the target (critically damped). 0 = follow exactly.", Min = 0, Max = 10)]
    public float SmoothTime { get; set; } = 0.15f;

    [Property("Half-size [x, y] of a box around the camera's focus in world units; the target can move inside it without moving the camera. [0, 0] = none.", Min = 0)]
    public Vector2 DeadZone { get; set; }

    [Property("Distance in world units to look ahead in the target's direction of travel (needs a Rigidbody2D on the target). Full distance at speeds of 1 unit/s and above.", Min = 0)]
    public float LookAhead { get; set; }

    [Property("Keep the camera's view inside boundsMin..boundsMax.")]
    public bool UseBounds { get; set; }

    [Property("Bottom-left corner of the level bounds in world units (used when useBounds is true).")]
    public Vector2 BoundsMin { get; set; } = new(-20, -10);

    [Property("Top-right corner of the level bounds in world units (used when useBounds is true).")]
    public Vector2 BoundsMax { get; set; } = new(20, 10);

    // ---- runtime state (not serialized) ------------------------------------------------------------------------------

    /// <summary>The camera's world x/y when the scene started (its authored position, before the first snap).</summary>
    public Vector2 InitialPosition { get; private set; }

    /// <summary>The point the camera follows before bounds are applied (target + offset + look-ahead, smoothed, dead zone).</summary>
    public Vector2 Focus => _focus;

    /// <summary>Raised after the camera moved in a frame (from <see cref="EnsureUpdated"/>). The argument is the camera's new world x/y.</summary>
    public event Action<CameraFollow2D, Vector2>? Updated;

    /// <summary>
    /// Records <see cref="InitialPosition"/> and snaps to the target the first time it is called. Called from OnStart and
    /// by components that must see the camera's start state regardless of start order (e.g. <see cref="Parallax2D"/>).
    /// </summary>
    public void EnsureStarted()
    {
        if (_started || GameObject is null) return;
        _started = true;
        InitialPosition = GameplayMath.GetWorldPosition2D(GameObject);
        _focus = InitialPosition;
        _smoothVelocity = Vector2.Zero;
        Snap();
    }

    /// <inheritdoc />
    public override void OnStart() => EnsureStarted(); // may already have run from a Parallax2D's OnStart

    /// <inheritdoc />
    public override void OnLateUpdate(float deltaTime) => EnsureUpdated(deltaTime);

    /// <summary>
    /// Runs the follow update for the current frame if it has not run yet. Safe to call from any component's
    /// OnLateUpdate; the camera then holds its final position for the frame.
    /// </summary>
    public void EnsureUpdated(float deltaTime)
    {
        var game = Game;
        if (game is null) return;
        EnsureStarted();
        var frame = game.Time.FrameCount;
        if (frame == _updatedFrame) return;
        _updatedFrame = frame;
        UpdateFollow(deltaTime);
    }

    /// <summary>Moves the camera straight to the target's current follow point (no smoothing, dead zone ignored).</summary>
    public void Snap()
    {
        var obj = GameObject;
        if (obj is null) return;
        if (TryGetGoal(out var goal))
        {
            _focus = goal;
            _smoothVelocity = Vector2.Zero;
        }
        Apply(obj);
    }

    /// <summary>
    /// Advances the follow by <paramref name="deltaTime"/> seconds unconditionally (prefer <see cref="EnsureUpdated"/>,
    /// which runs once per frame).
    /// </summary>
    public void UpdateFollow(float deltaTime)
    {
        var obj = GameObject;
        if (obj is null) return;
        if (!(deltaTime >= 0) || !float.IsFinite(deltaTime)) deltaTime = 0;
        if (!GameplayMath.IsFinite(_focus)) { _focus = GameplayMath.GetWorldPosition2D(obj); _smoothVelocity = Vector2.Zero; }

        if (TryGetGoal(out var goal))
        {
            // Dead zone: only move when the follow point leaves the box around the current focus.
            var dz = DeadZone;
            var hx = float.IsFinite(dz.X) ? MathF.Max(0, dz.X) : 0;
            var hy = float.IsFinite(dz.Y) ? MathF.Max(0, dz.Y) : 0;
            var desired = _focus;
            var dx = goal.X - _focus.X;
            if (dx > hx) desired.X = goal.X - hx; else if (dx < -hx) desired.X = goal.X + hx;
            var dy = goal.Y - _focus.Y;
            if (dy > hy) desired.Y = goal.Y - hy; else if (dy < -hy) desired.Y = goal.Y + hy;

            var smooth = float.IsFinite(SmoothTime) ? SmoothTime : 0;
            if (smooth <= 0) { _focus = desired; _smoothVelocity = Vector2.Zero; }
            else _focus = GameplayMath.SmoothDamp(_focus, desired, ref _smoothVelocity, smooth, deltaTime);
        }
        Apply(obj);
    }

    /// <summary>
    /// Clamps a camera center so the view (half-extents <paramref name="halfView"/>) stays inside
    /// <paramref name="min"/>..<paramref name="max"/>. On an axis where the bounds are smaller than the view, the camera is
    /// centered on the bounds.
    /// </summary>
    public static Vector2 ClampToBounds(Vector2 center, Vector2 halfView, Vector2 min, Vector2 max)
    {
        return new Vector2(ClampAxis(center.X, halfView.X, MathF.Min(min.X, max.X), MathF.Max(min.X, max.X)),
                           ClampAxis(center.Y, halfView.Y, MathF.Min(min.Y, max.Y), MathF.Max(min.Y, max.Y)));

        static float ClampAxis(float c, float half, float lo, float hi)
        {
            var a = lo + half;
            var b = hi - half;
            return a > b ? (lo + hi) * 0.5f : Math.Clamp(c, a, b);
        }
    }

    /// <summary>Half-width and half-height of the camera's orthographic view in world units (zero without an orthographic Camera).</summary>
    public Vector2 GetHalfViewSize()
    {
        var cam = GameObject?.GetComponent<Camera>();
        if (cam is null || cam.Projection != CameraProjection.Orthographic) return Vector2.Zero;
        var h = MathF.Max(float.IsFinite(cam.OrthographicSize) ? cam.OrthographicSize : 5f, 0.01f);
        return new Vector2(h * GameplayMath.ScreenAspect(Game), h);
    }

    private void Apply(GameObject obj)
    {
        var pos = _focus;
        if (UseBounds)
        {
            var min = BoundsMin; var max = BoundsMax;
            if (GameplayMath.IsFinite(min) && GameplayMath.IsFinite(max))
            {
                if (!_warnedBounds && (min.X > max.X || min.Y > max.Y))
                {
                    _warnedBounds = true;
                    Log.Warn("gameplay", $"CameraFollow2D on '{obj.Name}': boundsMin {min} is not below/left of boundsMax {max}; the corners are swapped for now. Fix: make boundsMin the bottom-left and boundsMax the top-right corner.");
                }
                pos = ClampToBounds(pos, GetHalfViewSize(), min, max);
            }
        }
        if (!_warnedNoCamera && obj.GetComponent<Camera>() is null)
        {
            _warnedNoCamera = true;
            Log.Warn("gameplay", $"CameraFollow2D on '{obj.Name}': the object has no Camera component, so moving it changes nothing on screen. Fix: move CameraFollow2D to the camera object.");
        }
        GameplayMath.SetWorldPosition2D(obj, pos);
        try { Updated?.Invoke(this, pos); }
        catch (Exception ex) { Log.Error("gameplay", $"A CameraFollow2D.Updated handler on '{obj.Name}' threw: {ex.Message}"); }
    }

    /// <summary>Target world position + offset + look-ahead. False when there is no target.</summary>
    private bool TryGetGoal(out Vector2 goal)
    {
        goal = default;
        var obj = GameObject;
        var target = obj?.Scene?.Find(Target.Id);
        if (obj is null || target is null || target == obj)
        {
            if (!_warnedNoTarget && obj is not null && Game is not null)
            {
                _warnedNoTarget = true;
                Log.Warn("gameplay", Target.IsEmpty
                    ? $"CameraFollow2D on '{obj.Name}' has no target, so the camera stays where it is. Fix: set 'target' to the id of the object to follow (e.g. the player)."
                    : target == obj
                        ? $"CameraFollow2D on '{obj.Name}' targets its own object. Fix: set 'target' to another object (e.g. the player)."
                        : $"CameraFollow2D on '{obj.Name}': target '{Target.Id}' is not in the scene (destroyed or wrong id), so the camera stays where it is. Fix: set 'target' to the id of an existing object.");
            }
            return false;
        }
        var p = GameplayMath.GetWorldPosition2D(target) + (GameplayMath.IsFinite(Offset) ? Offset : Vector2.Zero);
        var look = float.IsFinite(LookAhead) ? MathF.Max(0, LookAhead) : 0;
        if (look > 0 && target.GetComponent<Rigidbody2D>() is { } rb && GameplayMath.IsFinite(rb.Velocity))
        {
            var v = rb.Velocity;
            var speed = v.Length();
            if (speed > 1e-4f) p += v / MathF.Max(speed, 1f) * look;
        }
        goal = p;
        return GameplayMath.IsFinite(goal);
    }
}
