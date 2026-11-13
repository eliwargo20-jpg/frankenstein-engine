using System.Numerics;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;

namespace Tessera.Gameplay;

/// <summary>
/// Moves an object between its start position and <c>start + travel</c> at a constant speed, pausing at each end. With a
/// Kinematic <see cref="Rigidbody2D"/> (and a running physics world) it drives the body's velocity so the physics world
/// can carry riders; otherwise it moves the Transform directly. Runs in the fixed step, so timing is deterministic.
/// </summary>
[ComponentInfo("MovingPlatform2D", Category = "Gameplay",
    Description = "Moves between the start position and start + travel at 'speed', pausing 'pauseTime' seconds at each end. pingPong = back and forth forever; otherwise it stops at the end. Add a Kinematic Rigidbody2D + collider so physics carries riders.")]
public sealed class MovingPlatform2D : Component
{
    private bool _warnedBody;
    private float _distance;     // 0..PathLength along the path
    private float _pauseTimer;

    [Property("Movement from the start position to the end position in world units, e.g. [4, 0] = 4 units right.")]
    public Vector2 Travel { get; set; } = new(4, 0);

    [Property("Speed in world units per second.", Min = 0)]
    public float Speed { get; set; } = 2f;

    [Property("Seconds to wait at each end.", Min = 0, Max = 3600)]
    public float PauseTime { get; set; } = 0.5f;

    [Property("true = move back and forth forever; false = move to the end once and stop.")]
    public bool PingPong { get; set; } = true;

    // ---- runtime state (not serialized) ------------------------------------------------------------------------------

    /// <summary>World x/y where the platform started.</summary>
    public Vector2 StartPosition { get; private set; }

    /// <summary>+1 while moving towards the end, -1 while moving back to the start.</summary>
    public int Direction { get; private set; } = 1;

    /// <summary>Progress along the path, 0 (start) .. 1 (end).</summary>
    public float Progress => PathLength > 0 ? _distance / PathLength : 0;

    /// <summary>True while waiting at an end.</summary>
    public bool IsPaused => _pauseTimer > 0;

    /// <summary>True after a non-ping-pong platform reached its end.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>Platform velocity in units/s during the last fixed step (for riders that are not simulated by physics).</summary>
    public Vector2 Velocity { get; private set; }

    /// <summary>Length of the path in world units.</summary>
    public float PathLength => GameplayMath.IsFinite(Travel) ? Travel.Length() : 0;

    /// <summary>World x/y the platform should be at for the current progress.</summary>
    public Vector2 TargetPosition => PathLength > 0 ? StartPosition + Travel * (_distance / PathLength) : StartPosition;

    /// <inheritdoc />
    public override void OnStart()
    {
        if (GameObject is null) return;
        StartPosition = GameplayMath.GetWorldPosition2D(GameObject);
        _distance = 0;
        _pauseTimer = 0;
        Direction = 1;
        IsFinished = false;
        Velocity = Vector2.Zero;
    }

    /// <inheritdoc />
    public override void OnFixedUpdate(float fixedDeltaTime)
    {
        var obj = GameObject;
        var game = Game;
        if (obj is null || game is null || !(fixedDeltaTime > 0) || !float.IsFinite(fixedDeltaTime)) return;
        var dt = fixedDeltaTime;
        Advance(dt);

        var target = TargetPosition;
        var rb = obj.GetComponent<Rigidbody2D>();
        if (rb is not null && !_warnedBody && rb.BodyType != BodyType2D.Kinematic)
        {
            _warnedBody = true;
            Log.Warn("gameplay", $"MovingPlatform2D on '{obj.Name}': its Rigidbody2D is {rb.BodyType}, so physics fights the platform's movement. Fix: set the Rigidbody2D's bodyType to \"Kinematic\".");
        }

        var current = GameplayMath.GetWorldPosition2D(obj);
        if (rb is not null && rb.BodyType == BodyType2D.Kinematic && game.Physics2D is not null)
        {
            // Velocity that lands exactly on the target after the physics step (self-correcting against drift).
            var v = (target - current) / dt;
            Velocity = GameplayMath.IsFinite(v) ? v : Vector2.Zero;
            rb.Velocity = Velocity;
        }
        else
        {
            Velocity = (target - current) / dt;
            if (!GameplayMath.IsFinite(Velocity)) Velocity = Vector2.Zero;
            // Without a physics world the body's velocity just reports the motion; with one (non-kinematic body) it must be
            // zero, or physics would move the platform a second time.
            if (rb is not null) rb.Velocity = game.Physics2D is null ? Velocity : Vector2.Zero;
            GameplayMath.SetWorldPosition2D(obj, target);
        }
    }

    /// <summary>Advances the path state by <paramref name="dt"/> seconds (no movement is applied).</summary>
    private void Advance(float dt)
    {
        var length = PathLength;
        var speed = float.IsFinite(Speed) ? MathF.Max(0, Speed) : 0;
        if (IsFinished || length <= 1e-6f || speed <= 0) return;

        if (_pauseTimer > 0)
        {
            _pauseTimer -= dt;
            if (_pauseTimer > 0) return;
            dt = -_pauseTimer; // carry the remainder into movement
            _pauseTimer = 0;
        }

        _distance += Direction * speed * dt;
        var pause = float.IsFinite(PauseTime) ? MathF.Max(0, PauseTime) : 0;
        if (Direction > 0 && _distance >= length - 1e-5f)
        {
            _distance = length;
            if (!PingPong) { IsFinished = true; return; }
            Direction = -1;
            _pauseTimer = pause;
        }
        else if (Direction < 0 && _distance <= 1e-5f)
        {
            _distance = 0;
            Direction = 1;
            _pauseTimer = pause;
        }
    }
}
