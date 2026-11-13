using System.Numerics;
using System.Text.RegularExpressions;
using Tessera.Animation;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

// ---- shared fakes -------------------------------------------------------------------------------------------------------

/// <summary>Scriptable input: axes and actions set by the test; "pressed" edges last until <see cref="EndFrame"/>.</summary>
internal sealed class GameplayFakeInput : IInput
{
    public readonly Dictionary<string, float> Axes = new();
    public readonly HashSet<string> Down = new();
    public readonly HashSet<string> Pressed = new();
    public readonly HashSet<string> Released = new();

    public void Press(string action) { Down.Add(action); Pressed.Add(action); }
    public void Release(string action) { if (Down.Remove(action)) Released.Add(action); }
    public void EndFrame() { Pressed.Clear(); Released.Clear(); }

    public bool IsKeyDown(Key key) => false;
    public bool WasKeyPressed(Key key) => false;
    public bool WasKeyReleased(Key key) => false;
    public bool IsMouseDown(MouseButton button) => false;
    public bool WasMousePressed(MouseButton button) => false;
    public bool WasMouseReleased(MouseButton button) => false;
    public Vector2 MousePosition => Vector2.Zero;
    public float MouseScroll => 0;
    public bool IsGamepadButtonDown(GamepadButton button, int gamepad = 0) => false;
    public float GetGamepadAxis(GamepadAxis axis, int gamepad = 0) => 0;
    public bool IsActionDown(string action) => Down.Contains(action);
    public bool WasActionPressed(string action) => Pressed.Contains(action);
    public bool WasActionReleased(string action) => Released.Contains(action);
    public float GetAxis(string axis) => Axes.TryGetValue(axis, out var v) ? v : 0;
}

/// <summary>Records clip requests like a SpriteAnimator would receive them.</summary>
internal sealed class GameplayFakeAnimator : Component, IAnimationPlayer
{
    public readonly List<string?> Played = [];
    public string? CurrentClipId { get; private set; }
    public bool IsPlaying => CurrentClipId is not null;
    public void Play(string? clipId, bool restart = false) { Played.Add(clipId); CurrentClipId = string.IsNullOrEmpty(clipId) ? null : clipId; }
    public void Stop() { }
}

/// <summary>Minimal physics: integrates every body's velocity into its transform (no gravity, no collisions).</summary>
internal sealed class GameplayFakePhysics(Scene scene) : IPhysicsWorld2D
{
    public Vector2 Gravity { get; set; }
    public int Steps;
    public void Step(float dt)
    {
        Steps++;
        foreach (var o in scene.Objects)
            if (o.GetComponent<Rigidbody2D>() is { BodyType: not BodyType2D.Static } rb && o.Transform is { } t)
                t.Position += new Vector3(rb.Velocity * dt, 0);
    }
    public RaycastHit2D? Raycast(Vector2 origin, Vector2 direction, float maxDistance, int layerMask = -1, GameObject? ignore = null) => null;
    public IReadOnlyList<GameObject> OverlapBox(Vector2 center, Vector2 size, int layerMask = -1, bool includeTriggers = false) => [];
    public IReadOnlyList<GameObject> OverlapCircle(Vector2 center, float radius, int layerMask = -1, bool includeTriggers = false) => [];
}

/// <summary>Runs a scene through the real <see cref="SceneRunner"/> with exactly one fixed step per frame.</summary>
internal sealed class GameplayHarness
{
    public const float Dt = 1f / 60f;
    public readonly Scene Scene;
    public readonly GameplayFakeInput Input = new();
    public readonly GameServices Services;
    public readonly SceneRunner Runner;

    public GameplayHarness(Scene scene, bool physics = false, Vector2? screen = null)
    {
        GameplayComponents.RegisterAll(ComponentRegistry.Default);
        Scene = scene;
        Services = new GameServices(Input);
        if (physics) Services.Physics2D = new GameplayFakePhysics(scene);
        if (screen is { } s) Services.ScreenSize = s;
        Runner = new SceneRunner(scene, Services);
    }

    /// <summary>Runs one frame (one fixed step) and clears input edges.</summary>
    public void Frame(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            Runner.Update(Dt);
            Input.EndFrame();
        }
    }
}

// ---- platformer -----------------------------------------------------------------------------------------------------

public class GameplayPlatformerTests
{
    private const float Eps = 1e-3f;

    private static (GameplayHarness h, GameObject player, Rigidbody2D rb, PlatformerController2D pc) Setup(Action<PlatformerController2D>? configure = null, bool grounded = true)
    {
        var scene = new Scene("Platformer");
        var player = scene.CreateObject("Player");
        var rb = player.AddComponent(new Rigidbody2D { IsGrounded = grounded });
        player.AddComponent(new BoxCollider2D());
        var pc = player.AddComponent(new PlatformerController2D());
        configure?.Invoke(pc);
        return (new GameplayHarness(scene), player, rb, pc);
    }

    [Fact]
    public void Acceleration_ReachesMoveSpeed_AndCaps()
    {
        var (h, _, rb, pc) = Setup();
        h.Input.Axes["MoveX"] = 1;
        h.Frame();
        Assert.Equal(1f, rb.Velocity.X, Eps);            // 60 units/s² * 1/60 s
        h.Frame(4);
        Assert.Equal(5f, rb.Velocity.X, Eps);
        h.Frame(10);
        Assert.Equal(6f, rb.Velocity.X, Eps);            // capped at moveSpeed
        Assert.Equal(1f, pc.MoveInput);
    }

    [Fact]
    public void Deceleration_StopsWithoutOvershoot()
    {
        var (h, _, rb, _) = Setup();
        rb.Velocity = new Vector2(6, 0);
        h.Frame(5);
        Assert.True(rb.Velocity.X > 0, $"still moving after 5 steps, vx={rb.Velocity.X}");
        h.Frame();                                       // 6 * 70/60 = 7 > 6
        Assert.Equal(0f, rb.Velocity.X);
        h.Frame(3);
        Assert.Equal(0f, rb.Velocity.X);
    }

    [Fact]
    public void AirControl_ScalesAccelerationInTheAir()
    {
        var (h, _, rb, _) = Setup(grounded: false);
        h.Input.Axes["MoveX"] = 1;
        h.Frame();
        Assert.Equal(60f * 0.65f / 60f, rb.Velocity.X, Eps);

        var (h2, _, rb2, _) = Setup(pc => pc.AirControl = 0, grounded: false);
        rb2.Velocity = new Vector2(3, 0);
        h2.Input.Axes["MoveX"] = -1;
        h2.Frame(10);
        Assert.Equal(3f, rb2.Velocity.X, Eps);           // no steering at all: momentum kept
    }

