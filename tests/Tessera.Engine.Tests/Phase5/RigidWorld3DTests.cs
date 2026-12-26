using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Physics3D;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase5;

/// <summary>3D physics with turning, the one new projects use. Expected distances come from the formulas, not from an earlier run.</summary>
public sealed class RigidWorld3DTests : IDisposable
{
    private const float Dt = 1f / 60;
    private readonly Scene _scene = new("P") { Dimension = SceneDimension.ThreeD };
    private readonly RigidWorld3D _world;
    private readonly List<string> _heard = [];

    public RigidWorld3DTests() => _world = new RigidWorld3D(_scene, new Vector3(0, -20, 0));
    public void Dispose() => _world.Dispose();

    private void Steps(int n, Action? each = null) { for (int i = 0; i < n; i++) { each?.Invoke(); _world.Step(Dt); } }

    private GameObject Make(string name, Vector3 at, Collider3D shape, Rigidbody3D? body = null, Vector3? turned = null)
    {
        var o = _scene.CreateObject(name);
        o.Transform!.Position = at;
        o.Transform.Rotation = turned ?? Vector3.Zero;
        o.AddComponent(shape);
        if (body is not null) o.AddComponent(body);
        o.AddComponent(new Ear { Heard = _heard });
        return o;
    }

    private GameObject Floor() => Make("Floor", new(0, -0.5f, 0), new BoxCollider3D { Size = new(100, 1, 100) });
    private static Rigidbody3D Rolls() => new() { CanRotate = true, AngularDamping = 0 };
    private static Rigidbody3D Lift(Vector3 v = default) => new() { BodyType = BodyType3D.Kinematic, Velocity = v };
    private static Vector3 At(GameObject o) => o.Transform!.Position;
    private static Rigidbody3D Body(GameObject o) => o.GetComponent<Rigidbody3D>()!;
    private static float Tilt(GameObject o) => MathF.Acos(Math.Clamp(Vector3.Transform(Vector3.UnitY, Space3D.ToQuaternion(o.Transform!.Rotation)).Y, -1, 1)) * 180 / MathF.PI;

    private sealed class Ear : Component
    {
        public required List<string> Heard;
        public Collision3D? Last;
        private void Note(string what, Collision3D c) { Last = c; Heard.Add($"{GameObject!.Name} {what} {c.Other.Name}"); }
        public override void OnCollisionEnter3D(Collision3D c) => Note("hits", c);
        public override void OnCollisionExit3D(Collision3D c) => Note("leaves", c);
        public override void OnTriggerEnter3D(Collision3D c) => Note("enters", c);
        public override void OnTriggerExit3D(Collision3D c) => Note("exits", c);
    }

    private int Count(string what) => _heard.Count(h => h == what);

    // ---- turning ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.3f, 2.4f)]
    [InlineData(0.9f, 0f)]
    public void ACrateOnARamp_SlidesByItsFriction(float friction, float metres)
    {
        Make("Ramp", Vector3.Zero, new BoxCollider3D { Size = new(30, 1, 6), Friction = friction }, turned: new(0, 0, 30));
        var up = Vector3.Transform(Vector3.UnitY, Space3D.ToQuaternion(new(0, 0, 30)));
        var crate = Make("Crate", up, new BoxCollider3D { Friction = friction }, Rolls(), new(0, 0, 30));
        Steps(60);
        Assert.InRange((At(crate) - up).Length(), metres - 0.12f, metres + 0.12f); // ½·g·(sin 30° − friction·cos 30°)
    }

    [Fact]
    public void ABall_RollsDownARamp_AndACrate_TipsOverAnEdge()
    {
        Make("Ramp", new(0, 9, 20), new BoxCollider3D { Size = new(30, 1, 6), Friction = 0.8f }, turned: new(0, 0, 20));
        var up = Vector3.Transform(Vector3.UnitY, Space3D.ToQuaternion(new(0, 0, 20)));
        var ball = Make("Ball", up + new Vector3(0, 9, 20), new SphereCollider3D { Friction = 0.8f }, Rolls());
        Floor();
        Make("Table", new(0, 1, 0), new BoxCollider3D { Size = new(4, 2, 4) });
        var crate = Make("Crate", new(2.2f, 2.5f, 0), new BoxCollider3D(), Rolls());
        float most = 0;
        Steps(60, () => most = MathF.Max(most, Tilt(crate)));
        Assert.InRange((At(ball) - up - new Vector3(0, 9, 20)).Length(), 2.25f, 2.6f);              // 5/7 of sliding: 2.44 m
        Assert.InRange(MathF.Abs(Body(ball).AngularVelocity.Z) * MathF.PI / 180, 9, 10.5f);
        Steps(120, () => most = MathF.Max(most, Tilt(crate)));
        Assert.True(most > 60, $"tipped {most}°");
        Assert.InRange(At(crate).Y, 0.4f, 0.6f);
    }

