using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.SceneManagement;
using Tessera.Serialization;

namespace Tessera.Engine.Tests;

/// <summary>Bodies that lie still cost nothing, and wake up whenever anything happens to them.</summary>
public class Physics2DSleepTests
{
    private const float Dt = 1f / 60f;

    private readonly Scene _scene = new();
    private readonly PhysicsWorld2D _world;

    public Physics2DSleepTests() => _world = new PhysicsWorld2D(_scene, new Vector2(0, -20));

    private (GameObject Obj, Rigidbody2D Body) Crate(string name, float x, float y, BodyType2D type = BodyType2D.Dynamic, Vector2? size = null)
    {
        var o = _scene.CreateObject(name);
        o.Transform!.Position = new(x, y, 0);
        var rb = new Rigidbody2D { BodyType = type };
        o.AddComponent(rb);
        o.AddComponent(new BoxCollider2D { Size = size ?? Vector2.One });
        return (o, rb);
    }

    private GameObject Floor(float x = 0, float width = 100)
    {
        var o = _scene.CreateObject("Floor");
        o.Transform!.Position = new(x, -0.5f, 0);
        o.AddComponent(new BoxCollider2D { Size = new(width, 1) });
        return o;
    }

    private void Steps(int n, Action? each = null)
    {
        for (int i = 0; i < n; i++) { each?.Invoke(); _world.Step(Dt); }
    }

    private void Settle(params Rigidbody2D[] bodies)
    {
        Steps(120);
        Assert.All(bodies, b => Assert.True(b.IsAsleep, $"'{b.GameObject!.Name}' should rest by now"));
    }

    private static float X(GameObject o) => o.Transform!.Position.X;
    private static float Y(GameObject o) => o.Transform!.Position.Y;

    [Fact]
    public void AStillBody_FallsAsleep_AndKeepsItsPlaceAndItsGround()
    {
        Floor();
        var (o, rb) = Crate("Crate", 0, 0.6f);
        Settle(rb);
        Assert.Equal(1, _world.RestingBodyCount);
        var at = o.Transform!.Position;
        Steps(300, () => Assert.True(rb.IsGrounded || _world.StepCount == 0));
        Assert.Equal(at, o.Transform.Position);
        Assert.Equal(Vector2.Zero, rb.Velocity);
        Assert.True(rb.IsGrounded);
        Assert.Equal(1f, rb.GroundNormal.Y, 3);
        Assert.Equal(1, _world.ContactCount);
    }

    [Fact]
    public void AMovingBody_StaysAwake_EvenWhenItIsVerySlow()
    {
        var (fast, a) = Crate("Fast", 0, 10);
        var (slow, b) = Crate("Slow", 0, 20);
        a.GravityScale = b.GravityScale = 0;
        a.Velocity = new(1, 0);
        b.Velocity = new(0.003f, 0);
        Steps(600);
        Assert.False(a.IsAsleep);
        Assert.False(b.IsAsleep);
        Assert.Equal(10f, X(fast), 2);
        Assert.Equal(0.03f, X(slow), 3);
    }

    [Fact]
    public void ABump_WakesIt()
    {
        Floor();
        var (o, rb) = Crate("Crate", 0, 0.5f);
        Settle(rb);
        var (_, ball) = Crate("Ball", -3, 0.5f);
        ball.Velocity = new(12, 0);
        Steps(30);
        Assert.False(rb.IsAsleep);
        Assert.True(X(o) > 0.1f);
    }