    [Fact]
    public void Jump_OnlyWhenGrounded()
    {
        var (h, _, rb, pc) = Setup(pc => pc.JumpBufferTime = 0, grounded: false);
        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(0f, rb.Velocity.Y);
        Assert.Equal(0, pc.JumpCount);
        Assert.False(pc.HasBufferedJump);

        rb.IsGrounded = true;
        h.Frame();                                       // grounded now, but no new press
        Assert.Equal(0f, rb.Velocity.Y);

        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(12f, rb.Velocity.Y, Eps);
        Assert.Equal(1, pc.JumpCount);
        Assert.False(pc.IsGrounded);
    }

    [Fact]
    public void Jump_RaisesJumpedEvent_AndOnePressNeverJumpsTwice()
    {
        var (h, _, rb, pc) = Setup(pc => pc.AirJumps = 1);
        var jumps = new List<bool>();
        pc.Jumped += (_, air) => jumps.Add(air);
        h.Input.Press("Jump");
        h.Runner.Update(3.5f / 60f);                     // one frame running three fixed steps
        h.Input.EndFrame();
        Assert.Equal(3, h.Runner.FixedStepCount);
        Assert.Equal(new[] { false }, jumps);                    // the press is consumed once (no accidental air jump)
        Assert.Equal(1, pc.JumpCount);
    }

    [Fact]
    public void Jump_PressInFrameWithoutFixedStep_IsNotLost()
    {
        var (h, _, rb, pc) = Setup();
        h.Input.Press("Jump");
        h.Runner.Update(1f / 240f);                      // accumulates less than one fixed step: only OnUpdate sees the press
        h.Input.EndFrame();
        Assert.Equal(0, h.Runner.FixedStepCount);
        Assert.True(pc.HasBufferedJump);
        h.Runner.Update(1f / 60f);
        Assert.Equal(12f, rb.Velocity.Y, Eps);
    }

    [Fact]
    public void CoyoteTime_AllowsLateJump()
    {
        var (h, _, rb, pc) = Setup(pc => pc.JumpBufferTime = 0);
        h.Frame(2);
        rb.IsGrounded = false;                           // walked off a ledge
        h.Frame(3);                                      // 0.05 s < coyoteTime 0.1 s
        Assert.False(pc.IsGrounded);
        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(12f, rb.Velocity.Y, Eps);
        Assert.Equal(1, pc.JumpCount);
    }

    [Fact]
    public void CoyoteTime_Expires()
    {
        var (h, _, rb, pc) = Setup(pc => pc.JumpBufferTime = 0);
        h.Frame(2);
        rb.IsGrounded = false;
        rb.Velocity = new Vector2(0, -1);
        h.Frame(10);                                     // 0.167 s > 0.1 s
        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(-1f, rb.Velocity.Y, Eps);
        Assert.Equal(0, pc.JumpCount);
    }

    [Fact]
    public void JumpBuffer_TriggersOnLanding()
    {
        var (h, _, rb, pc) = Setup(grounded: false);
        rb.Velocity = new Vector2(0, -5);
        h.Input.Press("Jump");
        h.Frame();
        Assert.True(pc.HasBufferedJump);
        Assert.Equal(-5f, rb.Velocity.Y, Eps);
        h.Frame(4);                                      // 5 steps = 0.083 s < 0.12 s
        rb.IsGrounded = true;                            // landed
        h.Input.Down.Add("Jump");                        // still holding: full jump
        h.Frame();
        Assert.Equal(12f, rb.Velocity.Y, Eps);
        Assert.False(pc.HasBufferedJump);
    }

    [Fact]
    public void JumpBuffer_ExpiresBeforeLanding()
    {
        var (h, _, rb, pc) = Setup(grounded: false);
        rb.Velocity = new Vector2(0, -5);
        h.Input.Press("Jump");
        h.Frame(12);                                     // 0.2 s > 0.12 s
        Assert.False(pc.HasBufferedJump);
        rb.IsGrounded = true;
        h.Frame();
        Assert.Equal(-5f, rb.Velocity.Y, Eps);
    }

    [Fact]
    public void JumpCut_HalvesRiseOnceWhenReleased()
    {
        var (h, _, rb, _) = Setup();
        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(12f, rb.Velocity.Y, Eps);
        rb.IsGrounded = false;
        h.Frame(3);                                      // held: no cut
        Assert.Equal(12f, rb.Velocity.Y, Eps);
        h.Input.Release("Jump");
        h.Frame();
        Assert.Equal(6f, rb.Velocity.Y, Eps);
        h.Frame(3);                                      // applied only once
        Assert.Equal(6f, rb.Velocity.Y, Eps);
    }

    [Fact]
    public void JumpCut_MultiplierOne_KeepsFullJump_AndScriptJumpsAreNotCut()
    {
        var (h, _, rb, _) = Setup(pc => pc.JumpCutMultiplier = 1);
        h.Input.Press("Jump");
        h.Frame();
        h.Input.Release("Jump");
        rb.IsGrounded = false;
        h.Frame(2);
        Assert.Equal(12f, rb.Velocity.Y, Eps);

        var (h2, _, rb2, pc2) = Setup();
        pc2.RequestJump();                               // scripted jump, button never held
        h2.Frame(3);
        Assert.Equal(12f, rb2.Velocity.Y, Eps);
    }

    [Fact]
    public void AirJumps_AreCounted_AndResetOnLanding()
    {
        var (h, _, rb, pc) = Setup(pc => { pc.AirJumps = 1; pc.JumpBufferTime = 0; });
        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(1, pc.JumpCount);
        rb.IsGrounded = false;
        rb.Velocity = new Vector2(0, -3);
        h.Frame(2);

        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(12f, rb.Velocity.Y, Eps);           // double jump
        Assert.Equal(2, pc.JumpCount);

        rb.Velocity = new Vector2(0, -3);
        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(-3f, rb.Velocity.Y, Eps);           // no third jump
        Assert.Equal(2, pc.JumpCount);

        rb.IsGrounded = true;
        h.Frame(8);                                      // past GroundIgnoreAfterJump
        Assert.True(pc.IsGrounded);
        Assert.Equal(0, pc.JumpCount);
    }

    [Fact]
    public void AirJump_AfterWalkingOffLedge_CountsAsFirstJump()
    {
        var (h, _, rb, pc) = Setup(pc => { pc.AirJumps = 1; pc.CoyoteTime = 0; pc.JumpBufferTime = 0; });
        h.Frame();
        rb.IsGrounded = false;
        h.Frame(2);
        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal(12f, rb.Velocity.Y, Eps);
        Assert.Equal(1, pc.JumpCount);
    }

    [Fact]
    public void ZeroAirJumps_MeansNoDoubleJump()
    {
        var (h, _, rb, pc) = Setup(pc => pc.JumpBufferTime = 0);
        h.Input.Press("Jump");
        h.Frame();
        rb.IsGrounded = false;
        rb.Velocity = new Vector2(0, 2);
        h.Frame(2);
        h.Input.Press("Jump");
        h.Input.Down.Add("Jump");
        h.Frame();
        Assert.Equal(1, pc.JumpCount);
        Assert.True(rb.Velocity.Y < 12f);
    }

