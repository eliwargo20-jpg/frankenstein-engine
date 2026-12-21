using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>Turning bodies, turned colliders and joints in <see cref="PhysicsWorld2D"/>.</summary>
public class RotationJointTests
{
    private static float AngleOf(GameObject o) => o.Transform!.Rotation.Z;

    private static GameObject Tilted(Scene s, string name, Vector2 pos, Vector2 size, float degrees, BodyType2D? body = null)
    {
        var o = Phys.Box(s, name, pos, size, body);
        o.Transform!.Rotation = new Vector3(0, 0, degrees);
        return o;
    }

    /// <summary>Distance from <paramref name="degrees"/> to the nearest whole quarter turn.</summary>
    private static float OffSquare(float degrees)
    {
        float m = ((degrees % 90) + 90) % 90;
        return MathF.Min(m, 90 - m);
    }

    // ------------------------------------------------------------------------------------------------ geometry

    [Theory]
    [InlineData(30f, 1f, 1f)]
    [InlineData(-120f, 2f, 0.5f)]
    [InlineData(0f, -1f, 1f)]
    [InlineData(45f, -2f, 3f)]
    public void Decompose_GivesBackPositionScaleAndAngle(float degrees, float sx, float sy)
    {
        var m = Matrix4x4.CreateScale(sx, sy, 1) * Matrix4x4.CreateRotationZ(degrees * MathF.PI / 180f) * Matrix4x4.CreateTranslation(3, -4, 0);
        PhysicsGeometry2D.Decompose(m, out var pos, out var scale, out var angle);
        Assert.Equal(new Vector2(3, -4), pos);
        Assert.Equal(sx, scale.X, 3);
        Assert.Equal(sy, scale.Y, 3);
        Assert.Equal(PhysicsGeometry2D.WrapAngle(degrees * MathF.PI / 180f), angle, 3);
    }

    [Fact]
    public void Orient_TreatsQuarterTurnsAsUpright_WithSidesSwapped()
    {
        PhysicsGeometry2D.Orient(new Vector2(2, 1), MathF.PI / 2, out var half, out _, out _, out bool turned);
        Assert.False(turned);
        Assert.Equal(new Vector2(1, 2), half);
        PhysicsGeometry2D.Orient(new Vector2(2, 1), 0.3f, out half, out _, out _, out turned);
        Assert.True(turned);
        Assert.Equal(new Vector2(2, 1), half);
    }

    // ------------------------------------------------------------------------------------------------ turning bodies

    [Fact]
    public void BodyWithoutCanRotate_KeepsItsAngle()
    {
        var s = new Scene();
        Phys.Ground(s);
        var box = Tilted(s, "Box", new Vector2(0, 3), Vector2.One, 30, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 180);
        Assert.Equal(30f, AngleOf(box), 3);
        // It rests on a corner: its lowest point sits on the ground.
        float lowest = Phys.Pos(box).Y - (MathF.Cos(30 * MathF.PI / 180) + MathF.Sin(30 * MathF.PI / 180)) * 0.5f;
        Assert.InRange(lowest, 0.45f, 0.56f);
    }

