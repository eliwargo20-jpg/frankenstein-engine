using System.Diagnostics;
using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>Shared helpers for the 2D physics tests.</summary>
internal static class Phys
{
    public const float Dt = 1f / 60f;
    public static readonly Vector2 G = new(0, -20);

    public static GameObject Box(Scene s, string name, Vector2 pos, Vector2 size, BodyType2D? body = null,
        bool trigger = false, float friction = 0.2f, float bounce = 0, int layer = 0, string? parent = null)
    {
        var o = s.CreateObject(name, parent);
        o.Transform!.Position = new Vector3(pos, 0);
        if (body is { } t) o.AddComponent(new Rigidbody2D { BodyType = t });
        o.AddComponent(new BoxCollider2D { Size = size, IsTrigger = trigger, Friction = friction, Bounciness = bounce, Layer = layer });
        return o;
    }

    public static GameObject Circle(Scene s, string name, Vector2 pos, float radius, BodyType2D? body = null,
        bool trigger = false, float friction = 0.2f, float bounce = 0, int layer = 0)
    {
        var o = s.CreateObject(name);
        o.Transform!.Position = new Vector3(pos, 0);
        if (body is { } t) o.AddComponent(new Rigidbody2D { BodyType = t });
        o.AddComponent(new CircleCollider2D { Radius = radius, IsTrigger = trigger, Friction = friction, Bounciness = bounce, Layer = layer });
        return o;
    }

    public static GameObject Ground(Scene s, float width = 40, float friction = 0.2f) =>
        Box(s, "Ground", new Vector2(0, 0), new Vector2(width, 1), friction: friction); // top surface at y = 0.5

    public static Rigidbody2D Rb(GameObject o) => o.GetComponent<Rigidbody2D>()!;
    public static Vector2 Pos(GameObject o) => new(o.Transform!.Position.X, o.Transform.Position.Y);

    public static void Run(PhysicsWorld2D w, int steps, Action? beforeStep = null)
    {
        for (int i = 0; i < steps; i++)
        {
            beforeStep?.Invoke();
            w.Step(Dt);
        }
    }
}

/// <summary>Records every physics callback it receives.</summary>
internal sealed class Physics2DRecorder : Component
{
    public readonly List<string> Events = new();
    public readonly List<Collision2D> Infos = new();
    public Action<Collision2D>? OnEnter;

    private void Rec(string kind, Collision2D c)
    {
        Events.Add($"{kind}:{c.Other.Name}");
        Infos.Add(c);
    }

    public override void OnCollisionEnter2D(Collision2D c) { Rec("CollisionEnter", c); OnEnter?.Invoke(c); }
    public override void OnCollisionStay2D(Collision2D c) => Rec("CollisionStay", c);
    public override void OnCollisionExit2D(Collision2D c) => Rec("CollisionExit", c);
    public override void OnTriggerEnter2D(Collision2D c) { Rec("TriggerEnter", c); OnEnter?.Invoke(c); }
    public override void OnTriggerStay2D(Collision2D c) => Rec("TriggerStay", c);
    public override void OnTriggerExit2D(Collision2D c) => Rec("TriggerExit", c);

    public int Count(string prefix) => Events.Count(e => e.StartsWith(prefix, StringComparison.Ordinal));
}

internal sealed class Physics2DThrowingListener : Component
{
    public override void OnCollisionEnter2D(Collision2D c) => throw new InvalidOperationException("boom");
}

/// <summary>A tilemap-like static collider provider: a row of 1x1 cells.</summary>
internal sealed class Physics2DRowProvider : Component, IStaticColliderProvider2D
{
    public int Calls;
    public int From = -10, To = 10;
    public float Y;

    public void GetStaticColliders(Scene scene, List<StaticCollider2D> output)
    {
        Calls++;
        for (int x = From; x <= To; x++) output.Add(new StaticCollider2D(new Vector2(x, Y), Vector2.One, this));
    }
}

internal sealed class Physics2DBrokenProvider : Component, IStaticColliderProvider2D
{
    public void GetStaticColliders(Scene scene, List<StaticCollider2D> output) => throw new InvalidOperationException("provider failed");
}

[Collection(MeasuresTime.Name)]
public class Physics2DWorldTests
{
    // ------------------------------------------------------------------------------------------------ resting / stacking