    [Fact]
    public void WithoutCanRotate_ItStaysUpright_ButWalksUpRampsAndSteps()
    {
        Floor();
        Make("Ramp", new(6.2f, 2, 0), new BoxCollider3D { Size = new(12, 1, 4) }, turned: new(0, 0, 30));
        for (int i = 0; i < 10; i++) Make($"Step {i}", new(2.5f + i, 0.125f * (i + 1), 20), new BoxCollider3D { Size = new(1, 0.25f * (i + 1), 4) });
        var a = Make("A", new(-2, 1, 0), new CapsuleCollider3D { Friction = 0, Radius = 0.4f }, new Rigidbody3D());
        var b = Make("B", new(0, 1, 20), new CapsuleCollider3D { Friction = 0, Radius = 0.4f }, new Rigidbody3D());
        float top = 0;
        Steps(170, () =>
        {
            foreach (var o in new[] { a, b }) Body(o).Velocity = new(4, Body(o).Velocity.Y, 0);
            top = MathF.Max(top, At(b).Y - 1);
        });
        Assert.InRange(At(a).Y - 1, 3, 5);
        Assert.InRange(top, 2.3f, 2.8f);
        Assert.Equal((Vector3.Zero, Vector3.Zero), (a.Transform!.Rotation, b.Transform!.Rotation));
    }

