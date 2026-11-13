using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;

namespace Tessera.Gameplay;

/// <summary>Movement state reported by <see cref="PlatformerController2D.State"/> (also selects the animation clip).</summary>
public enum PlatformerState
{
    /// <summary>On the ground, not moving horizontally.</summary>
    Idle,
    /// <summary>On the ground, moving horizontally.</summary>
    Run,
    /// <summary>In the air, moving up.</summary>
    Jump,
    /// <summary>In the air, moving down (or not moving vertically).</summary>
    Fall,
}

/// <summary>
/// Side-view character controller: run, jump (with coyote time, jump buffering, variable jump height and optional air
/// jumps), fall-speed clamp, sprite flipping and idle/run/jump/fall animation clips. Drives the <see cref="Rigidbody2D"/>
/// on the same object; the physics world moves the body and reports <see cref="Rigidbody2D.IsGrounded"/>.
/// </summary>
/// <remarks>
/// Physics logic runs in <see cref="OnFixedUpdate"/>. The jump button's "pressed" edge is sampled in both OnFixedUpdate and
/// OnUpdate (once per rendered frame) and buffered, so a press is never lost in frames that run zero fixed steps and is
/// never counted twice in frames that run several.
/// </remarks>
[ComponentInfo("PlatformerController2D", Category = "Gameplay",
    Description = "Side-view player movement without scripting: run, jump with coyote time and jump buffering, variable jump height, air jumps, max fall speed, sprite flip and idle/run/jump/fall clips. Needs a Dynamic Rigidbody2D and a collider on the same object.")]
public sealed class PlatformerController2D : Component
{
    /// <summary>Seconds after a jump during which a stale "grounded" flag from the physics step is ignored.</summary>
    public const float GroundIgnoreAfterJump = 0.08f;

    /// <summary>Horizontal speed (units/s) above which the run clip plays instead of idle.</summary>
    public const float RunAnimationThreshold = 0.1f;

    private bool _warnedNoBody, _warnedNoCollider, _warnedNotDynamic;
    private long _sampledFrame = -1;
    private bool _jumpPending, _jumpCutArmed;
    private float _jumpBufferTimer, _coyoteTimer, _groundIgnoreTimer;
    private int _airJumpsUsed;
    private string? _lastClip;

    // ---- serialized properties -----------------------------------------------------------------------------------

    [Property("Input axis (Settings/input.json) for left/right movement, -1..1.")]
    public string MoveAxis { get; set; } = "MoveX";

    [Property("Input action (Settings/input.json) that jumps.")]
    public string JumpAction { get; set; } = "Jump";

    [Property("Maximum horizontal speed in units per second.", Min = 0)]
    public float MoveSpeed { get; set; } = 6f;

    [Property("Horizontal acceleration in units/s² while a direction is held.", Min = 0)]
    public float Acceleration { get; set; } = 60f;

    [Property("Horizontal deceleration in units/s² when no direction is held.", Min = 0)]
    public float Deceleration { get; set; } = 70f;

    [Property("Fraction of acceleration/deceleration available in the air (0 = no steering, 1 = same as ground).", Min = 0, Max = 1)]
    public float AirControl { get; set; } = 0.65f;

    [Property("Upward velocity in units/s applied when jumping.", Min = 0)]
    public float JumpVelocity { get; set; } = 12f;

    [Property("Multiplier for upward velocity when the jump button is released while rising (0..1; 1 = fixed jump height).", Min = 0, Max = 1)]
    public float JumpCutMultiplier { get; set; } = 0.5f;

    [Property("Seconds after walking off a ledge during which a jump is still allowed.", Min = 0, Max = 2)]
    public float CoyoteTime { get; set; } = 0.1f;

    [Property("Seconds a jump press is remembered before landing (pressing slightly early still jumps).", Min = 0, Max = 2)]
    public float JumpBufferTime { get; set; } = 0.12f;

    [Property("Maximum downward speed in units per second.", Min = 0)]
    public float MaxFallSpeed { get; set; } = 20f;

    [Property("Extra jumps allowed in the air (0 = none, 1 = double jump).", Min = 0, Max = 100)]
    public int AirJumps { get; set; }

    [Property("Mirror the SpriteRenderer on this object (flipX) when facing left. Sprites should be drawn facing right.")]
    public bool FlipSprite { get; set; } = true;

    [Property("Clip played when standing still on the ground (optional).", AssetType = AssetType.AnimationClip)]
    public AssetRef IdleClip { get; set; }

    [Property("Clip played when moving on the ground (optional; falls back to idleClip).", AssetType = AssetType.AnimationClip)]
    public AssetRef RunClip { get; set; }

    [Property("Clip played while rising (optional; falls back to fallClip, then idleClip).", AssetType = AssetType.AnimationClip)]
    public AssetRef JumpClip { get; set; }