    [Fact]
    public void MaxFallSpeed_ClampsDownwardVelocity()
    {
        var (h, _, rb, _) = Setup(grounded: false);
        rb.Velocity = new Vector2(0, -50);
        h.Frame();
        Assert.Equal(-20f, rb.Velocity.Y, Eps);
        rb.Velocity = new Vector2(0, 50);                // upward speed is not limited
        h.Frame();
        Assert.Equal(50f, rb.Velocity.Y, Eps);
    }

    [Fact]
    public void Facing_FlipsSprite()
    {
        var (h, player, _, pc) = Setup();
        var sprite = player.AddComponent(new SpriteRenderer());
        h.Input.Axes["MoveX"] = -1;
        h.Frame();
        Assert.Equal(-1, pc.Facing);
        Assert.True(sprite.FlipX);
        h.Input.Axes["MoveX"] = 0;                       // no input keeps facing
        h.Frame(3);
        Assert.Equal(-1, pc.Facing);
        Assert.True(sprite.FlipX);
        h.Input.Axes["MoveX"] = 0.5f;
        h.Frame();
        Assert.Equal(1, pc.Facing);
        Assert.False(sprite.FlipX);
    }

    [Fact]
    public void FlipSpriteOff_LeavesSpriteAlone()
    {
        var (h, player, _, pc) = Setup(pc => pc.FlipSprite = false);
        var sprite = player.AddComponent(new SpriteRenderer());
        h.Input.Axes["MoveX"] = -1;
        h.Frame();
        Assert.Equal(-1, pc.Facing);
        Assert.False(sprite.FlipX);
    }

    [Fact]
    public void Animation_SelectsClipByState()
    {
        var (h, player, rb, pc) = Setup(pc =>
        {
            pc.IdleClip = new AssetRef("idle"); pc.RunClip = new AssetRef("run");
            pc.JumpClip = new AssetRef("jump"); pc.FallClip = new AssetRef("fall");
        });
        var anim = player.AddComponent(new GameplayFakeAnimator());

        h.Frame();
        Assert.Equal("idle", anim.CurrentClipId);
        Assert.Equal(PlatformerState.Idle, pc.State);
        h.Frame(3);
        Assert.Single(anim.Played);                      // no re-requests while the state is unchanged

        h.Input.Axes["MoveX"] = 1;
        h.Frame(2);
        Assert.Equal("run", anim.CurrentClipId);

        h.Input.Press("Jump");
        h.Frame();
        Assert.Equal("jump", anim.CurrentClipId);
        Assert.Equal(PlatformerState.Jump, pc.State);

        rb.IsGrounded = false;
        rb.Velocity = new Vector2(0, -4);
        h.Frame();
        Assert.Equal("fall", anim.CurrentClipId);
        Assert.Equal(new string?[] { "idle", "run", "jump", "fall" }, anim.Played);
    }

    [Fact]
    public void Animation_FallsBackToAvailableClips()
    {
        var (h, player, rb, _) = Setup(pc => pc.IdleClip = new AssetRef("idle"), grounded: false);
        var anim = player.AddComponent(new GameplayFakeAnimator());
        rb.Velocity = new Vector2(0, -2);
        h.Frame();
        Assert.Equal("idle", anim.CurrentClipId);        // fall -> jump -> idle

        var (h2, player2, _, _) = Setup();               // no clips at all: animator untouched
        var anim2 = player2.AddComponent(new GameplayFakeAnimator());
        h2.Input.Axes["MoveX"] = 1;
        h2.Frame(5);
        Assert.Empty(anim2.Played);
    }

    [Fact]
    public void MissingRigidbody_WarnsOnce_AndDoesNotThrow()
    {
        var scene = new Scene("NoBody");
        var player = scene.CreateObject("PlatformerNoBody-7f3");
        player.AddComponent(new PlatformerController2D());
        var h = new GameplayHarness(scene);
        var logs = CaptureLogs("PlatformerNoBody-7f3", () => { h.Input.Press("Jump"); h.Frame(5); });
        Assert.Single(logs, l => l.Contains("no Rigidbody2D"));
    }

    [Fact]
    public void MissingCollider_AndKinematicBody_WarnOnce()
    {
        var scene = new Scene("BadBody");
        var player = scene.CreateObject("PlatformerBadBody-a91");
        player.AddComponent(new Rigidbody2D { BodyType = BodyType2D.Kinematic, IsGrounded = true });
        var pc = player.AddComponent(new PlatformerController2D());
        var h = new GameplayHarness(scene);
        var logs = CaptureLogs("PlatformerBadBody-a91", () => h.Frame(5));
        Assert.Single(logs, l => l.Contains("no collider"));
        Assert.Single(logs, l => l.Contains("Dynamic"));
        Assert.True(pc.IsGrounded);                      // still runs
    }

    [Fact]
    public void BadData_DoesNotProduceNaN()
    {
        var (h, _, rb, _) = Setup(pc => { pc.MoveSpeed = float.NaN; pc.Acceleration = float.PositiveInfinity; pc.JumpVelocity = float.NaN; });
        h.Input.Axes["MoveX"] = float.NaN;
        h.Input.Press("Jump");
        rb.Velocity = new Vector2(float.NaN, float.NaN);
        h.Frame(3);
        Assert.True(float.IsFinite(rb.Velocity.X) && float.IsFinite(rb.Velocity.Y), rb.Velocity.ToString());
    }

    [Fact]
    public void EditMode_NoServices_DoesNothing()
    {
        var scene = new Scene("Edit");
        var player = scene.CreateObject("P");
        var rb = player.AddComponent(new Rigidbody2D { IsGrounded = true });
        var pc = player.AddComponent(new PlatformerController2D());
        pc.OnStart();
        pc.OnFixedUpdate(GameplayHarness.Dt);
        pc.OnUpdate(GameplayHarness.Dt);
        Assert.Equal(Vector2.Zero, rb.Velocity);
    }

    internal static List<string> CaptureLogs(string marker, Action action)
    {
        var lines = new List<string>();
        void Handler(LogEntry e) { if (e.Message.Contains(marker)) lock (lines) lines.Add(e.Message); }
        Log.Logged += Handler;
        try { action(); }
        finally { Log.Logged -= Handler; }
        return lines;
    }
}

// ---- top-down -------------------------------------------------------------------------------------------------------

public class GameplayTopDownTests
{
    private const float Eps = 1e-3f;
    private static readonly float Diag = 5f / MathF.Sqrt(2f);