    [Theory]
    [InlineData("force")]
    [InlineData("impulse")]
    [InlineData("velocity")]
    [InlineData("position")]
    [InlineData("rotation")]
    [InlineData("gravity scale")]
    [InlineData("gravity")]
    [InlineData("shape")]
    [InlineData("kind")]
    [InlineData("setting")]
    public void WhateverAScriptChanges_WakesIt(string what)
    {
        Floor();
        var (o, rb) = Crate("Crate", 0, 0.5f);
        rb.CanRotate = true;
        Settle(rb);
        switch (what)
        {
            case "force": rb.AddForce(new(0, 200)); break;
            case "impulse": rb.AddImpulse(new(3, 5)); break;
            case "velocity": rb.Velocity = new(3, 0); break;
            case "position": o.Transform!.Position = new(5, 4, 0); break;
            case "rotation": o.Transform!.Rotation = new(0, 0, 30); break;
            case "gravity scale": rb.GravityScale = -1; break;
            case "gravity": _world.Gravity = new(0, 5); break;
            case "shape": o.GetComponent<BoxCollider2D>()!.Size = new(1, 0.4f); break;
            case "kind": rb.BodyType = BodyType2D.Kinematic; rb.Velocity = new(1, 0); break;
            case "setting": rb.CanSleep = false; break;
        }
        var before = o.Transform!.Position;
        Steps(1);
        Assert.False(rb.IsAsleep);
        Steps(10);
        if (what != "setting") Assert.NotEqual(before, o.Transform.Position);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("moved")]
    [InlineData("switched off")]
    [InlineData("a trigger now")]
    public void WhenTheFloorGoes_ItFalls(string how)
    {
        var floor = Floor();
        var (o, rb) = Crate("Crate", 0, 0.5f);
        var (_, top) = Crate("Top", 0, 1.5f);
        Settle(rb, top);
        switch (how)
        {
            case "removed": _scene.Remove(floor.Id); break;
            case "moved": floor.Transform!.Position = new(0, -30, 0); break;
            case "switched off": floor.Active = false; break;
            default: floor.GetComponent<BoxCollider2D>()!.IsTrigger = true; break;
        }
        Steps(30);
        Assert.True(Y(o) < -0.5f, $"it hangs in the air at {Y(o)}");
    }

    [Fact]
    public void WhenTheCrateBelowGoes_TheOneOnTopFalls_AndARestingNeighbourFarAwaySleepsOn()
    {
        Floor();
        var (below, a) = Crate("Below", 0, 0.5f);
        var (top, b) = Crate("Top", 0, 1.5f);
        var (_, far) = Crate("Far", 20, 0.5f);
        Settle(a, b, far);
        below.Transform!.Position = new(-10, 0.5f, 0);
        Steps(5);
        Assert.False(b.IsAsleep);
        Assert.True(far.IsAsleep);
        Steps(60);
        Assert.Equal(0.5f, Y(top), 1);
        _scene.Remove(top.Id);
        Steps(1);
        Assert.Equal(2, _world.BodyCount);
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(0.004f)] // slower than what counts as resting
    public void APlatformThatStartsMoving_TakesItsRiderAlong(float speed)
    {
        var (platform, p) = Crate("Platform", 0, 0, BodyType2D.Kinematic, new(4, 1));
        var (rider, r) = Crate("Rider", 0, 1);
        Settle(p, r);
        p.Velocity = new(speed, 0);
        Steps(300);
        Assert.Equal(X(platform), X(rider), 2);
        Assert.Equal(speed * 5, X(rider), 2);

        p.Velocity = Vector2.Zero;
        Settle(p, r);
        float x = X(platform);
        Steps(60, () => platform.Transform!.Position += new Vector3(0.02f, 0, 0)); // moved by blocks
        Assert.Equal(x + 1.2f, X(rider), 1);
    }

    [Fact]
    public void AMotor_KeepsTurningHoweverSlow_AndAHangingCrateRestsAndWakes()
    {
        var (wheel, w) = Crate("Wheel", 0, 10);
        w.CanRotate = true;
        var motor = new HingeJoint2D { UseMotor = true, MotorSpeed = 0.2f, MaxMotorTorque = 1000 };
        wheel.AddComponent(motor);
        var (_, hook) = Crate("Hook", 20, 10, BodyType2D.Kinematic);
        var (crate, c) = Crate("Hanging", 20, 7);
        var rope = new DistanceJoint2D { ConnectedBody = new(hook.GameObject!.Id) };
        crate.AddComponent(rope);
        Settle(c);
        Assert.False(w.IsAsleep);
        Assert.InRange(rope.CurrentForce, 15f, 25f); // it still pulls
        float turned = motor.CurrentAngle;
        Steps(300);
        Assert.Equal(1f, MathF.Abs(motor.CurrentAngle - turned), 1);

        hook.Velocity = new(0, 1);
        Steps(60);
        Assert.False(c.IsAsleep);
        Assert.Equal(8f, Y(crate), 1);

        hook.Velocity = Vector2.Zero;
        Settle(c);
        crate.RemoveComponent(rope);
        Steps(30);
        Assert.True(Y(crate) < 7);
    }