    [Property("Clip played while falling (optional; falls back to jumpClip, then idleClip).", AssetType = AssetType.AnimationClip)]
    public AssetRef FallClip { get; set; }

    // ---- runtime state (not serialized) ------------------------------------------------------------------------------

    /// <summary>True when the body is on the ground (as of the last fixed step).</summary>
    public bool IsGrounded { get; private set; }

    /// <summary>+1 when facing right, -1 when facing left.</summary>
    public int Facing { get; private set; } = 1;

    /// <summary>Jumps made since the character last stood on the ground (ground jump = 1, each air jump adds 1).</summary>
    public int JumpCount { get; private set; }

    /// <summary>Horizontal input (-1..1) read in the last fixed step.</summary>
    public float MoveInput { get; private set; }

    /// <summary>Current movement state (selects the animation clip).</summary>
    public PlatformerState State { get; private set; }

    /// <summary>True while a jump request is buffered and not yet performed.</summary>
    public bool HasBufferedJump => _jumpPending;

    /// <summary>Raised in the fixed step in which a jump starts. The argument is true for air jumps.</summary>
    public event Action<PlatformerController2D, bool>? Jumped;

    /// <summary>
    /// Requests a jump as if the jump button were pressed: it is buffered for <see cref="JumpBufferTime"/> seconds and
    /// performed in the next fixed step in which jumping is allowed. Script-requested jumps are not shortened by releasing
    /// the jump button unless <paramref name="variableHeight"/> is true.
    /// </summary>
    public void RequestJump(bool variableHeight = false)
    {
        _jumpPending = true;
        _jumpBufferTimer = MathF.Max(0, Sanitize(JumpBufferTime, 0.12f));
        _requestCuttable = variableHeight;
    }

    private bool _requestCuttable;

    /// <inheritdoc />
    public override void OnStart()
    {
        // A RequestJump() made before the scene started stays buffered.
        _jumpCutArmed = false;
        _coyoteTimer = _groundIgnoreTimer = 0;
        _airJumpsUsed = 0;
        JumpCount = 0;
        _lastClip = null;
        _sampledFrame = -1;
        var sprite = GameObject?.GetComponent<SpriteRenderer>();
        Facing = FlipSprite && sprite is { FlipX: true } ? -1 : 1;
        var rb = GetBody(warn: true);
        if (rb is not null) IsGrounded = rb.IsGrounded;
    }

    /// <inheritdoc />
    public override void OnFixedUpdate(float fixedDeltaTime)
    {
        var game = Game;
        if (game is null || !(fixedDeltaTime > 0) || !float.IsFinite(fixedDeltaTime)) return;
        SampleEdges(game.Input, game.Time.FrameCount);
        var rb = GetBody(warn: true);
        if (rb is null) return;
        var dt = fixedDeltaTime;
        var input = game.Input;

        var move = SafeAxis(input, MoveAxis);
        MoveInput = move;
        if (move > 0.01f) Facing = 1;
        else if (move < -0.01f) Facing = -1;
        var held = !string.IsNullOrEmpty(JumpAction) && input.IsActionDown(JumpAction);

        // Ground state (with coyote time).
        if (_groundIgnoreTimer > 0) _groundIgnoreTimer -= dt;
        var grounded = rb.IsGrounded && _groundIgnoreTimer <= 0;
        IsGrounded = grounded;
        if (grounded)
        {
            _coyoteTimer = Sanitize(CoyoteTime, 0.1f);
            JumpCount = 0;
            _airJumpsUsed = 0;
            _jumpCutArmed = false;
        }
        else if (_coyoteTimer > 0) _coyoteTimer -= dt;

        var v = rb.Velocity;
        if (!GameplayMath.IsFinite(v)) v = default;

        // Horizontal movement.
        var target = move * MathF.Max(0, Sanitize(MoveSpeed, 6f));
        var rate = MathF.Abs(move) > 0.01f ? Sanitize(Acceleration, 60f) : Sanitize(Deceleration, 70f);
        if (!grounded) rate *= Math.Clamp(Sanitize(AirControl, 0.65f), 0f, 1f);
        v.X = GameplayMath.MoveTowards(v.X, target, MathF.Max(0, rate) * dt);

        // Jumping (buffered).
        if (_jumpPending)
        {
            var jumpVel = MathF.Max(0, Sanitize(JumpVelocity, 12f));
            if (grounded || _coyoteTimer > 0)
            {
                v.Y = jumpVel;
                JumpCount = 1;
                StartJump(air: false);
            }
            else if (_airJumpsUsed < Math.Max(0, AirJumps))
            {
                v.Y = jumpVel;
                _airJumpsUsed++;
                JumpCount = JumpCount <= 0 ? 1 : JumpCount + 1;
                StartJump(air: true);
            }
            else
            {
                _jumpBufferTimer -= dt;
                if (_jumpBufferTimer < 0) _jumpPending = false;
            }
        }

        // Variable jump height: cut the rise once when the button is released.
        if (_jumpCutArmed)
        {
            if (v.Y <= 0) _jumpCutArmed = false;
            else if (!held)
            {
                v.Y *= Math.Clamp(Sanitize(JumpCutMultiplier, 0.5f), 0f, 1f);
                _jumpCutArmed = false;
            }
        }

        // Fall-speed clamp.
        var maxFall = MathF.Max(0, Sanitize(MaxFallSpeed, 20f));
        if (v.Y < -maxFall) v.Y = -maxFall;

        rb.Velocity = v;
        State = ComputeState(grounded, v);
    }