    [Fact]
    public void Diagonal_IsNormalized_WithRigidbody()
    {
        var scene = new Scene("TD");
        var p = scene.CreateObject("P");
        var rb = p.AddComponent(new Rigidbody2D { GravityScale = 0 });
        var td = p.AddComponent(new TopDownController2D { Acceleration = 0 });
        var h = new GameplayHarness(scene);
        h.Input.Axes["MoveX"] = 1; h.Input.Axes["MoveY"] = 1;
        h.Frame();
        Assert.True(td.UsesRigidbody);
        Assert.Equal(Diag, rb.Velocity.X, Eps);
        Assert.Equal(Diag, rb.Velocity.Y, Eps);
        Assert.Equal(5f, rb.Velocity.Length(), Eps);

        td.NormalizeDiagonal = false;
        h.Frame();
        Assert.Equal(new Vector2(5, 5), rb.Velocity);
    }

    [Fact]
    public void Diagonal_IsNormalized_WithoutRigidbody_MovesTransform()
    {
        var scene = new Scene("TD");
        var p = scene.CreateObject("P");
        var td = p.AddComponent(new TopDownController2D { Acceleration = 0 });
        var h = new GameplayHarness(scene);
        h.Input.Axes["MoveX"] = -1; h.Input.Axes["MoveY"] = 1;
        h.Frame(60);                                     // one second
        Assert.False(td.UsesRigidbody);
        Assert.Equal(-Diag, p.Transform!.Position.X, 0.01f);
        Assert.Equal(Diag, p.Transform.Position.Y, 0.01f);

        var scene2 = new Scene("TD2");
        var p2 = scene2.CreateObject("P");
        p2.AddComponent(new TopDownController2D { Acceleration = 0, NormalizeDiagonal = false });
        var h2 = new GameplayHarness(scene2);
        h2.Input.Axes["MoveX"] = 1; h2.Input.Axes["MoveY"] = 1;
        h2.Frame(60);
        Assert.Equal(5f, p2.Transform!.Position.X, 0.01f);
        Assert.Equal(5f, p2.Transform.Position.Y, 0.01f);
    }

    [Fact]
    public void PartialAnalogInput_IsNotScaledUp()
    {
        var td = new TopDownController2D();
        var input = new GameplayFakeInput();
        input.Axes["MoveX"] = 0.3f; input.Axes["MoveY"] = 0.4f;
        Assert.Equal(0.5f, td.ReadInput(input).Length(), Eps);
    }

    [Fact]
    public void Acceleration_AndDeceleration()
    {
        var scene = new Scene("TD");
        var p = scene.CreateObject("P");
        var rb = p.AddComponent(new Rigidbody2D { GravityScale = 0 });
        var td = p.AddComponent(new TopDownController2D());
        var h = new GameplayHarness(scene);
        h.Input.Axes["MoveX"] = 1;
        h.Frame();
        Assert.Equal(40f / 60f, rb.Velocity.X, Eps);
        h.Frame(20);
        Assert.Equal(5f, rb.Velocity.X, Eps);
        h.Input.Axes["MoveX"] = 0;
        h.Frame(8);                                      // 8 * 40/60 = 5.33 > 5
        Assert.Equal(Vector2.Zero, rb.Velocity);
        Assert.Equal(Vector2.Zero, td.Velocity);
    }

    [Fact]
    public void FlipAndClips()
    {
        var scene = new Scene("TD");
        var p = scene.CreateObject("P");
        var sprite = p.AddComponent(new SpriteRenderer());
        var anim = p.AddComponent(new GameplayFakeAnimator());
        p.AddComponent(new TopDownController2D { Acceleration = 0, IdleClip = new AssetRef("idle"), WalkClip = new AssetRef("walk") });
        var h = new GameplayHarness(scene);
        h.Frame();
        Assert.Equal("idle", anim.CurrentClipId);
        h.Input.Axes["MoveX"] = -1;
        h.Frame();
        Assert.Equal("walk", anim.CurrentClipId);
        Assert.True(sprite.FlipX);
        h.Input.Axes["MoveX"] = 0; h.Input.Axes["MoveY"] = 1;   // vertical only keeps facing
        h.Frame();
        Assert.True(sprite.FlipX);
        h.Input.Axes["MoveY"] = 0;
        h.Frame();
        Assert.Equal("idle", anim.CurrentClipId);
    }

    [Fact]
    public void GravityScale_NotZero_WarnsOnce()
    {
        var scene = new Scene("TD");
        var p = scene.CreateObject("TopDownGravity-c55");
        p.AddComponent(new Rigidbody2D { GravityScale = 1 });
        p.AddComponent(new TopDownController2D());
        var h = new GameplayHarness(scene);
        var logs = GameplayPlatformerTests.CaptureLogs("TopDownGravity-c55", () => h.Frame(5));
        Assert.Single(logs, l => l.Contains("gravityScale"));
    }
}

// ---- camera follow + parallax ---------------------------------------------------------------------------------------

public class GameplayCameraTests
{
    private const float Eps = 1e-3f;

    private static (GameplayHarness h, GameObject cam, GameObject target, CameraFollow2D follow) Setup(Action<CameraFollow2D>? configure = null, Vector2? screen = null, Vector3? targetPos = null)
    {
        var scene = new Scene("Cam");
        var target = scene.CreateObject("Target");
        target.Transform!.Position = targetPos ?? new Vector3(10, 5, 0);
        var cam = scene.CreateObject("Camera");
        cam.Transform!.Position = new Vector3(0, 0, -10);
        cam.AddComponent(new Camera { OrthographicSize = 5 });
        var follow = cam.AddComponent(new CameraFollow2D { Target = new EntityRef(target.Id) });
        configure?.Invoke(follow);
        return (new GameplayHarness(scene, screen: screen ?? new Vector2(1600, 900)), cam, target, follow);
    }

    private static Vector2 XY(GameObject o) => GameplayMath.GetWorldPosition2D(o);

    [Fact]
    public void SnapsOnStart_WithOffset_KeepsZ()
    {
        var (h, cam, _, follow) = Setup(f => { f.SmoothTime = 0.5f; f.Offset = new Vector2(0, 1); });
        h.Frame();
        Assert.Equal(new Vector2(10, 6), XY(cam));
        Assert.Equal(-10f, cam.Transform!.Position.Z);
        Assert.Equal(Vector2.Zero, follow.InitialPosition);
    }

    [Fact]
    public void Smoothing_ConvergesWithoutOvershoot()
    {
        var (h, cam, target, _) = Setup(f => f.SmoothTime = 0.2f);
        h.Frame();
        target.Transform!.Position = new Vector3(20, 5, 0);
        float prev = XY(cam).X;
        h.Frame();
        Assert.InRange(XY(cam).X, 10.001f, 19.999f);
        for (int i = 0; i < 180; i++)
        {
            h.Frame();
            var x = XY(cam).X;
            Assert.True(x >= prev - 1e-5f && x <= 20f + 1e-5f, $"frame {i}: x={x} prev={prev}");
            prev = x;
        }
        Assert.Equal(20f, XY(cam).X, 0.01f);
        Assert.Equal(5f, XY(cam).Y, 0.01f);
    }

