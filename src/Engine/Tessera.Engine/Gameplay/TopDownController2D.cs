using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;

namespace Tessera.Gameplay;

/// <summary>
/// Top-down (8-direction) movement from two input axes. With a <see cref="Rigidbody2D"/> on the same object it sets the
/// body's velocity in the fixed step (so walls block the character; the body's gravityScale should be 0). Without a body
/// it moves the Transform directly every frame.
/// </summary>
[ComponentInfo("TopDownController2D", Category = "Gameplay",
    Description = "Top-down 8-direction movement without scripting. Uses the Rigidbody2D on the same object if present (set its gravityScale to 0), otherwise moves the Transform directly. Optional sprite flip and idle/walk clips.")]
public sealed class TopDownController2D : Component
{
    /// <summary>Speed (units/s) above which the walk clip plays instead of idle.</summary>
    public const float WalkAnimationThreshold = 0.1f;

    private bool _warnedGravity;
    private Vector2 _velocity;
    private string? _lastClip;

    [Property("Input axis (Settings/input.json) for left/right movement, -1..1.")]
    public string MoveXAxis { get; set; } = "MoveX";

    [Property("Input axis (Settings/input.json) for down/up movement, -1..1 (positive = up).")]
    public string MoveYAxis { get; set; } = "MoveY";

    [Property("Maximum speed in units per second.", Min = 0)]
    public float Speed { get; set; } = 5f;

    [Property("How fast the velocity changes, in units/s². 0 = instant (no acceleration or deceleration).", Min = 0)]
    public float Acceleration { get; set; } = 40f;

    [Property("Limit the input vector to length 1 so diagonal movement is not faster than straight movement.")]
    public bool NormalizeDiagonal { get; set; } = true;

    [Property("Mirror the SpriteRenderer on this object (flipX) when moving left. Sprites should be drawn facing right.")]
    public bool FlipSprite { get; set; } = true;

    [Property("Clip played when standing still (optional).", AssetType = AssetType.AnimationClip)]
    public AssetRef IdleClip { get; set; }

    [Property("Clip played while moving (optional; falls back to idleClip).", AssetType = AssetType.AnimationClip)]
    public AssetRef WalkClip { get; set; }

    // ---- runtime state (not serialized) ------------------------------------------------------------------------------

    /// <summary>Current movement velocity in units per second (the body's velocity when a Rigidbody2D is used).</summary>
    public Vector2 Velocity => _velocity;

    /// <summary>Input vector after diagonal normalization (length 0..1, or up to √2 when normalization is off).</summary>
    public Vector2 MoveInput { get; private set; }

    /// <summary>+1 when facing right, -1 when facing left.</summary>
    public int Facing { get; private set; } = 1;

    /// <summary>True when the last movement used a Rigidbody2D; false when it moved the Transform.</summary>
    public bool UsesRigidbody { get; private set; }

    /// <inheritdoc />
    public override void OnStart()
    {
        _velocity = Vector2.Zero;
        _lastClip = null;
        var sprite = GameObject?.GetComponent<SpriteRenderer>();
        Facing = FlipSprite && sprite is { FlipX: true } ? -1 : 1;
        var rb = GetBody();
        if (rb is not null) _velocity = GameplayMath.IsFinite(rb.Velocity) ? rb.Velocity : Vector2.Zero;
    }

    /// <inheritdoc />
    public override void OnFixedUpdate(float fixedDeltaTime)
    {
        var game = Game;
        var rb = GetBody();
        UsesRigidbody = rb is not null;
        if (game is null || rb is null || !(fixedDeltaTime > 0) || !float.IsFinite(fixedDeltaTime)) return;
        _velocity = GameplayMath.IsFinite(rb.Velocity) ? rb.Velocity : Vector2.Zero;
        Step(game.Input, fixedDeltaTime);
        rb.Velocity = _velocity;
    }

    /// <inheritdoc />
    public override void OnUpdate(float deltaTime)
    {
        var game = Game;
        var obj = GameObject;
        if (game is null || obj is null) return;
        var rb = GetBody();
        UsesRigidbody = rb is not null;
        if (rb is null && deltaTime > 0 && float.IsFinite(deltaTime))
        {
            Step(game.Input, deltaTime);
            GameplayMath.TranslateWorld2D(obj, _velocity * deltaTime);
        }

        if (FlipSprite && obj.GetComponent<SpriteRenderer>() is { } sprite)
            sprite.FlipX = Facing < 0;

        var moving = _velocity.LengthSquared() > WalkAnimationThreshold * WalkAnimationThreshold;
        var player = GameplayMath.FindAnimationPlayer(obj);
        _lastClip = moving
            ? GameplayMath.PlayClip(player, _lastClip, WalkClip, IdleClip)
            : GameplayMath.PlayClip(player, _lastClip, IdleClip);
    }

    /// <summary>Computes the desired input vector for the given input (diagonal normalization applied).</summary>
    public Vector2 ReadInput(IInput input)
    {
        var x = Axis(input, MoveXAxis);
        var y = Axis(input, MoveYAxis);
        var v = new Vector2(x, y);
        if (NormalizeDiagonal)
        {
            var len = v.Length();
            if (len > 1f) v /= len;
        }
        return v;
    }

    private void Step(IInput input, float dt)
    {
        var dir = ReadInput(input);
        MoveInput = dir;
        if (dir.X > 0.01f) Facing = 1;
        else if (dir.X < -0.01f) Facing = -1;
        var speed = float.IsFinite(Speed) ? MathF.Max(0, Speed) : 5f;
        var target = dir * speed;
        var accel = float.IsFinite(Acceleration) ? Acceleration : 40f;
        _velocity = accel <= 0 ? target : GameplayMath.MoveTowards(_velocity, target, accel * dt);
    }

    private Rigidbody2D? GetBody()
    {
        var obj = GameObject;
        var rb = obj?.GetComponent<Rigidbody2D>();
        if (rb is not null && obj is not null && !_warnedGravity && rb.BodyType == BodyType2D.Dynamic && rb.GravityScale != 0)
        {
            _warnedGravity = true;
            Log.Warn("gameplay", $"TopDownController2D on '{obj.Name}': the Rigidbody2D has gravityScale {rb.GravityScale}, so the character will slide down the screen. Fix: set the Rigidbody2D's gravityScale to 0.");
        }
        return rb;
    }

    private static float Axis(IInput input, string axis)
    {
        if (string.IsNullOrEmpty(axis)) return 0;
        var v = input.GetAxis(axis);
        return float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0;
    }
}