    /// <inheritdoc />
    public override void OnUpdate(float deltaTime)
    {
        var game = Game;
        if (game is null) return;
        SampleEdges(game.Input, game.Time.FrameCount);
        var rb = GetBody(warn: false);
        if (rb is null) return;
        State = ComputeState(IsGrounded, rb.Velocity);

        if (FlipSprite && GameObject?.GetComponent<SpriteRenderer>() is { } sprite)
            sprite.FlipX = Facing < 0;

        var player = GameplayMath.FindAnimationPlayer(GameObject);
        _lastClip = State switch
        {
            PlatformerState.Idle => GameplayMath.PlayClip(player, _lastClip, IdleClip),
            PlatformerState.Run => GameplayMath.PlayClip(player, _lastClip, RunClip, IdleClip),
            PlatformerState.Jump => GameplayMath.PlayClip(player, _lastClip, JumpClip, FallClip, IdleClip),
            _ => GameplayMath.PlayClip(player, _lastClip, FallClip, JumpClip, IdleClip),
        };
    }

    private void StartJump(bool air)
    {
        _jumpPending = false;
        _jumpCutArmed = _requestCuttable;
        _coyoteTimer = 0;
        _groundIgnoreTimer = GroundIgnoreAfterJump;
        IsGrounded = false;
        try { Jumped?.Invoke(this, air); }
        catch (Exception ex) { Log.Error("gameplay", $"A Jumped handler on '{GameObject?.Name}' threw: {ex.Message}"); }
    }

    /// <summary>Reads the jump "pressed" edge once per rendered frame and buffers it.</summary>
    private void SampleEdges(IInput input, long frame)
    {
        if (frame == _sampledFrame) return;
        _sampledFrame = frame;
        if (!string.IsNullOrEmpty(JumpAction) && input.WasActionPressed(JumpAction))
            RequestJump(variableHeight: true);
    }

    private static PlatformerState ComputeState(bool grounded, System.Numerics.Vector2 v)
    {
        if (!grounded) return v.Y > 0.01f ? PlatformerState.Jump : PlatformerState.Fall;
        return MathF.Abs(v.X) > RunAnimationThreshold ? PlatformerState.Run : PlatformerState.Idle;
    }

    private Rigidbody2D? GetBody(bool warn)
    {
        var obj = GameObject;
        var rb = obj?.GetComponent<Rigidbody2D>();
        if (!warn || obj is null) return rb;
        if (rb is null)
        {
            if (!_warnedNoBody)
            {
                _warnedNoBody = true;
                Log.Warn("gameplay", $"PlatformerController2D on '{obj.Name}' has no Rigidbody2D, so it cannot move. Fix: add a Rigidbody2D (bodyType Dynamic) and a BoxCollider2D to '{obj.Name}'.");
            }
            return null;
        }
        if (!_warnedNoCollider && GameplayMath.Find<Collider2D>(obj) is null)
        {
            _warnedNoCollider = true;
            Log.Warn("gameplay", $"PlatformerController2D on '{obj.Name}' has no collider, so it will fall through the ground and never be grounded. Fix: add a BoxCollider2D or CircleCollider2D to '{obj.Name}'.");
        }
        if (!_warnedNotDynamic && rb.BodyType != BodyType2D.Dynamic)
        {
            _warnedNotDynamic = true;
            Log.Warn("gameplay", $"PlatformerController2D on '{obj.Name}' needs a Dynamic Rigidbody2D but it is {rb.BodyType}; gravity and landing will not work. Fix: set the Rigidbody2D's bodyType to \"Dynamic\".");
        }
        return rb;
    }

    private static float SafeAxis(IInput input, string axis)
    {
        if (string.IsNullOrEmpty(axis)) return 0;
        var v = input.GetAxis(axis);
        return float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0;
    }

    private static float Sanitize(float value, float fallback) => float.IsFinite(value) ? value : fallback;
}