    [Fact]
    public void SmoothTimeZero_FollowsExactly()
    {
        var (h, cam, target, _) = Setup(f => f.SmoothTime = 0);
        h.Frame();
        target.Transform!.Position = new Vector3(-3, 7, 0);
        h.Frame();
        Assert.Equal(new Vector2(-3, 7), XY(cam));
    }

    [Fact]
    public void DeadZone_IgnoresSmallMoves()
    {
        var (h, cam, target, _) = Setup(f => { f.SmoothTime = 0; f.DeadZone = new Vector2(2, 1); });
        h.Frame();
        Assert.Equal(new Vector2(10, 5), XY(cam));
        target.Transform!.Position = new Vector3(11.5f, 5.8f, 0);   // inside the box
        h.Frame();
        Assert.Equal(new Vector2(10, 5), XY(cam));
        target.Transform.Position = new Vector3(13, 3, 0);          // leaves right by 1 and bottom by 1
        h.Frame();
        Assert.Equal(11f, XY(cam).X, Eps);
        Assert.Equal(4f, XY(cam).Y, Eps);
        target.Transform.Position = new Vector3(12, 4, 0);          // back inside: stays
        h.Frame();
        Assert.Equal(11f, XY(cam).X, Eps);
    }

    [Fact]
    public void Bounds_KeepViewInside_UsingAspect()
    {
        var (h, cam, target, follow) = Setup(f =>
        {
            f.SmoothTime = 0; f.UseBounds = true; f.BoundsMin = new Vector2(-20, -10); f.BoundsMax = new Vector2(20, 10);
        }, screen: new Vector2(1600, 900), targetPos: new Vector3(100, 100, 0));
        h.Frame();
        var halfW = 5f * 16f / 9f;
        Assert.Equal(halfW, follow.GetHalfViewSize().X, Eps);
        Assert.Equal(5f, follow.GetHalfViewSize().Y, Eps);
        Assert.Equal(20f - halfW, XY(cam).X, Eps);
        Assert.Equal(5f, XY(cam).Y, Eps);

        target.Transform!.Position = new Vector3(-100, -100, 0);
        h.Frame();
        Assert.Equal(-20f + halfW, XY(cam).X, Eps);
        Assert.Equal(-5f, XY(cam).Y, Eps);

        h.Services.ScreenSize = new Vector2(900, 900);              // square window: half width 5
        h.Frame();
        Assert.Equal(-15f, XY(cam).X, Eps);
    }

    [Fact]
    public void Bounds_SmallerThanView_AreCentered()
    {
        var (h, cam, _, _) = Setup(f =>
        {
            f.SmoothTime = 0; f.UseBounds = true; f.BoundsMin = new Vector2(0, 0); f.BoundsMax = new Vector2(4, 30);
        }, targetPos: new Vector3(100, 100, 0));
        h.Frame();
        Assert.Equal(2f, XY(cam).X, Eps);                // 4 wide < 17.8 view: centered
        Assert.Equal(25f, XY(cam).Y, Eps);               // 30 tall > 10 view: clamped
    }

    [Fact]
    public void ClampToBounds_SwapsInvertedCorners()
    {
        var p = CameraFollow2D.ClampToBounds(new Vector2(50, 0), new Vector2(1, 1), new Vector2(10, 10), new Vector2(-10, -10));
        Assert.Equal(new Vector2(9, 0), p);
    }

    [Fact]
    public void LookAhead_UsesTargetVelocity()
    {
        var (h, cam, target, _) = Setup(f => { f.SmoothTime = 0; f.LookAhead = 2; });
        var rb = target.AddComponent(new Rigidbody2D { GravityScale = 0, Velocity = new Vector2(5, 0) });
        h.Frame();
        Assert.Equal(12f, XY(cam).X, Eps);
        rb.Velocity = new Vector2(0, -0.5f);             // slow: half the distance
        h.Frame();
        Assert.Equal(10f, XY(cam).X, Eps);
        Assert.Equal(4f, XY(cam).Y, Eps);
    }

    [Fact]
    public void ParentedCamera_WritesLocalPosition()
    {
        var scene = new Scene("Cam");
        var target = scene.CreateObject("Target");
        target.Transform!.Position = new Vector3(10, 4, 0);
        var rig = scene.CreateObject("Rig");
        rig.Transform!.Position = new Vector3(100, 0, 0);
        rig.Transform.Scale = new Vector3(2, 2, 1);
        var cam = scene.CreateObject("Camera", rig.Id);
        cam.AddComponent(new Camera());
        cam.AddComponent(new CameraFollow2D { Target = new EntityRef(target.Id), SmoothTime = 0 });
        var h = new GameplayHarness(scene);
        h.Frame();
        Assert.Equal(10f, XY(cam).X, Eps);
        Assert.Equal(4f, XY(cam).Y, Eps);
        Assert.Equal(-45f, cam.Transform!.Position.X, Eps);  // (10 - 100) / 2
        Assert.Equal(2f, cam.Transform.Position.Y, Eps);
    }

    [Fact]
    public void MissingTarget_StaysPut_AndWarnsOnce()
    {
        var scene = new Scene("Cam");
        var cam = scene.CreateObject("CamNoTarget-0b2");
        cam.Transform!.Position = new Vector3(3, 4, 0);
        cam.AddComponent(new Camera());
        cam.AddComponent(new CameraFollow2D { Target = new EntityRef("does-not-exist") });
        var h = new GameplayHarness(scene);
        var logs = GameplayPlatformerTests.CaptureLogs("CamNoTarget-0b2", () => h.Frame(5));
        Assert.Equal(new Vector2(3, 4), XY(cam));
        Assert.Single(logs, l => l.Contains("does-not-exist"));
    }

    [Fact]
    public void TargetDestroyedMidGame_StopsFollowing()
    {
        var (h, cam, target, _) = Setup(f => f.SmoothTime = 0);
        h.Frame();
        h.Scene.Remove(target.Id);
        h.Frame(2);
        Assert.Equal(new Vector2(10, 5), XY(cam));
    }

    // ---- parallax --------------------------------------------------------------------------------------------------

    [Fact]
    public void Parallax_Formula()
    {
        var o = new Vector2(1, 2);
        Assert.Equal(new Vector2(6, 2), Parallax2D.ComputePosition(o, Vector2.Zero, new Vector2(10, 4), new Vector2(0.5f, 1), 0));
        Assert.Equal(new Vector2(11, 6), Parallax2D.ComputePosition(o, Vector2.Zero, new Vector2(10, 4), Vector2.Zero, 0));    // fixed to camera
        Assert.Equal(o, Parallax2D.ComputePosition(o, Vector2.Zero, new Vector2(10, 4), Vector2.One, 0));                       // world object
        Assert.Equal(new Vector2(1, 2), Parallax2D.ComputePosition(o, new Vector2(10, 4), new Vector2(10, 4), new Vector2(0.3f, 0.3f), 0));
        Assert.Equal(new Vector2(-4, 2), Parallax2D.ComputePosition(o, Vector2.Zero, new Vector2(10, 0), new Vector2(1.5f, 1), 0)); // foreground
    }