    [Fact]
    public void SleepingAndWaking_ManyTimes_StaysExactAndLeavesNothingBehind()
    {
        Floor();
        var (o, rb) = Crate("Crate", 0, 0.5f);
        for (int round = 0; round < 40; round++)
        {
            Steps(100);
            Assert.True(rb.IsAsleep);
            Assert.Equal(0.5f, Y(o), 1);
            rb.Velocity = new(0, 4);
            Steps(3);
            Assert.False(rb.IsAsleep);
            Assert.True(Y(o) > 0.55f);
            var (extra, _) = Crate("Extra", 5, 0.5f);
            Steps(2);
            _scene.Remove(extra.Id);
        }
        Steps(100);
        Assert.Equal(1, _world.BodyCount);
        Assert.Equal(1, _world.ContactCount);
        Assert.Equal(1, _world.RestingBodyCount);
    }

    private sealed class Listener : Component
    {
        public int Enter, Stay, Exit;
        public override void OnCollisionEnter2D(Collision2D c) => Enter++;
        public override void OnCollisionStay2D(Collision2D c) => Stay++;
        public override void OnCollisionExit2D(Collision2D c) => Exit++;
    }

    [Fact]
    public void TouchingGoesOn_WhileItSleeps()
    {
        var floor = Floor();
        var (o, rb) = Crate("Crate", 0, 0.5f);
        var heard = new Listener();
        o.AddComponent(heard);
        Settle(rb);
        Assert.Equal((1, 0), (heard.Enter, heard.Exit));
        int stay = heard.Stay;
        Steps(10);
        Assert.Equal(stay + 10, heard.Stay);
        _scene.Remove(floor.Id);
        Steps(2);
        Assert.Equal((1, 1), (heard.Enter, heard.Exit));
    }

    [Fact]
    public void ThingsThatMayNotSleep_NeverDo_AndTheSettingIsSaved()
    {
        Floor();
        var (_, rb) = Crate("Crate", 0, 0.5f);
        rb.CanSleep = false;
        Steps(200);
        Assert.False(rb.IsAsleep);

        static Rigidbody2D Read(string text)
        {
            var issues = new Tessera.Validation.IssueList();
            var scene = new SceneSerializer().Deserialize(text, issues);
            Assert.False(issues.HasErrors);
            return scene!.Objects.Single(o => o.Name == "Crate").GetComponent<Rigidbody2D>()!;
        }
        var text = new SceneSerializer().Serialize(_scene);
        Assert.False(Read(text).CanSleep);
        // A project from before the setting existed: its bodies may rest.
        var json = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        Strip(json);
        Assert.DoesNotContain("canSleep", json.ToJsonString());
        Assert.True(Read(json.ToJsonString()).CanSleep);

        static void Strip(System.Text.Json.Nodes.JsonNode? node)
        {
            if (node is System.Text.Json.Nodes.JsonArray list) foreach (var n in list) Strip(n);
            if (node is not System.Text.Json.Nodes.JsonObject o) return;
            o.Remove("canSleep");
            foreach (var (_, n) in o) Strip(n);
        }
    }

    [Fact]
    public void APauseChangesNothing()
    {
        Floor();
        var (o, rb) = Crate("Crate", 0, 0.5f);
        Settle(rb);
        for (int i = 0; i < 50; i++) _world.SyncTransforms(); // questions about the world while the game stands still
        Assert.True(ReferenceEquals(_world.Raycast(new(0, 5), new(0, -1), 10)?.Object, o));
        Steps(1);
        Assert.True(rb.IsAsleep);
        Assert.True(rb.IsGrounded);
    }
}