    [Fact]
    public void TiltedBoxThatCanRotate_TopplesOntoAFlatSide()
    {
        var s = new Scene();
        Phys.Ground(s);
        var box = Tilted(s, "Box", new Vector2(0, 3), Vector2.One, 30, BodyType2D.Dynamic);
        Phys.Rb(box).CanRotate = true;
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 300);
        Assert.InRange(OffSquare(AngleOf(box)), 0, 1f);
        Assert.InRange(Phys.Pos(box).Y, 0.95f, 1.06f);
    }

    [Fact]
    public void BallOnATurnedRamp_RollsDownhill_AndTurns()
    {
        var s = new Scene();
        Tilted(s, "Ramp", new Vector2(0, 0), new Vector2(20, 1), -20);
        var ball = Phys.Circle(s, "Ball", new Vector2(-4, 3), 0.5f, BodyType2D.Dynamic, friction: 0.8f);
        Phys.Rb(ball).CanRotate = true;
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        var startX = Phys.Pos(ball).X;
        Phys.Run(w, 60);
        Assert.True(Phys.Pos(ball).X > startX + 0.5f, "rolls to the right, downhill");
        Assert.True(AngleOf(ball) < -30f, "rolling right turns it clockwise");
        // Still on top of the ramp's surface, not through it.
        float surfaceY = -MathF.Tan(20 * MathF.PI / 180) * Phys.Pos(ball).X + 0.5f / MathF.Cos(20 * MathF.PI / 180);
        Assert.InRange(Phys.Pos(ball).Y - surfaceY, 0.4f, 0.6f);
    }

    [Fact]
    public void KinematicAngularVelocity_TurnsTheObject()
    {
        var s = new Scene();
        var fan = Phys.Box(s, "Fan", Vector2.Zero, new Vector2(3, 0.2f), BodyType2D.Kinematic);
        Phys.Rb(fan).AngularVelocity = 90;
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.InRange(AngleOf(fan), 88f, 92f);
    }

    [Fact]
    public void ScriptTurningAKinematicBody_SweepsWhatItTouches()
    {
        var s = new Scene();
        var paddle = Phys.Box(s, "Paddle", Vector2.Zero, new Vector2(4, 0.3f), BodyType2D.Kinematic);
        var ball = Phys.Circle(s, "Ball", new Vector2(1.5f, 0.6f), 0.3f, BodyType2D.Dynamic);
        Phys.Rb(ball).GravityScale = 0;
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30, () => paddle.Transform!.Rotation += new Vector3(0, 0, 3));
        Assert.True(Phys.Rb(ball).Velocity.Length() > 0.5f, "the turning paddle pushed the ball");
    }

    [Fact]
    public void Torque_SpinsABodyThatCanRotate_AndAngularDampingSlowsIt()
    {
        var s = new Scene();
        var wheel = Phys.Circle(s, "Wheel", Vector2.Zero, 0.5f, BodyType2D.Dynamic);
        var rb = Phys.Rb(wheel);
        rb.GravityScale = 0;
        rb.CanRotate = true;
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30, () => rb.AddTorque(2));
        Assert.True(rb.AngularVelocity > 20, $"spins counter-clockwise ({rb.AngularVelocity})");
        Assert.True(AngleOf(wheel) > 5);
        float spin = rb.AngularVelocity;
        rb.AngularDamping = 3;
        Phys.Run(w, 60);
        Assert.True(rb.AngularVelocity < spin * 0.2f);

        var locked = Phys.Circle(s, "Locked", new Vector2(5, 0), 0.5f, BodyType2D.Dynamic);
        Phys.Rb(locked).GravityScale = 0;
        Phys.Run(w, 30, () => Phys.Rb(locked).AddTorque(2));
        Assert.Equal(0f, AngleOf(locked));
    }

    // ------------------------------------------------------------------------------------------------ turned shapes in queries

    [Fact]
    public void RaycastAndOverlap_SeeATurnedBoxAsTurned()
    {
        var s = new Scene();
        var diamond = Tilted(s, "Diamond", Vector2.Zero, new Vector2(2, 2), 45);
        var w = new PhysicsWorld2D(s, Phys.G);
        w.SyncTransforms();
        // Its top corner is at y = √2; a ray down at x = -0.3 meets the upper-left face 0.3 lower, facing up-left.
        var hit = w.Raycast(new Vector2(-0.3f, 5), -Vector2.UnitY, 10);
        Assert.NotNull(hit);
        Assert.Equal(MathF.Sqrt(2) - 0.3f, hit!.Value.Point.Y, 2);
        Assert.Equal(-MathF.Sqrt(0.5f), hit.Value.Normal.X, 2);
        Assert.Equal(MathF.Sqrt(0.5f), hit.Value.Normal.Y, 2);
        // The upright box's corner region (1.2, 1.2) is outside the diamond.
        Assert.Empty(w.OverlapBox(new Vector2(1.2f, 1.2f), new Vector2(0.2f, 0.2f)));
        Assert.Contains(diamond, w.OverlapBox(new Vector2(1.2f, 0), new Vector2(0.2f, 0.2f)));
        Assert.Empty(w.OverlapCircle(new Vector2(1.1f, 1.1f), 0.2f));
    }

    [Fact]
    public void TriggerOnATurnedBox_OnlyFiresWhenTheTurnedShapeIsTouched()
    {
        var s = new Scene();
        var gate = Tilted(s, "Gate", Vector2.Zero, new Vector2(4, 0.2f), 45);
        gate.GetComponent<BoxCollider2D>()!.IsTrigger = true;
        var probe = Phys.Box(s, "Probe", new Vector2(1.6f, -1.2f), new Vector2(0.3f, 0.3f), BodyType2D.Kinematic);
        var rec = probe.AddComponent(new Physics2DRecorder());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 3);
        Assert.Empty(rec.Events); // inside the bounding box, but not the turned bar
        probe.Transform!.Position = new Vector3(1.2f, 1.2f, 0);
        Phys.Run(w, 3);
        Assert.Contains(rec.Events, e => e.StartsWith("TriggerEnter"));
    }

    // ------------------------------------------------------------------------------------------------ joints

    [Fact]
    public void Hinge_PendulumSwings_AroundAFixedPoint()
    {
        var s = new Scene();
        var bar = Phys.Box(s, "Bar", new Vector2(1, 5), new Vector2(2, 0.2f), BodyType2D.Dynamic);
        Phys.Rb(bar).CanRotate = true;
        var hinge = bar.AddComponent(new HingeJoint2D { Anchor = new Vector2(-1, 0) });
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        Assert.Equal(1, w.JointCount);
        Assert.True(AngleOf(bar) < -20, $"swings down (clockwise): {AngleOf(bar)}");
        Assert.InRange(hinge.CurrentAngle, AngleOf(bar) - 1, AngleOf(bar) + 1);
        // The pivot stays at (0, 5): the bar's middle is 1 away from it.
        Assert.InRange(Vector2.Distance(Phys.Pos(bar), new Vector2(0, 5)), 0.97f, 1.03f);
        Assert.True(hinge.CurrentForce > 0);
    }

    [Fact]
    public void HingeLimits_StopTheSwing()
    {
        var s = new Scene();
        var bar = Phys.Box(s, "Bar", new Vector2(1, 5), new Vector2(2, 0.2f), BodyType2D.Dynamic);
        Phys.Rb(bar).CanRotate = true;
        bar.AddComponent(new HingeJoint2D { Anchor = new Vector2(-1, 0), UseLimits = true, LowerAngle = -30, UpperAngle = 30 });
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.InRange(AngleOf(bar), -32f, -28f);
    }

    [Fact]
    public void HingeMotor_TurnsAtItsSpeed_AndCanBeChangedWhileRunning()
    {
        var s = new Scene();
        var wheel = Phys.Circle(s, "Wheel", Vector2.Zero, 0.5f, BodyType2D.Dynamic);
        Phys.Rb(wheel).GravityScale = 0;
        Phys.Rb(wheel).CanRotate = true;
        var hinge = wheel.AddComponent(new HingeJoint2D { UseMotor = true, MotorSpeed = 180, MaxMotorTorque = 1000 });
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        Assert.InRange(AngleOf(wheel), 85f, 95f);
        hinge.MotorSpeed = -180;
        Phys.Run(w, 60);
        Assert.InRange(AngleOf(wheel), -95f, -85f);
        Assert.Equal(Vector2.Zero, Phys.Pos(wheel));
    }

    [Fact]
    public void Rope_StopsAFallingBall_AtItsLength_ButLetsItComeCloser()
    {
        var s = new Scene();
        var hook = Phys.Box(s, "Hook", new Vector2(0, 10), new Vector2(0.2f, 0.2f));
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 9), 0.25f, BodyType2D.Dynamic);
        ball.AddComponent(new DistanceJoint2D { ConnectedBody = new EntityRef(hook.Id), Rope = true, Length = 3 });
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.InRange(Vector2.Distance(Phys.Pos(ball), new Vector2(0, 10)), 2.95f, 3.05f);
        Phys.Rb(ball).Velocity = new Vector2(0, 8); // thrown up: the rope goes slack
        Phys.Run(w, 6);
        Assert.True(Vector2.Distance(Phys.Pos(ball), new Vector2(0, 10)) < 2.6f);
    }

    [Fact]
    public void DistanceJoint_WithoutLength_KeepsTheStartingDistance_ToAWorldPoint()
    {
        var s = new Scene();
        var ball = Phys.Circle(s, "Ball", new Vector2(2, 5), 0.25f, BodyType2D.Dynamic);
        ball.AddComponent(new DistanceJoint2D { ConnectedAnchor = new Vector2(0, 5) });
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 90);
        Assert.InRange(Vector2.Distance(Phys.Pos(ball), new Vector2(0, 5)), 1.95f, 2.05f);
        Assert.True(Phys.Pos(ball).Y < 4.5f, "swung down");
    }

    [Fact]
    public void FixedJoint_KeepsTwoBodiesTogether()
    {
        var s = new Scene();
        var a = Phys.Box(s, "A", new Vector2(0, 5), Vector2.One, BodyType2D.Dynamic);
        var b = Phys.Box(s, "B", new Vector2(1, 5), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(a).GravityScale = 0;
        Phys.Rb(b).GravityScale = 0;
        b.AddComponent(new FixedJoint2D { ConnectedBody = new EntityRef(a.Id) });
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Rb(a).Velocity = new Vector2(0, 3);
        Phys.Run(w, 60);
        Assert.True(Phys.Pos(a).Y > 6);
        Assert.InRange(Vector2.Distance(Phys.Pos(a), Phys.Pos(b)), 0.97f, 1.03f);
        Assert.InRange(Phys.Pos(b).Y - Phys.Pos(a).Y, -0.05f, 0.05f);
    }

    [Fact]
    public void Slider_OnlyMovesAlongItsLine_UpToItsLimit()
    {
        var s = new Scene();
        var lift = Phys.Box(s, "Lift", new Vector2(0, 5), Vector2.One, BodyType2D.Dynamic);
        var slider = lift.AddComponent(new SliderJoint2D { Angle = 90, UseLimits = true, LowerLimit = -2, UpperLimit = 2 });
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Rb(lift).Velocity = new Vector2(5, 0); // pushed sideways: the slider holds it on its line
        Phys.Run(w, 120);
        Assert.InRange(Phys.Pos(lift).X, -0.02f, 0.02f);
        Assert.InRange(Phys.Pos(lift).Y, 2.95f, 3.05f);
        Assert.InRange(slider.CurrentPosition, -2.05f, -1.95f);

        slider.UseMotor = true;
        slider.MotorSpeed = 1;
        slider.MaxMotorForce = 1000;
        Phys.Run(w, 60);
        Assert.InRange(Phys.Pos(lift).Y, 3.8f, 4.2f);
    }

    [Fact]
    public void Joint_BreaksPastItsBreakForce_AndRepairHoldsAgain()
    {
        var s = new Scene();
        var weight = Phys.Box(s, "Weight", new Vector2(0, 5), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(weight).Mass = 10;
        var glue = weight.AddComponent(new FixedJoint2D { BreakForce = 50 }); // gravity pulls with 200
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        Assert.True(glue.IsBroken);
        Assert.Equal(0, w.JointCount);
        Assert.True(Phys.Pos(weight).Y < 4.5f, "it fell once the glue snapped");

        glue.BreakForce = 0;
        glue.Repair();
        var y = Phys.Pos(weight).Y;
        Phys.Run(w, 30);
        Assert.False(glue.IsBroken);
        Assert.InRange(Phys.Pos(weight).Y, y - 0.05f, y + 0.05f);
    }

    [Fact]
    public void RemovingAJoint_LetsGo()
    {
        var s = new Scene();
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 5), 0.25f, BodyType2D.Dynamic);
        var glue = ball.AddComponent(new FixedJoint2D());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        Assert.InRange(Phys.Pos(ball).Y, 4.95f, 5.05f);
        ball.RemoveComponent(glue);
        Phys.Run(w, 30);
        Assert.Equal(0, w.JointCount);
        Assert.True(Phys.Pos(ball).Y < 4.5f);
    }

    [Fact]
    public void JointsOnBodiesThatAreRecreated_AreMadeAgain()
    {
        var s = new Scene();
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 5), 0.25f, BodyType2D.Dynamic);
        ball.AddComponent(new FixedJoint2D());
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 10);
        Phys.Rb(ball).BodyType = BodyType2D.Kinematic;
        Phys.Run(w, 5);
        Phys.Rb(ball).BodyType = BodyType2D.Dynamic;
        Phys.Run(w, 30);
        Assert.Equal(1, w.JointCount);
        Assert.InRange(Phys.Pos(ball).Y, 4.9f, 5.1f);
    }

    // ------------------------------------------------------------------------------------------------ validation

    [Fact]
    public void Validation_ReportsJointProblems()
    {
        var s = new Scene();
        var plain = Phys.Box(s, "Plain", Vector2.Zero, Vector2.One);
        plain.AddComponent(new HingeJoint2D());
        var lost = Phys.Box(s, "Lost", new Vector2(5, 0), Vector2.One, BodyType2D.Dynamic);
        lost.AddComponent(new DistanceJoint2D { ConnectedBody = new EntityRef("nobody") });
        var selfish = Phys.Box(s, "Selfish", new Vector2(10, 0), Vector2.One, BodyType2D.Dynamic);
        selfish.AddComponent(new FixedJoint2D { ConnectedBody = new EntityRef(selfish.Id) });
        var stiff = Phys.Box(s, "Stiff", new Vector2(15, 0), Vector2.One, BodyType2D.Dynamic);
        stiff.AddComponent(new HingeJoint2D());

        var issues = new IssueList();
        Physics2DValidation.Validate(s, issues, "Scenes/Test.scene.json");
        var items = issues.Items;
        Assert.Contains("Plain", Assertions.HasIssue(items, Physics2DIssueCodes.JointWithoutBody).Message);
        Assert.EndsWith(".connectedBody", Assertions.HasIssue(items, Physics2DIssueCodes.JointTargetMissing).JsonPath);
        Assert.Equal(IssueSeverity.Error, Assertions.HasIssue(items, Physics2DIssueCodes.JointToItself).Severity);
        Assert.Contains("Stiff", Assertions.HasIssue(items, Physics2DIssueCodes.JointBodyCannotTurn).Message);
    }
}