    [Fact]
    public void Parallax_Wrap_StaysNearCamera_InWholeSteps()
    {
        for (float camX = -500; camX <= 500; camX += 37.3f)
        {
            var p = Parallax2D.ComputePosition(Vector2.Zero, Vector2.Zero, new Vector2(camX, 0), new Vector2(0.5f, 1), 20);
            Assert.True(MathF.Abs(camX - p.X) <= 10.0001f, $"cam {camX} layer {p.X}");
            var steps = (p.X - camX * 0.5f) / 20f;
            Assert.Equal(MathF.Round(steps), steps, 3);
        }
        Assert.Equal(Vector2.Zero, Parallax2D.ComputePosition(Vector2.Zero, Vector2.Zero, new Vector2(float.NaN, 0), Vector2.Zero, 20));
    }

    private static (GameplayHarness h, GameObject layer, GameObject cam, GameObject target) ParallaxScene(bool layerFirst)
    {
        var scene = new Scene("Parallax");
        GameObject? layer = null;
        if (layerFirst) layer = scene.CreateObject("Layer");
        var target = scene.CreateObject("Target");
        target.Transform!.Position = new Vector3(10, 0, 0);
        var cam = scene.CreateObject("Camera");
        cam.AddComponent(new Camera());
        cam.AddComponent(new CameraFollow2D { Target = new EntityRef(target.Id), SmoothTime = 0 });
        layer ??= scene.CreateObject("Layer");
        layer.AddComponent(new Parallax2D { ScrollFactor = new Vector2(0.5f, 0.5f) });
        return (new GameplayHarness(scene), layer, cam, target);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Parallax_UsesCameraFinalPosition_RegardlessOfOrder(bool layerFirst)
    {
        var (h, layer, cam, target) = ParallaxScene(layerFirst);
        h.Frame();
        // Camera authored at 0, snapped to 10 → layer moves half of that.
        Assert.Equal(10f, XY(cam).X, Eps);
        Assert.Equal(5f, XY(layer).X, Eps);
        Assert.Equal(Vector2.Zero, layer.GetComponent<Parallax2D>()!.CameraStart);

        target.Transform!.Position = new Vector3(30, 8, 0);
        h.Frame();                                       // same frame: no one-frame lag
        Assert.Equal(30f, XY(cam).X, Eps);
        Assert.Equal(15f, XY(layer).X, Eps);
        Assert.Equal(4f, XY(layer).Y, Eps);
    }

    [Fact]
    public void Parallax_EmptyCameraRef_UsesMainCamera_AndWorksWithoutFollow()
    {
        var scene = new Scene("P");
        var cam = scene.CreateObject("Cam");
        cam.Transform!.Position = new Vector3(2, 0, 0);
        cam.AddComponent(new Camera());
        var layer = scene.CreateObject("Layer");
        layer.Transform!.Position = new Vector3(1, 1, 3);
        var px = layer.AddComponent(new Parallax2D { ScrollFactor = new Vector2(0.25f, 0.25f) });
        var h = new GameplayHarness(scene);
        h.Frame();
        Assert.Same(cam, px.CameraObject);
        cam.Transform.Position = new Vector3(6, 4, 0);
        h.Frame();
        Assert.Equal(1f + 4 * 0.75f, XY(layer).X, Eps);
        Assert.Equal(1f + 4 * 0.75f, XY(layer).Y, Eps);
        Assert.Equal(3f, layer.Transform.Position.Z);
    }

    [Fact]
    public void Parallax_NoCamera_DoesNothing()
    {
        var scene = new Scene("P");
        var layer = scene.CreateObject("ParallaxNoCam-91d");
        layer.Transform!.Position = new Vector3(1, 2, 0);
        layer.AddComponent(new Parallax2D());
        var h = new GameplayHarness(scene);
        var logs = GameplayPlatformerTests.CaptureLogs("ParallaxNoCam-91d", () => h.Frame(3));
        Assert.Equal(new Vector2(1, 2), XY(layer));
        Assert.Single(logs);
    }
}

// ---- moving platform ------------------------------------------------------------------------------------------------

public class GameplayMovingPlatformTests
{
    private const float Tol = 0.02f;

    [Fact]
    public void PingPong_Timing_Transform()
    {
        var scene = new Scene("MP");
        var p = scene.CreateObject("Platform");
        p.Transform!.Position = new Vector3(1, 2, 0);
        var mp = p.AddComponent(new MovingPlatform2D { Travel = new Vector2(4, 0), Speed = 2, PauseTime = 0.5f, PingPong = true });
        var h = new GameplayHarness(scene);
        float X() => p.Transform.Position.X;

        h.Frame(60);                                     // t = 1.0 s: halfway
        Assert.Equal(3f, X(), Tol);
        Assert.Equal(1, mp.Direction);
        h.Frame(60);                                     // t = 2.0 s: at the end, pause starts
        Assert.Equal(5f, X(), Tol);
        h.Frame(20);                                     // t = 2.33 s: paused
        Assert.True(mp.IsPaused);
        Assert.Equal(5f, X(), Tol);
        Assert.Equal(-1, mp.Direction);
        h.Frame(40);                                     // t = 3.0 s: 0.5 s back
        Assert.Equal(4f, X(), Tol);
        h.Frame(60);                                     // t = 4.0 s
        Assert.Equal(2f, X(), Tol);
        h.Frame(30);                                     // t = 4.5 s: back at start, paused
        Assert.Equal(1f, X(), Tol);
        h.Frame(30);                                     // t = 5.0 s: pause over
        Assert.Equal(1, mp.Direction);
        h.Frame(30);                                     // t = 5.5 s
        Assert.Equal(2f, X(), Tol);
        Assert.Equal(2f, p.Transform.Position.Y);
    }

    [Fact]
    public void Kinematic_DrivesVelocity_WithPhysicsWorld()
    {
        var scene = new Scene("MP");
        var p = scene.CreateObject("Platform");
        var rb = p.AddComponent(new Rigidbody2D { BodyType = BodyType2D.Kinematic, GravityScale = 0 });
        var mp = p.AddComponent(new MovingPlatform2D { Travel = new Vector2(0, 3), Speed = 1.5f, PauseTime = 0 });
        var h = new GameplayHarness(scene, physics: true);
        h.Frame(30);
        Assert.Equal(1.5f, rb.Velocity.Y, 0.01f);
        Assert.Equal(0f, rb.Velocity.X, 0.01f);
        Assert.Equal(new Vector2(0, 1.5f), mp.Velocity, new Vector2ApproxComparer(0.01f));
        Assert.Equal(0.75f, p.Transform!.Position.Y, Tol);   // moved by the physics world, not the platform
        h.Frame(30);
        Assert.Equal(1.5f, p.Transform.Position.Y, Tol);
        h.Frame(120);                                    // t = 3 s: 2 s up, then 1 s down
        Assert.Equal(1.5f, p.Transform.Position.Y, Tol);
        Assert.True(rb.Velocity.Y < 0);
    }