    [Fact]
    public void FallingBox_LandsOnGround_AndRestsAtExactHeight_WithoutJitter()
    {
        var s = new Scene();
        Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 5), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);

        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < 300; i++)
        {
            w.Step(Phys.Dt);
            if (i >= 150)
            {
                minY = MathF.Min(minY, Phys.Pos(box).Y);
                maxY = MathF.Max(maxY, Phys.Pos(box).Y);
            }
        }
        Assert.InRange(Phys.Pos(box).Y, 0.999f, 1.001f);
        Assert.True(maxY - minY < 1e-4f, $"jitter {maxY - minY}");
        Assert.Equal(0f, Phys.Pos(box).X, 4);
        Assert.InRange(Phys.Rb(box).Velocity.Y, -0.5f, 0.01f);
    }

    [Fact]
    public void Grounded_IsFalseInAir_TrueOnGround_WithUpNormal()
    {
        var s = new Scene();
        Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 3), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        Assert.False(Phys.Rb(box).IsGrounded);
        Assert.Equal(Vector2.Zero, Phys.Rb(box).GroundNormal);
        Phys.Run(w, 120);
        Assert.True(Phys.Rb(box).IsGrounded);
        Assert.Equal(new Vector2(0, 1), Phys.Rb(box).GroundNormal);

        // Jump: grounded flag resets once the body leaves the ground.
        Phys.Rb(box).Velocity = new Vector2(0, 10);
        w.Step(Phys.Dt);
        Assert.False(Phys.Rb(box).IsGrounded);
    }

    [Fact]
    public void Circle_RestsOnBox_AtRadiusHeight()
    {
        var s = new Scene();
        Phys.Ground(s);
        var ball = Phys.Circle(s, "Ball", new Vector2(1, 4), 0.5f, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 240);
        Assert.InRange(Phys.Pos(ball).Y, 0.995f, 1.005f);
        Assert.InRange(Phys.Pos(ball).X, 0.99f, 1.01f);
        Assert.True(Phys.Rb(ball).IsGrounded);
    }

    [Fact]
    public void Circle_RestsOnTopOfStaticCircle()
    {
        var s = new Scene();
        Phys.Circle(s, "Post", new Vector2(0, 0), 1f);
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 4), 0.5f, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 200);
        Assert.InRange(Phys.Pos(ball).Y, 1.49f, 1.51f);
    }

    [Fact]
    public void Box_RestsOnStaticCircle_AndBoxCircleContactWorks()
    {
        var s = new Scene();
        Phys.Circle(s, "Bumper", new Vector2(0, 0), 1f);
        var box = Phys.Box(s, "Box", new Vector2(0, 4), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 200);
        Assert.InRange(Phys.Pos(box).Y, 1.45f, 1.52f); // bottom face resting on top of the circle
    }

    [Fact]
    public void StackedBoxes_RestWithoutSinking()
    {
        var s = new Scene();
        Phys.Ground(s);
        var bottom = Phys.Box(s, "Bottom", new Vector2(0, 1.2f), Vector2.One, BodyType2D.Dynamic);
        var top = Phys.Box(s, "Top", new Vector2(0, 2.6f), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 300);
        Assert.InRange(Phys.Pos(bottom).Y, 0.99f, 1.01f);
        Assert.InRange(Phys.Pos(top).Y, 1.97f, 2.01f);
        Assert.True(Phys.Rb(top).IsGrounded);
    }

    [Fact]
    public void Ceiling_StopsUpwardMotion_WithoutGrounding()
    {
        var s = new Scene();
        Phys.Box(s, "Ceiling", new Vector2(0, 5), new Vector2(10, 1));
        var box = Phys.Box(s, "Box", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(box).GravityScale = 0;
        Phys.Rb(box).Velocity = new Vector2(0, 10);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.InRange(Phys.Pos(box).Y, 3.999f, 4.001f);
        Assert.Equal(0f, Phys.Rb(box).Velocity.Y, 4);
        Assert.False(Phys.Rb(box).IsGrounded);
    }

    // ------------------------------------------------------------------------------------------------ platformer feel

    [Fact]
    public void SlidingAcrossTileSeams_NeverSnags()
    {
        var s = new Scene();
        for (int x = -2; x <= 20; x++) Phys.Box(s, $"Tile{x}", new Vector2(x, 0), Vector2.One, friction: 0);
        var player = Phys.Box(s, "Player", new Vector2(0, 0.9f), new Vector2(0.8f, 0.8f), BodyType2D.Dynamic, friction: 0);
        var rb = Phys.Rb(player);
        var w = new PhysicsWorld2D(s, Phys.G);
        float minY = float.MaxValue, maxY = float.MinValue;
        Phys.Run(w, 120, () =>
        {
            rb.Velocity = new Vector2(5, rb.Velocity.Y);
            minY = MathF.Min(minY, Phys.Pos(player).Y);
            maxY = MathF.Max(maxY, Phys.Pos(player).Y);
        });
        Assert.InRange(Phys.Pos(player).X, 9.9f, 10.1f);
        Assert.True(maxY - minY < 1e-3f, $"vertical wobble {maxY - minY}");
        Assert.True(rb.IsGrounded);
    }

    [Fact]
    public void CircleRollingAcrossTileSeams_NeverSnags()
    {
        var s = new Scene();
        for (int x = -2; x <= 20; x++) Phys.Box(s, $"Tile{x}", new Vector2(x, 0), Vector2.One, friction: 0);
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 1f), 0.5f, BodyType2D.Dynamic, friction: 0);
        var rb = Phys.Rb(ball);
        rb.Velocity = new Vector2(5, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.InRange(Phys.Pos(ball).X, 9.8f, 10.1f);
        Assert.InRange(rb.Velocity.X, 4.99f, 5.01f);
    }

    [Fact]
    public void Friction_SlowsSlidingBody_AndZeroFrictionKeepsSpeed()
    {
        var s = new Scene();
        Phys.Ground(s, friction: 0.5f);
        var rough = Phys.Box(s, "Rough", new Vector2(-10, 1), Vector2.One, BodyType2D.Dynamic, friction: 0.5f);
        Phys.Rb(rough).Velocity = new Vector2(5, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 15);
        Assert.InRange(Phys.Rb(rough).Velocity.X, 0.5f, 4.5f); // decelerating, not stopped instantly
        Phys.Run(w, 60);
        Assert.Equal(0f, Phys.Rb(rough).Velocity.X, 3);
        Assert.InRange(Phys.Pos(rough).X, -10 + 1.0f, -10 + 1.6f); // ~v²/(2·μ·g) = 1.25

        var s2 = new Scene();
        Phys.Ground(s2, friction: 0f);
        var ice = Phys.Box(s2, "Ice", new Vector2(-10, 1), Vector2.One, BodyType2D.Dynamic, friction: 0f);
        Phys.Rb(ice).Velocity = new Vector2(5, 0);
        var w2 = new PhysicsWorld2D(s2, Phys.G);
        Phys.Run(w2, 60);
        Assert.Equal(5f, Phys.Rb(ice).Velocity.X, 3);
    }

    [Fact]
    public void ControllerSettingVelocityEachStep_StillMovesOnHighFrictionGround()
    {
        var s = new Scene();
        Phys.Ground(s, friction: 1f);
        var player = Phys.Box(s, "Player", new Vector2(0, 1), Vector2.One, BodyType2D.Dynamic, friction: 1f);
        var rb = Phys.Rb(player);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60, () => rb.Velocity = new Vector2(5, rb.Velocity.Y));
        Assert.InRange(Phys.Pos(player).X, 4.5f, 5.1f);
    }

    [Fact]
    public void PressingIntoWall_DoesNotStickByDefault()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(2, 5), new Vector2(1, 20), friction: 1f);
        var player = Phys.Box(s, "Player", new Vector2(1, 8), Vector2.One, BodyType2D.Dynamic, friction: 1f);
        var rb = Phys.Rb(player);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30, () => rb.Velocity = new Vector2(5, rb.Velocity.Y));
        Assert.InRange(Phys.Pos(player).X, 0.999f, 1.001f);
        Assert.True(rb.Velocity.Y < -9f, $"fell at {rb.Velocity.Y}"); // free fall, no wall friction
    }

    [Fact]
    public void Bounciness_BouncesBack_AndZeroBouncinessSettles()
    {
        var s = new Scene();
        Phys.Ground(s);
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 5), 0.5f, BodyType2D.Dynamic, bounce: 1f);
        var w = new PhysicsWorld2D(s, Phys.G);
        bool hitGround = false;
        float peakAfter = 0;
        for (int i = 0; i < 120; i++)
        {
            w.Step(Phys.Dt);
            if (Phys.Pos(ball).Y < 1.05f) hitGround = true;
            else if (hitGround) peakAfter = MathF.Max(peakAfter, Phys.Pos(ball).Y);
        }
        Assert.True(hitGround);
        Assert.True(peakAfter > 4f, $"peak after bounce {peakAfter}");

        var s2 = new Scene();
        Phys.Ground(s2);
        var dead = Phys.Box(s2, "Dead", new Vector2(0, 5), Vector2.One, BodyType2D.Dynamic);
        var w2 = new PhysicsWorld2D(s2, Phys.G);
        bool landed = false;
        for (int i = 0; i < 120; i++)
        {
            w2.Step(Phys.Dt);
            if (Phys.Pos(dead).Y < 1.01f) landed = true;
            if (landed) Assert.True(Phys.Pos(dead).Y < 1.01f);
        }
        Assert.True(landed);
    }

    [Fact]
    public void BouncyBox_ReflectsOffWall()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(5, 0), new Vector2(1, 10), bounce: 1f);
        var box = Phys.Box(s, "Box", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic, bounce: 1f);
        Phys.Rb(box).GravityScale = 0;
        Phys.Rb(box).Velocity = new Vector2(6, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.Equal(-6f, Phys.Rb(box).Velocity.X, 3);
        Assert.True(Phys.Pos(box).X < 4f);
    }

    // ------------------------------------------------------------------------------------------------ dynamic vs dynamic

    [Fact]
    public void DynamicBodies_PushEachOther_ConservingMomentum()
    {
        var s = new Scene();
        var a = Phys.Box(s, "A", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        var b = Phys.Box(s, "B", new Vector2(3, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(a).GravityScale = 0;
        Phys.Rb(b).GravityScale = 0;
        Phys.Rb(a).Velocity = new Vector2(5, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        var va = Phys.Rb(a).Velocity.X;
        var vb = Phys.Rb(b).Velocity.X;
        Assert.InRange(vb, 2.3f, 2.7f);
        Assert.InRange(va, 2.3f, 2.7f);
        Assert.InRange(va + vb, 4.9f, 5.1f);
        Assert.True(Phys.Pos(b).X > 3.5f);
        Assert.True(Phys.Pos(b).X - Phys.Pos(a).X > 0.98f, "bodies should not overlap");
    }

    [Fact]
    public void HeavyBody_PushesLightBodyHarder()
    {
        var s = new Scene();
        var a = Phys.Box(s, "Heavy", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        var b = Phys.Box(s, "Light", new Vector2(3, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(a).Mass = 3;
        Phys.Rb(a).GravityScale = 0;
        Phys.Rb(b).GravityScale = 0;
        Phys.Rb(a).Velocity = new Vector2(4, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.InRange(Phys.Rb(b).Velocity.X, 2.8f, 3.2f); // 3·4 / (3+1)
    }

    [Fact]
    public void DynamicPushedIntoWall_DoesNotPassThroughIt()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(3, 0), new Vector2(1, 10));
        var pusher = Phys.Box(s, "Pusher", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        var crate = Phys.Box(s, "Crate", new Vector2(1.5f, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(pusher).GravityScale = 0;
        Phys.Rb(crate).GravityScale = 0;
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120, () => Phys.Rb(pusher).Velocity = new Vector2(8, 0));
        Assert.True(Phys.Pos(crate).X <= 2.0f + 0.01f, $"crate at {Phys.Pos(crate).X}");
        Assert.True(Phys.Pos(pusher).X <= 1.0f + 0.02f, $"pusher at {Phys.Pos(pusher).X}");
    }

    [Fact]
    public void Circles_CollideWithEachOther()
    {
        var s = new Scene();
        var a = Phys.Circle(s, "A", new Vector2(0, 0), 0.5f, BodyType2D.Dynamic);
        var b = Phys.Circle(s, "B", new Vector2(3, 0), 0.5f, BodyType2D.Dynamic);
        Phys.Rb(a).GravityScale = 0;
        Phys.Rb(b).GravityScale = 0;
        Phys.Rb(a).Velocity = new Vector2(5, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.True(Phys.Rb(b).Velocity.X > 2f);
        Assert.True(Vector2.Distance(Phys.Pos(a), Phys.Pos(b)) > 0.98f);
    }

    // ------------------------------------------------------------------------------------------------ tunnelling

    [Fact]
    public void FastBox_DoesNotTunnelThroughThinWall()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(5, 0), new Vector2(0.1f, 10));
        var bullet = Phys.Box(s, "Bullet", new Vector2(0, 0), new Vector2(0.5f, 0.5f), BodyType2D.Dynamic);
        Phys.Rb(bullet).GravityScale = 0;
        Phys.Rb(bullet).Velocity = new Vector2(600, 0); // 10 units per step
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 10);
        Assert.InRange(Phys.Pos(bullet).X, 4.69f, 4.71f);
    }

    [Fact]
    public void FastCircle_DoesNotTunnelThroughThinWall()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(5, 0), new Vector2(0.1f, 10));
        var bullet = Phys.Circle(s, "Bullet", new Vector2(0, 0), 0.25f, BodyType2D.Dynamic);
        Phys.Rb(bullet).GravityScale = 0;
        Phys.Rb(bullet).Velocity = new Vector2(600, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 10);
        Assert.True(Phys.Pos(bullet).X < 4.951f, $"bullet at {Phys.Pos(bullet).X}");
    }

    [Fact]
    public void ContinuousTinyCircle_DoesNotTunnelThroughVeryThinWall()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(5, 0), new Vector2(0.05f, 10));
        var bullet = Phys.Circle(s, "Bullet", new Vector2(0, 0), 0.1f, BodyType2D.Dynamic);
        Phys.Rb(bullet).GravityScale = 0;
        Phys.Rb(bullet).Continuous = true;
        Phys.Rb(bullet).Velocity = new Vector2(300, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 10);
        Assert.True(Phys.Pos(bullet).X < 4.976f, $"bullet at {Phys.Pos(bullet).X}");
    }

    [Fact]
    public void FastFallingBox_LandsOnThinPlatform()
    {
        var s = new Scene();
        Phys.Box(s, "Platform", new Vector2(0, 0), new Vector2(4, 0.1f));
        var box = Phys.Box(s, "Box", new Vector2(0, 50), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(box).Velocity = new Vector2(0, -900);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 20);
        Assert.InRange(Phys.Pos(box).Y, 0.549f, 0.551f);
    }

    // ------------------------------------------------------------------------------------------------ callbacks

    [Fact]
    public void CollisionCallbacks_FireOnBothObjects_WithNormalsPointingFromOtherToThis()
    {
        var s = new Scene();
        var ground = Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 2), Vector2.One, BodyType2D.Dynamic);
        var gRec = ground.AddComponent(new Physics2DRecorder());
        var bRec = box.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);

        Assert.Equal("CollisionEnter:Ground", bRec.Events[0]);
        Assert.Equal("CollisionEnter:Box", gRec.Events[0]);
        Assert.Equal(1, bRec.Count("CollisionEnter"));
        Assert.True(bRec.Count("CollisionStay") > 50);
        Assert.Equal(0, bRec.Count("CollisionExit"));
        Assert.Equal(0, bRec.Count("Trigger"));

        var bi = bRec.Infos[0];
        Assert.Equal(new Vector2(0, 1), bi.Normal);
        Assert.Same(ground, bi.Other);
        Assert.Same(ground.GetComponent<BoxCollider2D>(), bi.OtherCollider);
        Assert.Same(box.GetComponent<BoxCollider2D>(), bi.ThisCollider);
        Assert.False(bi.IsTrigger);
        Assert.True(bi.RelativeVelocity.Y < -1f);
        Assert.InRange(bi.Point.Y, 0.49f, 0.51f);

        var gi = gRec.Infos[0];
        Assert.Equal(new Vector2(0, -1), gi.Normal);
        Assert.Same(box, gi.Other);
        Assert.True(gi.RelativeVelocity.Y > 1f);
    }

    [Fact]
    public void CollisionWithWall_HasHorizontalNormal()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(3, 0), new Vector2(1, 10));
        var box = Phys.Box(s, "Box", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(box).GravityScale = 0;
        Phys.Rb(box).Velocity = new Vector2(5, 0);
        var rec = box.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.Equal(new Vector2(-1, 0), rec.Infos.First(i => i.Other.Name == "Wall").Normal);
    }

    [Fact]
    public void Triggers_FireEnterStayExit_InOrder_OnBothObjects_WithoutBlocking()
    {
        var s = new Scene();
        var zone = Phys.Box(s, "Zone", new Vector2(5, 0), new Vector2(2, 2), trigger: true);
        var body = Phys.Box(s, "Body", new Vector2(0, 0), new Vector2(0.5f, 0.5f), BodyType2D.Dynamic);
        Phys.Rb(body).GravityScale = 0;
        Phys.Rb(body).Velocity = new Vector2(6, 0);
        var zRec = zone.AddComponent(new Physics2DRecorder());
        var bRec = body.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);

        Assert.True(Phys.Pos(body).X > 11f, "triggers must not block movement");
        foreach (var (rec, other) in new[] { (bRec, "Zone"), (zRec, "Body") })
        {
            Assert.Equal($"TriggerEnter:{other}", rec.Events[0]);
            Assert.Equal($"TriggerExit:{other}", rec.Events[^1]);
            Assert.Equal(1, rec.Count("TriggerEnter"));
            Assert.Equal(1, rec.Count("TriggerExit"));
            Assert.True(rec.Count("TriggerStay") >= 15);
            Assert.All(rec.Events.Skip(1).Take(rec.Events.Count - 2), e => Assert.StartsWith("TriggerStay", e));
            Assert.Equal(0, rec.Count("Collision"));
            Assert.True(rec.Infos[0].IsTrigger);
        }
    }

    [Fact]
    public void Triggers_DetectStaticKinematicAndDynamic_ButNeverStaticVsStatic()
    {
        var s = new Scene();
        var zone = Phys.Box(s, "Zone", new Vector2(0, 0), new Vector2(4, 4), trigger: true);
        Phys.Box(s, "StaticWall", new Vector2(0, 0), Vector2.One); // static overlapping a static trigger: no event
        var kin = Phys.Box(s, "Kin", new Vector2(1, 1), new Vector2(0.5f, 0.5f), BodyType2D.Kinematic);
        var dyn = Phys.Box(s, "Dyn", new Vector2(-1, 1), new Vector2(0.5f, 0.5f), BodyType2D.Dynamic);
        Phys.Rb(dyn).GravityScale = 0;
        var rec = zone.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        Assert.Contains("TriggerEnter:Kin", rec.Events);
        Assert.Contains("TriggerEnter:Dyn", rec.Events);
        Assert.DoesNotContain("TriggerEnter:StaticWall", rec.Events);

        // A kinematic trigger does detect static geometry.
        var s2 = new Scene();
        Phys.Box(s2, "Wall", new Vector2(0, 0), Vector2.One);
        var sensor = Phys.Box(s2, "Sensor", new Vector2(0.5f, 0), Vector2.One, BodyType2D.Kinematic, trigger: true);
        var r2 = sensor.AddComponent(new Physics2DRecorder());
        new PhysicsWorld2D(s2, Phys.G).Step(Phys.Dt);
        Assert.Equal(new[] { "TriggerEnter:Wall" }, r2.Events);
    }

    [Fact]
    public void RemovingObjectDuringContact_FiresExitOnTheRemainingObject()
    {
        var s = new Scene();
        var ground = Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 1), Vector2.One, BodyType2D.Dynamic);
        var gRec = ground.AddComponent(new Physics2DRecorder());
        var bRec = box.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 5);
        Assert.Equal(1, bRec.Count("CollisionEnter"));

        s.Remove(ground.Id);
        int before = gRec.Events.Count;
        w.Step(Phys.Dt);
        Assert.Equal("CollisionExit:Ground", bRec.Events[^1]);
        Assert.Equal(before, gRec.Events.Count); // removed objects get no callbacks
        Phys.Run(w, 10);
        Assert.True(Phys.Pos(box).Y < 0.9f, "box falls once the ground is gone");
    }

    [Fact]
    public void DeactivatingObjectDuringContact_FiresExit()
    {
        var s = new Scene();
        var ground = Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 1), Vector2.One, BodyType2D.Dynamic);
        var bRec = box.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 5);
        box.Active = false;
        w.Step(Phys.Dt);
        // The box is inactive: it doesn't receive callbacks and isn't simulated.
        Assert.DoesNotContain("CollisionExit:Ground", bRec.Events);
        var y = Phys.Pos(box).Y;
        Phys.Run(w, 10);
        Assert.Equal(y, Phys.Pos(box).Y);

        // Deactivating the other object makes the box receive Exit.
        box.Active = true;
        var gRec = ground.AddComponent(new Physics2DRecorder());
        Phys.Run(w, 3);
        ground.Active = false;
        w.Step(Phys.Dt);
        Assert.Equal("CollisionExit:Ground", bRec.Events[^1]);
    }

    [Fact]
    public void CallbacksMayDestroyObjects_AndExceptionsAreContained()
    {
        var s = new Scene();
        var zone = Phys.Box(s, "Coin", new Vector2(2, 0), Vector2.One, trigger: true);
        var player = Phys.Box(s, "Player", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(player).GravityScale = 0;
        Phys.Rb(player).Velocity = new Vector2(5, 0);
        var zRec = zone.AddComponent(new Physics2DRecorder());
        zRec.OnEnter = c => s.Remove(zone.Id); // coin collects itself
        var pRec = player.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        Assert.Null(s.Find(zone.Id));
        Assert.Equal(1, pRec.Count("TriggerEnter"));
        Assert.Equal(1, pRec.Count("TriggerExit")); // the removed coin's pair ends

        // A throwing listener does not stop other listeners or the simulation.
        var s2 = new Scene();
        Phys.Ground(s2);
        var box = Phys.Box(s2, "Box", new Vector2(0, 2), Vector2.One, BodyType2D.Dynamic);
        box.AddComponent(new Physics2DThrowingListener());
        var rec = box.AddComponent(new Physics2DRecorder());
        var w2 = new PhysicsWorld2D(s2, Phys.G);
        Phys.Run(w2, 60);
        Assert.Equal(1, rec.Count("CollisionEnter"));
        Assert.InRange(Phys.Pos(box).Y, 0.99f, 1.01f);
    }

    [Fact]
    public void ReentrantStepFromCallback_IsIgnored()
    {
        var s = new Scene();
        Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 1.5f), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        var rec = box.AddComponent(new Physics2DRecorder());
        rec.OnEnter = _ => w.Step(Phys.Dt); // nested step from a callback: ignored
        Phys.Run(w, 60);
        Assert.Equal(60, w.StepCount);
        Assert.Equal(1, rec.Count("CollisionEnter"));
        Assert.InRange(Phys.Pos(box).Y, 0.99f, 1.01f);
    }

    // ------------------------------------------------------------------------------------------------ queries

    [Fact]
    public void Raycast_ReturnsClosestHit_WithDistanceNormalAndPoint()
    {
        var s = new Scene();
        var near = Phys.Box(s, "Near", new Vector2(5, 0), Vector2.One);
        Phys.Box(s, "Far", new Vector2(9, 0), Vector2.One);
        var w = new PhysicsWorld2D(s, Phys.G);
        var hit = w.Raycast(Vector2.Zero, new Vector2(2, 0), 100);
        Assert.NotNull(hit);
        Assert.Same(near, hit!.Value.Object);
        Assert.Same(near.GetComponent<BoxCollider2D>(), hit.Value.Collider);
        Assert.Equal(4.5f, hit.Value.Distance, 4);
        Assert.Equal(new Vector2(-1, 0), hit.Value.Normal);
        Assert.Equal(4.5f, hit.Value.Point.X, 4);

        Assert.Null(w.Raycast(Vector2.Zero, Vector2.UnitX, 4.4f));
        Assert.NotNull(w.Raycast(Vector2.Zero, Vector2.UnitX, float.PositiveInfinity));
        Assert.Null(w.Raycast(Vector2.Zero, -Vector2.UnitX, float.PositiveInfinity));
        Assert.Null(w.Raycast(Vector2.Zero, Vector2.Zero, 10));
        Assert.Null(w.Raycast(new Vector2(float.NaN, 0), Vector2.UnitX, 10));
    }

    [Fact]
    public void Raycast_HitsCircles_Analytically()
    {
        var s = new Scene();
        Phys.Circle(s, "Ball", new Vector2(0, 5), 1f);
        var w = new PhysicsWorld2D(s, Phys.G);
        var hit = w.Raycast(Vector2.Zero, Vector2.UnitY, 20);
        Assert.NotNull(hit);
        Assert.Equal(4f, hit!.Value.Distance, 4);
        Assert.Equal(-1f, hit.Value.Normal.Y, 4);

        var diag = w.Raycast(new Vector2(-5, 5), Vector2.UnitX, 20);
        Assert.Equal(4f, diag!.Value.Distance, 4);
        Assert.Equal(new Vector2(-1, 0), diag.Value.Normal);
    }

    [Fact]
    public void Raycast_RespectsLayerMask_Ignore_AndSkipsTriggers()
    {
        var s = new Scene();
        var player = Phys.Box(s, "Player", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Box(s, "Sensor", new Vector2(0, -1.5f), Vector2.One, trigger: true);
        var ground = Phys.Box(s, "Ground", new Vector2(0, -3), new Vector2(10, 1), layer: 3);
        var w = new PhysicsWorld2D(s, Phys.G);

        var self = w.Raycast(Vector2.Zero, -Vector2.UnitY, 10);
        Assert.Same(player, self!.Value.Object); // starting inside a collider hits it at distance 0
        Assert.Equal(0f, self.Value.Distance);

        var hit = w.Raycast(Vector2.Zero, -Vector2.UnitY, 10, ignore: player);
        Assert.Same(ground, hit!.Value.Object);
        Assert.Equal(2.5f, hit.Value.Distance, 4);
        Assert.Equal(new Vector2(0, 1), hit.Value.Normal);

        Assert.NotNull(w.Raycast(Vector2.Zero, -Vector2.UnitY, 10, layerMask: 1 << 3, ignore: player));
        Assert.Null(w.Raycast(Vector2.Zero, -Vector2.UnitY, 10, layerMask: 1 << 2, ignore: player));
        Assert.Null(w.Raycast(Vector2.Zero, -Vector2.UnitY, 10, layerMask: ~(1 << 3), ignore: player));
    }

    [Fact]
    public void Raycast_AcrossManyCells_FindsDistantAndLargeColliders()
    {
        var s = new Scene();
        Phys.Box(s, "Huge", new Vector2(0, -500), new Vector2(2000, 10)); // oversized for the hash
        Phys.Box(s, "Far", new Vector2(300, 37), Vector2.One);
        var w = new PhysicsWorld2D(s, Phys.G);
        var down = w.Raycast(new Vector2(123, 0), -Vector2.UnitY, float.PositiveInfinity);
        Assert.Equal("Huge", down!.Value.Object.Name);
        Assert.Equal(495f, down.Value.Distance, 2);
        var right = w.Raycast(new Vector2(0, 37), Vector2.UnitX, 1000);
        Assert.Equal("Far", right!.Value.Object.Name);
        Assert.Equal(299.5f, right.Value.Distance, 2);
        var diagonal = w.Raycast(Vector2.Zero, new Vector2(300, 37), 1000);
        Assert.Equal("Far", diagonal!.Value.Object.Name);
    }

    [Fact]
    public void Queries_SeeMovedObjects_AfterSyncTransforms()
    {
        var s = new Scene();
        var box = Phys.Box(s, "Box", new Vector2(5, 0), Vector2.One);
        var w = new PhysicsWorld2D(s, Phys.G);
        Assert.NotNull(w.Raycast(Vector2.Zero, Vector2.UnitX, 10));
        box.Transform!.Position = new Vector3(-5, 0, 0);
        w.SyncTransforms();
        Assert.Null(w.Raycast(Vector2.Zero, Vector2.UnitX, 10));
        Assert.NotNull(w.Raycast(Vector2.Zero, -Vector2.UnitX, 10));

        w.AutoSyncTransforms = true;
        s.Remove(box.Id);
        Assert.Null(w.Raycast(Vector2.Zero, -Vector2.UnitX, 10));
    }

    [Fact]
    public void OverlapBoxAndCircle_FindDistinctObjects_WithTriggerAndLayerFilters()
    {
        var s = new Scene();
        var a = Phys.Box(s, "A", new Vector2(0, 0), Vector2.One);
        a.AddComponent(new CircleCollider2D { Radius = 0.3f, Offset = new Vector2(0.2f, 0) }); // second collider: no duplicate
        var b = Phys.Circle(s, "B", new Vector2(3, 0), 0.5f, layer: 2);
        var t = Phys.Box(s, "T", new Vector2(0, 3), Vector2.One, trigger: true);
        Phys.Box(s, "Outside", new Vector2(20, 0), Vector2.One);
        var w = new PhysicsWorld2D(s, Phys.G);

        var all = w.OverlapBox(new Vector2(1, 1), new Vector2(8, 8));
        Assert.Equal(2, all.Count);
        Assert.Contains(a, all);
        Assert.Contains(b, all);
        Assert.Equal(3, w.OverlapBox(new Vector2(1, 1), new Vector2(8, 8), includeTriggers: true).Count);
        Assert.Equal(new[] { b }, w.OverlapBox(new Vector2(1, 1), new Vector2(8, 8), layerMask: 1 << 2));

        Assert.Equal(new[] { b }, w.OverlapCircle(new Vector2(3, 0.6f), 0.2f));
        Assert.Empty(w.OverlapCircle(new Vector2(3, 0.8f), 0.2f));
        Assert.Equal(new[] { a }, w.OverlapCircle(new Vector2(-0.6f, 0), 0.15f)); // box edge at -0.5
        Assert.Empty(w.OverlapBox(new Vector2(1.5f, 0), new Vector2(0.2f, 0.2f)));

        var buffer = new List<GameObject>();
        Assert.Equal(1, w.OverlapCircle(new Vector2(0, 3), 0.5f, buffer, includeTriggers: true));
        Assert.Same(t, buffer[0]);
    }

    // ------------------------------------------------------------------------------------------------ static providers

    [Fact]
    public void StaticColliderProvider_GeometryIsUsed_AndQueriedEveryStep()
    {
        var s = new Scene();
        var map = s.CreateObject("Tilemap");
        var provider = map.AddComponent(new Physics2DRowProvider());
        var box = Phys.Box(s, "Box", new Vector2(0.3f, 4), Vector2.One, BodyType2D.Dynamic);
        var rec = box.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.InRange(Phys.Pos(box).Y, 0.999f, 1.001f);
        Assert.Equal(120, provider.Calls);
        Assert.Equal(1, rec.Count("CollisionEnter"));
        Assert.Same(map, rec.Infos[0].Other);
        Assert.Same(provider, rec.Infos[0].OtherCollider);

        var hit = w.Raycast(new Vector2(5, 10), -Vector2.UnitY, 20);
        Assert.Same(map, hit!.Value.Object);
        Assert.Equal(9.5f, hit.Value.Distance, 4);

        map.Active = false;
        Phys.Run(w, 30);
        Assert.True(Phys.Pos(box).Y < 0.5f, "inactive providers contribute nothing");
        Assert.Equal("CollisionExit:Tilemap", rec.Events[^1]);
    }

    [Fact]
    public void ThrowingProvider_IsSkipped_WithoutBreakingTheStep()
    {
        var s = new Scene();
        s.CreateObject("Broken").AddComponent(new Physics2DBrokenProvider());
        Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 2), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.InRange(Phys.Pos(box).Y, 0.99f, 1.01f);
    }

    // ------------------------------------------------------------------------------------------------ hierarchy

    [Fact]
    public void ParentedBody_MovesInWorldSpace_AndWritesLocalPosition()
    {
        var s = new Scene();
        Phys.Box(s, "Ground", new Vector2(10, 0), new Vector2(20, 1));
        var parent = s.CreateObject("Parent");
        parent.Transform!.Position = new Vector3(10, 0, 0);
        parent.Transform.Scale = new Vector3(2, 2, 1);
        var child = Phys.Box(s, "Child", new Vector2(0, 3), Vector2.One, BodyType2D.Dynamic, parent: parent.Id);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 180);
        // World size is 2 (scaled), so the world center rests at 0.5 + 1 = 1.5 -> local 0.75.
        Assert.InRange(child.Transform!.Position.Y, 0.749f, 0.751f);
        Assert.Equal(0f, child.Transform.Position.X, 4);
        var world = s.GetWorldMatrix(child);
        Assert.InRange(world.M42, 1.499f, 1.501f);
    }

    [Fact]
    public void InactiveHierarchy_IsNotSimulated_AndObjectsAddedLaterAre()
    {
        var s = new Scene();
        var parent = s.CreateObject("Parent");
        parent.Active = false;
        var child = Phys.Box(s, "Child", new Vector2(0, 5), Vector2.One, BodyType2D.Dynamic, parent: parent.Id);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        Assert.Equal(5f, child.Transform!.Position.Y);

        var late = Phys.Box(s, "Late", new Vector2(10, 5), Vector2.One, BodyType2D.Dynamic);
        Phys.Run(w, 30);
        Assert.True(late.Transform!.Position.Y < 4f);
        Assert.Equal(1, w.BodyCount);
    }

    [Fact]
    public void ColliderUnderMovingBody_IsPartOfThatBody()
    {
        var s = new Scene();
        Phys.Ground(s);
        var player = Phys.Box(s, "Player", new Vector2(0, 3), Vector2.One, BodyType2D.Dynamic);
        Phys.Box(s, "Feet", new Vector2(0, -0.6f), new Vector2(0.5f, 0.3f), parent: player.Id); // overlaps player's own box
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        // The child collider moves with the player and is part of its shape (it never blocks the player itself):
        // the player lands on its feet, whose bottom is 0.75 below the player's centre.
        Assert.InRange(Phys.Pos(player).Y, 1.23f, 1.26f);
    }

    // ------------------------------------------------------------------------------------------------ kinematic

    [Fact]
    public void KinematicBody_IgnoresGravityAndStatics_AndPushesDynamics()
    {
        var s = new Scene();
        Phys.Box(s, "Wall", new Vector2(5, 3), new Vector2(1, 1));
        var kin = Phys.Box(s, "Kin", new Vector2(0, 0), Vector2.One, BodyType2D.Kinematic);
        Phys.Rb(kin).Velocity = new Vector2(3, 0);
        var crate = Phys.Box(s, "Crate", new Vector2(2, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(crate).GravityScale = 0;
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.Equal(3f, Phys.Pos(kin).X, 3);
        Assert.Equal(0f, Phys.Pos(kin).Y, 5);
        Assert.True(Phys.Pos(crate).X >= Phys.Pos(kin).X + 0.99f, $"crate {Phys.Pos(crate).X} kin {Phys.Pos(kin).X}");
    }

    [Fact]
    public void KinematicMovingPlatform_CarriesGroundedBody_Horizontally()
    {
        var s = new Scene();
        var platform = Phys.Box(s, "Platform", new Vector2(0, 0), new Vector2(4, 0.5f), BodyType2D.Kinematic);
        Phys.Rb(platform).Velocity = new Vector2(2, 0);
        var rider = Phys.Box(s, "Rider", new Vector2(0, 0.75f), Vector2.One, BodyType2D.Dynamic, friction: 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.Equal(2f, Phys.Pos(platform).X, 3);
        Assert.InRange(Phys.Pos(rider).X - Phys.Pos(platform).X, -0.1f, 0.01f);
        Assert.InRange(Phys.Pos(rider).Y, 0.749f, 0.751f);
        Assert.True(Phys.Rb(rider).IsGrounded);
    }

    [Fact]
    public void KinematicMovingPlatform_CarriesGroundedBody_UpAndDown()
    {
        var s = new Scene();
        var platform = Phys.Box(s, "Elevator", new Vector2(0, 0), new Vector2(4, 0.5f), BodyType2D.Kinematic);
        var rider = Phys.Box(s, "Rider", new Vector2(0, 0.75f), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Rb(platform).Velocity = new Vector2(0, 3);
        Phys.Run(w, 60);
        Assert.InRange(Phys.Pos(rider).Y - Phys.Pos(platform).Y, 0.745f, 0.756f); // Box2D contacts are slightly soft
        Assert.True(Phys.Rb(rider).IsGrounded);
        Phys.Rb(platform).Velocity = new Vector2(0, -3);
        Phys.Run(w, 60);
        Assert.InRange(Phys.Pos(rider).Y - Phys.Pos(platform).Y, 0.745f, 0.756f); // Box2D contacts are slightly soft
        Assert.True(Phys.Rb(rider).IsGrounded);
    }

    [Fact]
    public void KinematicPlatformMovedByScript_AlsoCarriesRider()
    {
        var s = new Scene();
        var platform = Phys.Box(s, "Platform", new Vector2(0, 0), new Vector2(4, 0.5f), BodyType2D.Kinematic);
        var rider = Phys.Box(s, "Rider", new Vector2(0, 0.75f), Vector2.One, BodyType2D.Dynamic, friction: 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60, () => platform.Transform!.Position += new Vector3(0.05f, 0, 0));
        Assert.InRange(Phys.Pos(rider).X, 2.85f, 3.01f);
    }

    // ------------------------------------------------------------------------------------------------ integration

    [Fact]
    public void GravityScaleZero_TopDown_KeepsVelocity_AndDampingSlowsDown()
    {
        var s = new Scene();
        var hero = Phys.Box(s, "Hero", Vector2.Zero, Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(hero).GravityScale = 0;
        Phys.Rb(hero).Velocity = new Vector2(1, 2);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.Equal(1f, Phys.Pos(hero).X, 3);
        Assert.Equal(2f, Phys.Pos(hero).Y, 3);
        Assert.Equal(new Vector2(1, 2), Phys.Rb(hero).Velocity);

        Phys.Rb(hero).LinearDamping = 1;
        Phys.Run(w, 60);
        // Box2D damps on each of its 4 sub-steps: v *= 1 / (1 + damping * dt / 4).
        var expected = 2f * MathF.Pow(1f / (1f + Phys.Dt / 4f), 60 * 4);
        Assert.Equal(expected, Phys.Rb(hero).Velocity.Y, 3);
    }

    [Fact]
    public void Forces_AreIntegratedOnce_ThenCleared()
    {
        var s = new Scene();
        var body = Phys.Box(s, "Body", Vector2.Zero, Vector2.One, BodyType2D.Dynamic);
        var rb = Phys.Rb(body);
        rb.GravityScale = 0;
        rb.Mass = 2;
        rb.AddForce(new Vector2(120, 0));
        var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        Assert.Equal(1f, rb.Velocity.X, 4); // 120 / 2 * 1/60
        Assert.Equal(Vector2.Zero, rb.AccumulatedForce);
        w.Step(Phys.Dt);
        Assert.Equal(1f, rb.Velocity.X, 4);
    }

    [Fact]
    public void BadInput_IsHandledGracefully()
    {
        var s = new Scene();
        var body = Phys.Box(s, "Body", Vector2.Zero, Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(body).Velocity = new Vector2(float.NaN, 0);
        var flat = Phys.Box(s, "Flat", new Vector2(3, 0), new Vector2(0, 1)); // degenerate: ignored
        var noBody = s.CreateObject("RbOnly");
        noBody.AddComponent(new Rigidbody2D());
        var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(0);            // ignored
        w.Step(float.NaN);    // ignored
        w.Step(-1);           // ignored
        Assert.Equal(0, w.StepCount);
        Phys.Run(w, 10);
        Assert.True(PhysicsGeometry2D.IsFinite(Phys.Pos(body)));
        Assert.True(PhysicsGeometry2D.IsFinite(Phys.Rb(body).Velocity));
        Assert.True(Phys.Pos(noBody).Y < 0, "a body without colliders still falls");
        Assert.Null(w.Raycast(new Vector2(0, 10), Vector2.UnitY, 5));
        Assert.Equal(new Vector2(3, 0), Phys.Pos(flat));
    }

    // ------------------------------------------------------------------------------------------------ performance

    [Fact]
    public void Perf_1000DynamicBodies_StepWellUnderBudget()
    {
        var s = new Scene();
        Phys.Box(s, "Ground", new Vector2(20, -1), new Vector2(200, 1));
        for (int i = 0; i < 1000; i++)
            Phys.Box(s, $"B{i}", new Vector2(i % 40 * 1.1f, i / 40 * 1.1f + 1), new Vector2(0.9f, 0.9f), BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 5); // warm-up (JIT, buffer growth)
        var sw = Stopwatch.StartNew();
        const int steps = 20;
        Phys.Run(w, steps);
        sw.Stop();
        var avg = sw.Elapsed.TotalMilliseconds / steps;
        Assert.Equal(1000, w.BodyCount);
        Assert.True(avg < 50, $"average step {avg:0.00} ms");
    }

    [Fact]
    public void Perf_2000BulletTriggers_StepWellUnderBudget()
    {
        var s = new Scene();
        var player = Phys.Box(s, "Player", Vector2.Zero, Vector2.One, BodyType2D.Kinematic);
        for (int i = 0; i < 2000; i++)
        {
            var b = Phys.Circle(s, $"Bullet{i}", new Vector2(i % 50 * 0.8f - 20, i / 50 * 0.8f - 16), 0.1f, BodyType2D.Dynamic, trigger: true);
            var rb = Phys.Rb(b);
            rb.GravityScale = 0;
            rb.Velocity = new Vector2(MathF.Cos(i), MathF.Sin(i)) * 4;
        }
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 5);
        var sw = Stopwatch.StartNew();
        const int steps = 20;
        Phys.Run(w, steps);
        sw.Stop();
        Assert.True(sw.Elapsed.TotalMilliseconds / steps < 50, $"average step {sw.Elapsed.TotalMilliseconds / steps:0.00} ms");
        Assert.True(w.ContactCount >= 0);
        Assert.NotNull(player);
    }
}

/// <summary>Moves right and jumps once grounded, like a platformer controller (sets velocity in OnFixedUpdate).</summary>
internal sealed class Physics2DTestController : Component
{
    public int Jumps;
    public override void OnFixedUpdate(float dt)
    {
        var rb = GameObject!.GetComponent<Rigidbody2D>()!;
        var v = new Vector2(3, rb.Velocity.Y);
        if (rb.IsGrounded && Jumps < 1) { v.Y = 8; Jumps++; }
        rb.Velocity = v;
    }
}

public class Physics2DRuntimeTests
{
    [Fact]
    public void SceneRunner_DrivesPhysics_InFixedSteps_WithControllerAndCallbacks()
    {
        var s = new Scene();
        Phys.Ground(s);
        var player = Phys.Box(s, "Player", new Vector2(0, 1), Vector2.One, BodyType2D.Dynamic);
        var controller = player.AddComponent(new Physics2DTestController());
        var rec = player.AddComponent(new Physics2DRecorder());
        var services = new GameServices();
        services.Physics2D = new PhysicsWorld2D(s, Phys.G);
        var runner = new Tessera.Runtime.SceneRuntime.SceneRunner(s, services);

        float maxY = 0;
        for (int i = 0; i < 120; i++)
        {
            runner.Update(1f / 60f);
            maxY = MathF.Max(maxY, Phys.Pos(player).Y);
        }
        Assert.Equal(1, controller.Jumps);
        Assert.True(maxY > 2f, $"jump peak {maxY}");
        Assert.InRange(Phys.Pos(player).Y, 0.99f, 1.01f); // landed again
        Assert.InRange(Phys.Pos(player).X, 5.5f, 6.1f);   // 3 units/s for 2 s
        Assert.True(rec.Count("CollisionEnter") >= 2);     // initial contact + landing after the jump
        Assert.Same(services.Physics2D, player.GetComponent<Rigidbody2D>()!.Game!.Physics2D);
    }
}

public class Physics2DDebugAndValidationTests
{
    [Fact]
    public void DebugDraw_OutlinesCollidersByType()
    {
        var s = new Scene();
        Phys.Box(s, "Static", Vector2.Zero, Vector2.One);
        Phys.Box(s, "Dyn", new Vector2(3, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Box(s, "Kin", new Vector2(6, 0), Vector2.One, BodyType2D.Kinematic);
        Phys.Circle(s, "Trig", new Vector2(9, 0), 0.5f, trigger: true);
        var hidden = Phys.Box(s, "Hidden", new Vector2(12, 0), Vector2.One);
        hidden.Active = false;
        s.CreateObject("Map").AddComponent(new Physics2DRowProvider { From = 0, To = 1, Y = -5 });

        var q = new RenderQueue2D();
        PhysicsDebugDraw.AddColliders(s, q);
        Assert.Equal(4 + 4 + 4 + PhysicsDebugDraw.CircleSegments + 2 * 4, q.Lines.Count);
        Assert.Equal(4 + 2 * 4, q.Lines.Count(l => l.Color == PhysicsDebugDraw.StaticColor));
        Assert.Equal(4, q.Lines.Count(l => l.Color == PhysicsDebugDraw.DynamicColor));
        Assert.Equal(4, q.Lines.Count(l => l.Color == PhysicsDebugDraw.KinematicColor));
        Assert.Equal(PhysicsDebugDraw.CircleSegments, q.Lines.Count(l => l.Color == PhysicsDebugDraw.TriggerColor));
        Assert.All(q.Lines.Where(l => l.Color == PhysicsDebugDraw.TriggerColor),
            l => Assert.Equal(0.5f, Vector2.Distance(l.A, new Vector2(9, 0)), 3));
        var dynLines = q.Lines.Where(l => l.Color == PhysicsDebugDraw.DynamicColor).ToList();
        Assert.Equal(2.5f, dynLines.Min(l => MathF.Min(l.A.X, l.B.X)), 4);
        Assert.Equal(3.5f, dynLines.Max(l => MathF.Max(l.A.X, l.B.X)), 4);
    }

    [Fact]
    public void DebugDraw_WithWorld_AddsContactNormals()
    {
        var s = new Scene();
        Phys.Ground(s);
        Phys.Box(s, "Box", new Vector2(0, 1), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        var q = new RenderQueue2D();
        PhysicsDebugDraw.AddColliders(s, q, w);
        Assert.Contains(q.Lines, l => l.Color == PhysicsDebugDraw.ContactColor);
    }

    private static IssueList Validate(Scene s)
    {
        var issues = new IssueList();
        Physics2DValidation.Validate(s, issues, "Scenes/Test.scene.json");
        return issues;
    }

    [Fact]
    public void Validation_CleanPhysicsScene_HasNoIssues()
    {
        var s = new Scene();
        Phys.Ground(s);
        Phys.Box(s, "Player", new Vector2(0, 1), Vector2.One, BodyType2D.Dynamic);
        Phys.Circle(s, "Coin", new Vector2(3, 1), 0.3f, trigger: true);
        Assert.Empty(Validate(s).Items);
    }

    [Fact]
    public void Validation_RigidbodyWithoutCollider_IsWarning_WithPathAndHint()
    {
        var s = new Scene();
        var o = s.CreateObject("Floaty");
        o.AddComponent(new Rigidbody2D());
        var issue = Assertions.HasIssue(Validate(s).Items, Physics2DIssueCodes.RigidbodyWithoutCollider);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal("Scenes/Test.scene.json", issue.File);
        Assert.Equal("objects[0].components[1]", issue.JsonPath);
        Assert.Contains("Floaty", issue.Message);
        Assert.False(string.IsNullOrWhiteSpace(issue.Hint));
    }

    [Fact]
    public void Validation_NonPositiveBoxSize_IsError_OnSizeProperty()
    {
        var s = new Scene();
        s.CreateObject("First");
        var o = s.CreateObject("Flat");
        o.AddComponent(new BoxCollider2D { Size = new Vector2(2, 0) });
        var issue = Assertions.HasIssue(Validate(s).Items, Physics2DIssueCodes.InvalidBoxSize);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal("objects[1].components[1].size", issue.JsonPath);
        Assert.Contains("Flat", issue.Message);
    }

    [Fact]
    public void Validation_ReportsHierarchyScaleRotationAndContinuousProblems()
    {
        var s = new Scene();
        var parent = Phys.Box(s, "Car", Vector2.Zero, Vector2.One, BodyType2D.Dynamic);
        Phys.Box(s, "Wheel", new Vector2(1, 0), new Vector2(0.5f, 0.5f), BodyType2D.Dynamic, parent: parent.Id);
        Phys.Box(s, "Bumper", new Vector2(-1, 0), new Vector2(0.2f, 0.5f), parent: parent.Id);
        var squashed = Phys.Box(s, "Squashed", new Vector2(10, 10), Vector2.One);
        squashed.Transform!.Scale = new Vector3(0, 1, 1);
        var tilted = Phys.Box(s, "Tilted", new Vector2(20, 20), Vector2.One);
        tilted.Transform!.Rotation = new Vector3(0, 0, 30);
        var kin = Phys.Box(s, "Lift", new Vector2(30, 30), Vector2.One, BodyType2D.Kinematic);
        Phys.Rb(kin).Continuous = true;
        Phys.Box(s, "Far", new Vector2(500_000, 0), Vector2.One);
        var nan = Phys.Box(s, "Nan", new Vector2(40, 40), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(nan).Velocity = new Vector2(float.PositiveInfinity, 0);

        var items = Validate(s).Items;
        Assert.Equal(IssueSeverity.Warning, Assertions.HasIssue(items, Physics2DIssueCodes.NestedRigidbody).Severity);
        Assert.Equal(IssueSeverity.Info, Assertions.HasIssue(items, Physics2DIssueCodes.ColliderUnderMovingBody).Severity);
        Assert.Contains("Squashed", Assertions.HasIssue(items, Physics2DIssueCodes.ZeroScaleCollider).Message);
        // Colliders turn with their objects now, so a tilted collider is no longer worth a note.
        Assert.DoesNotContain(items, i => i.Code == Physics2DIssueCodes.RotationIgnored);
        Assert.EndsWith(".continuous", Assertions.HasIssue(items, Physics2DIssueCodes.ContinuousHasNoEffect).JsonPath);
        Assert.Contains("Far", Assertions.HasIssue(items, Physics2DIssueCodes.HugeCollider).Message);
        var nonFinite = Assertions.HasIssue(items, Physics2DIssueCodes.NonFiniteValue);
        Assert.Equal(IssueSeverity.Error, nonFinite.Severity);
        Assert.EndsWith(".velocity", nonFinite.JsonPath);
    }

    [Fact]
    public void Validation_DynamicBodyStartingInsideGround_IsWarned()
    {
        var s = new Scene();
        Phys.Ground(s);
        Phys.Box(s, "Sunk", new Vector2(0, 0.2f), Vector2.One, BodyType2D.Dynamic);
        Phys.Box(s, "Resting", new Vector2(3, 1f), Vector2.One, BodyType2D.Dynamic);
        var items = Validate(s).Items.Where(i => i.Code == Physics2DIssueCodes.StartsOverlapping).ToList();
        Assert.Single(items);
        Assert.Contains("Sunk", items[0].Message);
        Assert.Equal("objects[1].components[2]", items[0].JsonPath);
    }

    [Fact]
    public void IssueCodes_AreUniqueAndInAssignedRange()
    {
        var codes = typeof(Physics2DIssueCodes).GetFields().Select(f => (string)f.GetValue(null)!).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c => Assert.InRange(int.Parse(c[2..]), 1551, 1599));
    }
}