    [Fact]
    public void Towers_Stand_AndEverythingFallsAsleep()
    {
        Floor();
        var tower = Enumerable.Range(0, 10).Select(i => Make($"C{i}", new(0, 0.5f + i, 0), new BoxCollider3D(), Rolls())).ToList();
        Steps(900);
        Assert.InRange(At(tower[9]).Y, 9.3f, 9.55f);
        Assert.InRange(new Vector2(At(tower[9]).X, At(tower[9]).Z).Length(), 0, 0.2f);
        Assert.Equal(0, _world.AwakeCount);
        Assert.All(tower, c => Assert.True(Body(c).IsGrounded)); // also while they sleep
        Assert.DoesNotContain(_heard, h => h.Contains("leaves"));
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.8f)]
    [InlineData(1f)]
    public void ABall_BouncesBackAsHighAsItsBounciness(float bounce)
    {
        Floor();
        var ball = Make("Ball", new(0, 5.5f, 0), new SphereCollider3D { Bounciness = bounce }, new Rigidbody3D());
        bool hit = false;
        float top = 0;
        Steps(110, () => { hit |= Body(ball).Velocity.Y > 0.5f; if (hit && Body(ball).Velocity.Y >= 0) top = MathF.Max(top, At(ball).Y - 0.5f); });
        Assert.InRange(top, 5 * bounce * bounce * 0.86f - 0.05f, 5 * bounce * bounce + 0.15f);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(300)]
    public void AFastBall_DoesNotPassAThinWall(float speed)
    {
        _world.Gravity = Vector3.Zero;
        Make("Wall", new(10.03f, 0, 0), new BoxCollider3D { Size = new(0.1f, 10, 10) });
        var ball = Make("Ball", default, new SphereCollider3D { Radius = 0.1f }, new Rigidbody3D { Velocity = new(speed, 0, 0) });
        Steps(40);
        Assert.True(At(ball).X < 10, $"at {At(ball)}");
        Assert.Equal(1, Count("Wall hits Ball"));
    }

    [Fact]
    public void AnOffCentreShape_TurnsAroundTheMiddleOfItsWeight()
    {
        _world.Gravity = Vector3.Zero;
        var o = Make("Bat", new(1, 2, 3), new BoxCollider3D { Center = new(2, 0, 0) }, Rolls());
        Body(o).AngularVelocity = new(0, 0, 90);
        Steps(60);
        var q = Space3D.ToQuaternion(o.Transform!.Rotation);
        Assert.InRange(o.Transform.Rotation.Z, 88, 92);
        Assert.True((At(o) + Vector3.Transform(new(2, 0, 0), q) - new Vector3(3, 2, 3)).Length() < 0.03f, $"at {At(o)}");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void Gravity_CanBeDifferentForEachThing_AlsoAfterItGotANewShape(float scale)
    {
        var o = Make("O", default, new BoxCollider3D(), new Rigidbody3D { GravityScale = scale });
        Steps(60);
        Assert.InRange(At(o).Y, -10.3f * scale - 0.1f - (scale < 0 ? 10.3f * -scale * 0.06f : 0), -9.7f * scale + 0.1f + (scale < 0 ? 0.7f : 0));
        o.GetComponent<BoxCollider3D>()!.Size = new(2);
        Steps(30);
        Assert.InRange(Body(o).Velocity.Y, -30 * scale - 0.05f, -30 * scale + 0.05f);
    }

    [Fact]
    public void SlowingDown_TakesAShareOfTheSpeed_AlsoOfTheTurning()
    {
        _world.Gravity = Vector3.Zero;
        var o = Make("O", default, new BoxCollider3D(), new Rigidbody3D { CanRotate = true, LinearDamping = 5, AngularDamping = 5, Velocity = new(10, 0, 0), AngularVelocity = new(0, 100, 0) });
        Steps(60);
        Assert.InRange(At(o).X, 1.7f, 2.1f);                    // 10 / 5
        Assert.InRange(o.Transform!.Rotation.Y, 17, 21);        // 100 / 5
        Assert.InRange(Body(o).Velocity.X, 0, 0.1f);
    }

    [Fact]
    public void AForce_WorksFromTheFirstStep()
    {
        _world.Gravity = Vector3.Zero;
        var o = Make("O", default, new BoxCollider3D(), new Rigidbody3D { Mass = 2 });
        Steps(60, () => Body(o).AddForce(new(6, 0, 0)));
        Assert.InRange(Body(o).Velocity.X, 2.99f, 3.01f);
    }

    // ---- moving things ----------------------------------------------------------------------------------------------

    [Fact]
    public void ALift_TakesAlongWhatSleepsOnIt()
    {
        Floor();
        var lift = Make("Lift", new(0, 0.2f, 0), new BoxCollider3D { Size = new(4, 0.4f, 4), Friction = 0.8f }, Lift());
        var crate = Make("Crate", new(0, 0.9f, 0), new BoxCollider3D { Friction = 0.8f }, Rolls());
        Steps(300);
        Assert.Equal(0, _world.AwakeCount);
        Body(lift).Velocity = new(0, 2, 0);
        Steps(120);
        Assert.InRange(At(crate).Y - At(lift).Y, 0.65f, 0.75f);
        Body(lift).Velocity = new(0, -2, 0);
        Steps(60);
        Assert.InRange(At(crate).Y - At(lift).Y, 0.65f, 0.85f);
        Body(lift).Velocity = new(2, 0, 0);
        Steps(120);
        Assert.InRange(At(crate).X, 3.4f, 4.1f);
        Body(lift).Velocity = Vector3.Zero;
        Body(lift).AngularVelocity = new(0, 90, 0);
        Steps(60);
        Assert.InRange(lift.Transform!.Rotation.Y, 89, 91);
        Assert.InRange(crate.Transform!.Rotation.Y, 60, 95);
    }

    [Fact]
    public void SleepingThings_WakeUp_WhenTheGroundGoes_OrTheyArePushed()
    {
        var floor = Floor();
        var table = Make("Table", new(0, 1, 0), new BoxCollider3D { Size = new(1, 2, 1) });
        var crate = Make("Crate", new(0, 2.5f, 0), new BoxCollider3D(), Rolls());
        var other = Make("Other", new(5, 0.5f, 0), new BoxCollider3D(), Rolls());
        var third = Make("Third", new(9, 0.5f, 0), new BoxCollider3D(), Rolls());
        Steps(200);
        Assert.Equal(0, _world.AwakeCount);
        _scene.Remove(table.Id);
        Body(other).AddImpulse(new(0, 6, 0));
        Body(third).AddForce(new(900, 0, 0));
        Steps(10);
        Assert.True(At(other).Y > 0.8f && At(third).X > 9.5f);
        Steps(50);
        Assert.InRange(At(crate).Y, 0.45f, 0.55f);
        floor.Active = false;
        Steps(60);
        Assert.True(At(crate).Y < -3);
    }

    [Fact]
    public void BlocksCanPutAndTurnThings_AtAnyMoment()
    {
        Floor();
        var crate = Make("Crate", new(0, 0.5f, 0), new BoxCollider3D(), Rolls());
        Steps(200);
        crate.Transform!.Position = new(10, 5, 0);
        crate.Transform.Rotation = new(0, 45, 0);
        Steps(1);
        Assert.InRange(At(crate).Y, 4.9f, 5);
        Steps(120);
        Assert.InRange(At(crate).Y, 0.45f, 0.55f);
        Assert.InRange(crate.Transform.Rotation.Y, 40, 50);
        crate.Transform.Scale = new(2);             // grows: it is lifted out of the ground
        Steps(120);
        Assert.InRange(At(crate).Y, 0.9f, 1.1f);
        crate.GetComponent<BoxCollider3D>()!.Size = new(1, 0.5f, 1);
        Steps(120);
        Assert.InRange(At(crate).Y, 0.4f, 0.6f);
    }

    [Fact]
    public void ThingsInsideOtherThings_KeepTheirPlaceInTheWorld()
    {
        Floor();
        var parent = _scene.CreateObject("Group");
        parent.Transform!.Position = new(3, 1, 2);
        parent.Transform.Rotation = new(0, 90, 0);
        parent.Transform.Scale = new(2);
        var crate = Make("Crate", new(0, 1, 1), new BoxCollider3D { Size = new(0.5f) }, Rolls());
        crate.ParentId = parent.Id;
        var start = _scene.GetWorldMatrix(crate).Translation;
        Steps(120);
        var end = _scene.GetWorldMatrix(crate).Translation;
        Assert.InRange(end.Y, 0.45f, 0.55f);
        Assert.True(new Vector2(end.X - start.X, end.Z - start.Z).Length() < 0.05f, $"{start} -> {end}");
        parent.Transform.Position += new Vector3(0, 0, 5); // takes it along
        Steps(2);
        Assert.InRange(_scene.GetWorldMatrix(crate).Translation.Z - end.Z, 4.9f, 5.1f);
    }

    // ---- touching ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ATrigger_SeesEveryoneComeAndGo_Once_AlsoWhenTheySleep()
    {
        Floor();
        Make("Zone", new(0, 1.5f, 0), new BoxCollider3D { Size = new(3), IsTrigger = true });
        var crate = Make("Crate", new(0, 0.5f, 0), new BoxCollider3D(), Rolls());
        Steps(300);
        Assert.Equal((1, 1, 0), (Count("Zone enters Crate"), Count("Crate enters Zone"), Count("Zone exits Crate")));
        Body(crate).Velocity = new(8, 5, 0);
        Steps(120);
        Assert.Equal((1, 1, 1), (Count("Zone enters Crate"), Count("Zone exits Crate"), Count("Crate exits Zone")));
        Assert.DoesNotContain("Zone enters Floor", _heard); // neither of them can move
    }

    [Fact]
    public void ATurnedTrigger_IsTurned_AndTwoTriggersSeeEachOther()
    {
        _world.Gravity = Vector3.Zero;
        Make("Beam", default, new BoxCollider3D { Size = new(10, 0.2f, 1), IsTrigger = true }, turned: new(0, 0, 45));
        Make("On", new(3, 3, 0), new SphereCollider3D { Radius = 0.2f }, new Rigidbody3D());
        Make("Off", new(3, 0, 0), new SphereCollider3D { Radius = 0.2f }, new Rigidbody3D()); // inside the box around it
        Make("Coin", new(-2, -2, 0), new SphereCollider3D { Radius = 0.2f, IsTrigger = true }, Lift());
        Steps(3);
        Assert.Equal((1, 0, 1), (Count("Beam enters On"), Count("Beam enters Off"), Count("Beam enters Coin")));
    }

    [Fact]
    public void Hits_AreReportedOnce_WithWhereAndHowHard()
    {
        Floor();
        var crate = Make("Crate", new(2, 5.5f, 0), new BoxCollider3D(), Rolls());
        Steps(200);
        Assert.Equal((1, 1, 0), (Count("Crate hits Floor"), Count("Floor hits Crate"), Count("Crate leaves Floor")));
        var c = crate.GetComponent<Ear>()!.Last!;
        Assert.InRange(c.Normal.Y, 0.95f, 1);          // from the floor to the crate
        Assert.InRange(c.Point.Y, -0.1f, 0.2f);
        Assert.InRange(c.Point.X, 1.4f, 2.6f);
        Assert.InRange(-c.RelativeVelocity.Y, 13.5f, 15); // √(2·20·5) = 14.1
        Assert.InRange(_scene.FindByName("Floor")!.GetComponent<Ear>()!.Last!.Normal.Y, -1, -0.95f);
        Body(crate).Velocity = new(0, 8, 0);
        Steps(10);
        Assert.Equal(1, Count("Crate leaves Floor"));
        _scene.Remove(crate.Id);
        Steps(5);
        Assert.Equal(0, _world.ContactCount);
    }

    [Fact]
    public void AMovingWall_ReportsWhatItRunsInto()
    {
        Make("Post", new(3, 0, 0), new BoxCollider3D());
        Make("Gate", default, new BoxCollider3D(), Lift(new(2, 0, 0)));
        Steps(300);
        Assert.Equal((1, 1), (Count("Gate hits Post"), Count("Post leaves Gate")));
    }

    [Fact]
    public void WhatIsDeletedWhileItTouches_CausesNoProblem()
    {
        Floor();
        for (int i = 0; i < 20; i++) Make($"C{i}", new(i * 0.4f, 1 + i, 0), new BoxCollider3D(), Rolls()).AddComponent(new Vanish());
        Steps(300);
        Assert.Single(_scene.Objects);
        Assert.Equal((0, 1), (_world.ContactCount, _world.ShapeCount));
    }

    private sealed class Vanish : Component
    {
        public override void OnCollisionEnter3D(Collision3D c) { if (GameObject is { Scene: { } s } me) s.Remove(me.Id); }
    }

    [Fact]
    public void TheProfiler_ListsWhatTouchesTheMost()
    {
        Floor();
        for (int i = 0; i < 3; i++) Make($"C{i}", new(i * 3, 0.5f, 0), new BoxCollider3D(), Rolls());
        Steps(5);
        _scene.Services = new GameServices { Physics3D = _world };
        var counts = Tessera.Debugging.ProfileChannel.Count(_scene);
        Assert.Equal((3, 3, "Floor", 3), (counts.Bodies, counts.Contacts, counts.Touching[0].Name, counts.Touching[0].Touches));
        Assert.Equal(4, counts.Touching.Count);
    }

    // ---- questions --------------------------------------------------------------------------------------------------

    [Fact]
    public void Rays_SeeTurnedShapes_LayersAndWhatMovedJustNow()
    {
        var box = Make("Box", new(10, 0, 0), new BoxCollider3D { Size = new(2), Layer = 3 }, turned: new(0, 45, 0));
        Make("Zone", new(5, 0, 0), new BoxCollider3D { IsTrigger = true });
        var hit = _world.Raycast(default, new(9, 0, 0), 100); // before the first step
        Assert.InRange(hit!.Value.Distance, 10 - MathF.Sqrt(2) - 0.01f, 10 - MathF.Sqrt(2) + 0.01f);
        Assert.Same(box, hit.Value.Object);
        Assert.Null(_world.Raycast(default, Vector3.UnitX, 8));
        Assert.Null(_world.Raycast(default, Vector3.UnitX, 100, layerMask: 1));
        Assert.NotNull(_world.Raycast(default, Vector3.UnitX, 100, layerMask: 1 << 3));
        Assert.Null(_world.Raycast(default, Vector3.UnitX, 100, ignore: box));
        box.Transform!.Position = new(0, 0, 20);
        Assert.Null(_world.Raycast(default, Vector3.UnitX, 100));
        Assert.Contains(box, _world.OverlapSphere(new(0, 0, 18.8f), 0.3f));   // a corner is there, the side is not
        Assert.Empty(_world.OverlapSphere(new(0.9f, 0, 19), 0.1f));
        Assert.Empty(_world.OverlapSphere(new(5, 0, 0), 0.1f));
        Assert.Single(_world.OverlapSphere(new(5, 0, 0), 0.1f, includeTriggers: true));
        Assert.Null(_world.Raycast(new(float.NaN, 0, 0), Vector3.UnitX, 5));
    }

    // ---- never break ------------------------------------------------------------------------------------------------

    [Fact]
    public void StrangeNumbers_DoNotSpread()
    {
        Floor();
        var good = Make("Good", new(20, 3, 0), new BoxCollider3D(), Rolls());
        Make("Flat", new(0, 2, 0), new BoxCollider3D { Size = default }, Rolls());
        Make("Inside out", new(3, 2, 0), new BoxCollider3D { Size = new(-1, 1, 1) }, Rolls());
        Make("No radius", new(6, 2, 0), new CapsuleCollider3D { Radius = 0, Height = 0 }, Rolls());
        Make("No speed", new(9, 2, 0), new BoxCollider3D(), new Rigidbody3D { Velocity = new(float.NaN) });
        Make("No weight", new(12, 2, 0), new BoxCollider3D(), new Rigidbody3D { Mass = 0, CanRotate = true });
        Make("Too fast", new(15, 2, 0), new BoxCollider3D(), new Rigidbody3D { Velocity = new(1e30f, 0, 0) });
        Make("Nowhere", new(float.NaN, 0, 0), new BoxCollider3D(), Rolls());
        for (int i = 0; i < 30; i++) Make($"Same {i}", new(-20, 1, 0), new BoxCollider3D(), Rolls());
        Steps(200);
        Assert.InRange(At(good).Y, 0.45f, 0.55f);
        Assert.All(_scene.Objects.Where(o => o.Name != "Nowhere"), o => Assert.True(float.IsFinite(At(o).Length()), $"{o.Name} {At(o)}"));
    }

    [Fact]
    public void TheSameGame_GivesTheSameResult()
    {
        static string Play()
        {
            var scene = new Scene("S") { Dimension = SceneDimension.ThreeD };
            using var world = new RigidWorld3D(scene, new(0, -20, 0));
            var random = new Random(3);
            void Box(Vector3 at, Vector3 size, bool moves)
            {
                var o = scene.CreateObject("B");
                o.Transform!.Position = at;
                o.AddComponent(new BoxCollider3D { Size = size });
                if (moves) o.AddComponent(Rolls());
            }
            Box(new(0, -0.5f, 0), new(50, 1, 50), false);
            for (int i = 0; i < 80; i++) Box(new((float)random.NextDouble() * 3, 1 + i * 0.6f, (float)random.NextDouble() * 3), Vector3.One, true);
            for (int i = 0; i < 240; i++) world.Step(Dt);
            return string.Join("|", scene.Objects.Select(o => $"{At(o)}{o.Transform!.Rotation}"));
        }
        Assert.Equal(Play(), Play());
    }

    [Fact]
    public void Rotations_SurviveTheWayThereAndBack()
    {
        var random = new Random(1);
        var turns = Enumerable.Range(0, 300).Select(_ => new Vector3((float)random.NextDouble() * 360 - 180, (float)random.NextDouble() * 360 - 180, (float)random.NextDouble() * 360 - 180))
            .Concat([new(30, 90, 20), new(-40, -90, 10), new(90, 0, 0), new(0, 180, 0), new(180, 0, 180)]);
        foreach (var r in turns)
        {
            var matrix = new Transform { Rotation = r }.LocalMatrix;
            var back = new Transform { Rotation = Space3D.ToDegrees(Space3D.ToQuaternion(r)) }.LocalMatrix;
            foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            {
                var want = Vector3.TransformNormal(axis, matrix);
                Assert.True((want - Vector3.Transform(axis, Space3D.ToQuaternion(r))).Length() < 1e-3f, $"{r} as a quaternion");
                Assert.True((want - Vector3.TransformNormal(axis, back)).Length() < 3e-3f, $"{r} there and back");
            }
        }
    }

    [Fact]
    public void TheSetting_IsOnForNewProjects_AndLeftOutOfOlderOnes()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", "blank");
        var text = File.ReadAllText(project.ProjectFilePath);
        Assert.Contains("\"realistic3D\": true", text);
        var issues = new IssueList();
        Assert.True(ProjectSettings.Deserialize(text, issues)!.Physics.Realistic3D);
        var older = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        ((System.Text.Json.Nodes.JsonObject)older["physics"]!).Remove("realistic3D");
        var old = ProjectSettings.Deserialize(older.ToJsonString(), issues)!;
        Assert.False(old.Physics.Realistic3D);
        Assert.DoesNotContain("realistic3D", old.Serialize());
        Assert.Empty(issues.Items);
    }
}