    [Fact]
    public void NotPingPong_StopsAtEnd()
    {
        var scene = new Scene("MP");
        var p = scene.CreateObject("Platform");
        var mp = p.AddComponent(new MovingPlatform2D { Travel = new Vector2(-2, 0), Speed = 4, PingPong = false });
        var h = new GameplayHarness(scene);
        h.Frame(60);
        Assert.True(mp.IsFinished);
        Assert.Equal(-2f, p.Transform!.Position.X, Tol);
        Assert.Equal(Vector2.Zero, mp.Velocity);
        Assert.Equal(1f, mp.Progress);
    }

    [Fact]
    public void ZeroSpeedOrTravel_DoesNotMove()
    {
        var scene = new Scene("MP");
        var a = scene.CreateObject("A");
        a.AddComponent(new MovingPlatform2D { Speed = 0 });
        var b = scene.CreateObject("B");
        b.AddComponent(new MovingPlatform2D { Travel = Vector2.Zero });
        var c = scene.CreateObject("C");
        c.AddComponent(new MovingPlatform2D { Speed = float.NaN });
        new GameplayHarness(scene).Frame(30);
        Assert.Equal(Vector3.Zero, a.Transform!.Position);
        Assert.Equal(Vector3.Zero, b.Transform!.Position);
        Assert.Equal(Vector3.Zero, c.Transform!.Position);
    }

    private sealed class Vector2ApproxComparer(float eps) : IEqualityComparer<Vector2>
    {
        public bool Equals(Vector2 a, Vector2 b) => Vector2.Distance(a, b) <= eps;
        public int GetHashCode(Vector2 v) => 0;
    }
}

// ---- math, validation, serialization --------------------------------------------------------------------------------

public class GameplayValidationTests
{
    private static List<ValidationIssue> Validate(Scene scene)
    {
        var issues = new IssueList { CurrentFile = "Scenes/Test.scene.json" };
        GameplayValidation.Validate(scene, issues);
        return issues.Items.ToList();
    }

    [Fact]
    public void SmoothDamp_SnapsWithZeroTime_AndNeverOvershoots()
    {
        float v = 0;
        Assert.Equal(5f, GameplayMath.SmoothDamp(0, 5, ref v, 0, 0.016f));
        v = 0;
        float x = 0;
        for (int i = 0; i < 600; i++)
        {
            x = GameplayMath.SmoothDamp(x, 5, ref v, 0.3f, 1f / 60f);
            Assert.True(x <= 5f);
        }
        Assert.Equal(5f, x, 3);
        Assert.Equal(3f, GameplayMath.MoveTowards(0f, 3f, 10f));
        Assert.Equal(new Vector2(0.6f, 0.8f), GameplayMath.MoveTowards(Vector2.Zero, new Vector2(3, 4), 1));
    }

    [Fact]
    public void Platformer_MissingBodyAndCollider()
    {
        var scene = new Scene("V");
        var p = scene.CreateObject("Hero");
        p.AddComponent(new PlatformerController2D());
        var issues = Validate(scene);
        var a = Assertions.HasIssue(issues, GameplayIssueCodes.PlatformerMissingRigidbody);
        Assert.Equal(IssueSeverity.Warning, a.Severity);
        Assert.Equal("Scenes/Test.scene.json", a.File);
        Assert.Equal("objects[0].components[1]", a.JsonPath);
        Assert.Contains("Hero", a.Message);
        Assert.NotNull(a.Hint);
        Assertions.HasIssue(issues, GameplayIssueCodes.PlatformerMissingCollider);
    }

    [Fact]
    public void Platformer_KinematicBody_PointsAtBodyType()
    {
        var scene = new Scene("V");
        var p = scene.CreateObject("Hero");
        p.AddComponent(new Rigidbody2D { BodyType = BodyType2D.Kinematic });
        p.AddComponent(new BoxCollider2D());
        p.AddComponent(new PlatformerController2D());
        var i = Assertions.HasIssue(Validate(scene), GameplayIssueCodes.PlatformerBodyNotDynamic);
        Assert.Equal("objects[0].components[1].bodyType", i.JsonPath);
    }

    [Fact]
    public void TopDown_Gravity_Warns_OnlyWhenNonZero()
    {
        var scene = new Scene("V");
        var p = scene.CreateObject("Hero");
        var rb = p.AddComponent(new Rigidbody2D { GravityScale = 1 });
        p.AddComponent(new TopDownController2D());
        var i = Assertions.HasIssue(Validate(scene), GameplayIssueCodes.TopDownGravity);
        Assert.EndsWith(".gravityScale", i.JsonPath);
        rb.GravityScale = 0;
        Assert.Empty(Validate(scene));
    }

    [Fact]
    public void CameraFollow_Problems()
    {
        var scene = new Scene("V");
        var notCam = scene.CreateObject("NotACamera");
        notCam.AddComponent(new CameraFollow2D { UseBounds = true, BoundsMin = new Vector2(5, 0), BoundsMax = new Vector2(0, 5) });
        var issues = Validate(scene);
        Assertions.HasIssue(issues, GameplayIssueCodes.CameraFollowNotOnCamera);
        Assert.Equal("objects[0].components[1].target", Assertions.HasIssue(issues, GameplayIssueCodes.CameraFollowNoTarget).JsonPath);
        Assert.Equal("objects[0].components[1].boundsMin", Assertions.HasIssue(issues, GameplayIssueCodes.CameraFollowInvalidBounds).JsonPath);

        var scene2 = new Scene("V2");
        var cam = scene2.CreateObject("Cam");
        cam.AddComponent(new Camera());
        var child = scene2.CreateObject("Child", cam.Id);
        cam.AddComponent(new CameraFollow2D { Target = new EntityRef(child.Id) });
        Assertions.HasIssue(Validate(scene2), GameplayIssueCodes.CameraFollowTargetIsSelfOrChild);
    }

    [Fact]
    public void Parallax_Problems()
    {
        var scene = new Scene("V");
        var cam = scene.CreateObject("Cam");
        cam.AddComponent(new Camera());
        var under = scene.CreateObject("Under", cam.Id);
        under.AddComponent(new Parallax2D());
        var wrong = scene.CreateObject("Wrong");
        wrong.AddComponent(new Parallax2D { Camera = new EntityRef(under.Id) });
        var issues = Validate(scene);
        Assert.Equal("objects[1].parent", Assertions.HasIssue(issues, GameplayIssueCodes.ParallaxUnderCamera).JsonPath);
        Assert.Equal("objects[2].components[1].camera", Assertions.HasIssue(issues, GameplayIssueCodes.ParallaxCameraInvalid).JsonPath);

        var noCam = new Scene("V2");
        noCam.CreateObject("Layer").AddComponent(new Parallax2D());
        Assertions.HasIssue(Validate(noCam), GameplayIssueCodes.ParallaxCameraInvalid);
    }

    [Fact]
    public void MovingPlatform_AndConflicts_AndClips()
    {
        var scene = new Scene("V");
        var p = scene.CreateObject("Lift");
        p.AddComponent(new Rigidbody2D { BodyType = BodyType2D.Dynamic, GravityScale = 0 });
        p.AddComponent(new BoxCollider2D());
        p.AddComponent(new MovingPlatform2D { Travel = Vector2.Zero });
        p.AddComponent(new TopDownController2D { IdleClip = new AssetRef("idle") });
        var issues = Validate(scene);
        Assertions.HasIssue(issues, GameplayIssueCodes.MovingPlatformBodyNotKinematic);
        Assert.EndsWith(".travel", Assertions.HasIssue(issues, GameplayIssueCodes.MovingPlatformNoMovement).JsonPath);
        Assertions.HasIssue(issues, GameplayIssueCodes.ConflictingMovers);
        Assertions.HasIssue(issues, GameplayIssueCodes.ClipsWithoutAnimationPlayer);
    }

    [Fact]
    public void CorrectSetup_HasNoIssues()
    {
        var scene = new Scene("V");
        var player = scene.CreateObject("Player");
        player.AddComponent(new Rigidbody2D());
        player.AddComponent(new BoxCollider2D());
        player.AddComponent(new GameplayFakeAnimator());
        player.AddComponent(new PlatformerController2D { IdleClip = new AssetRef("idle") });
        var cam = scene.CreateObject("Cam");
        cam.AddComponent(new Camera());
        cam.AddComponent(new CameraFollow2D { Target = new EntityRef(player.Id), UseBounds = true });
        scene.CreateObject("Bg").AddComponent(new Parallax2D());
        var lift = scene.CreateObject("Lift");
        lift.AddComponent(new Rigidbody2D { BodyType = BodyType2D.Kinematic });
        lift.AddComponent(new BoxCollider2D());
        lift.AddComponent(new MovingPlatform2D());
        Assert.Empty(Validate(scene));
    }

    [Fact]
    public void Registry_DescribesAllComponents_WithRanges()
    {
        GameplayComponents.RegisterAll(ComponentRegistry.Default);
        GameplayComponents.RegisterAll(ComponentRegistry.Default);   // idempotent
        foreach (var name in new[] { "PlatformerController2D", "TopDownController2D", "CameraFollow2D", "Parallax2D", "MovingPlatform2D" })
        {
            var d = ComponentRegistry.Default.Get(name);
            Assert.NotNull(d);
            Assert.Equal("Gameplay", d!.Category);
            Assert.All(d.Properties, p => Assert.False(string.IsNullOrWhiteSpace(p.Description)));
        }
        var pc = ComponentRegistry.Default.Get("PlatformerController2D")!;
        Assert.Equal(1.0, pc.FindProperty("airControl")!.Max!.Value);
        Assert.Equal(AssetManagement.AssetType.AnimationClip, pc.FindProperty("idleClip")!.AssetType);
        Assert.Null(pc.FindProperty("isGrounded"));                  // runtime state is not serialized
        Assert.Null(pc.FindProperty("jumpCount"));
    }

    [Fact]
    public void Serialization_RoundTrips()
    {
        GameplayComponents.RegisterAll(ComponentRegistry.Default);
        var scene = new Scene("RT", "rt");
        var player = scene.CreateObject("Player");
        player.AddComponent(new PlatformerController2D { MoveSpeed = 8, AirJumps = 2, JumpAction = "Hop", FallClip = new AssetRef("fall") });
        player.AddComponent(new TopDownController2D { NormalizeDiagonal = false });
        var cam = scene.CreateObject("Cam");
        cam.AddComponent(new CameraFollow2D { Target = new EntityRef(player.Id), DeadZone = new Vector2(1, 2), UseBounds = true });
        cam.AddComponent(new Parallax2D { ScrollFactor = new Vector2(0.1f, 0.2f), RepeatWidth = 12 });
        cam.AddComponent(new MovingPlatform2D { Travel = new Vector2(0, 5), PingPong = false });
        var ser = new SceneSerializer();
        var json = ser.Serialize(scene);
        var issues = new IssueList();
        var back = ser.Deserialize(json, issues);
        Assertions.NoErrors(issues.Items);
        Assert.NotNull(back);
        var bp = back!.Find(player.Id)!;
        var pc = bp.GetComponent<PlatformerController2D>()!;
        Assert.Equal(8f, pc.MoveSpeed);
        Assert.Equal(2, pc.AirJumps);
        Assert.Equal("Hop", pc.JumpAction);
        Assert.Equal("fall", pc.FallClip.Id);
        Assert.False(bp.GetComponent<TopDownController2D>()!.NormalizeDiagonal);
        var bc = back.Find(cam.Id)!;
        Assert.Equal(new Vector2(1, 2), bc.GetComponent<CameraFollow2D>()!.DeadZone);
        Assert.Equal(player.Id, bc.GetComponent<CameraFollow2D>()!.Target.Id);
        Assert.Equal(12f, bc.GetComponent<Parallax2D>()!.RepeatWidth);
        Assert.False(bc.GetComponent<MovingPlatform2D>()!.PingPong);
        Assert.Equal(json, ser.Serialize(back));
    }

    [Fact]
    public void DocExample_LoadsAndValidates()
    {
        GameplayComponents.RegisterAll(ComponentRegistry.Default);
        var doc = File.ReadAllText(Path.Combine(Assertions.RepoRoot(), "docs", "ai", "GAMEPLAY_COMPONENTS.md"));
        var m = Regex.Match(doc, "```json\\s*\\n(\\{\\s*\\n\\s*\"formatVersion\".*?)\\n```", RegexOptions.Singleline);
        Assert.True(m.Success, "complete scene example not found in GAMEPLAY_COMPONENTS.md");
        var issues = new IssueList();
        var scene = new SceneSerializer().Deserialize(m.Groups[1].Value, issues);
        Assertions.NoErrors(issues.Items);
        Assert.NotNull(scene);
        Assert.NotNull(scene!.Find("player")!.GetComponent<PlatformerController2D>());
        Assert.Equal("player", scene.Find("main-camera")!.GetComponent<CameraFollow2D>()!.Target.Id);

        var v = new IssueList();
        GameplayValidation.Validate(scene, v);
        // The example uses clips without a SpriteAnimator (documented); nothing else may be reported.
        Assert.All(v.Items, i => Assert.Equal(GameplayIssueCodes.ClipsWithoutAnimationPlayer, i.Code));

        // And it actually plays: the camera snaps to the player, the platform moves.
        var h = new GameplayHarness(scene, physics: true);
        h.Frame(30);
        Assert.Equal(0f, GameplayMath.GetWorldPosition2D(scene.Find("main-camera")!).X, 0.5f);
        Assert.True(scene.Find("lift")!.Transform!.Position.Y > -1f);
    }
}
