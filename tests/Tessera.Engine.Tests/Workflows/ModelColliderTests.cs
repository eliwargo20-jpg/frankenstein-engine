using System.Diagnostics;
using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>Levels that are one model: houses to walk into and hills to walk on, in played games.</summary>
public sealed class ModelColliderTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static GameOnDisk Yard()
    {
        var g = new GameOnDisk(SceneDimension.ThreeD);
        g.Object("Ground", 0, -0.5f, 0, new BoxCollider3D { Size = new(60, 1, 60) });
        return g;
    }

    private static GameObject Level(GameOnDisk g, LevelModel model, string name = "House", Vector3 at = default, params Component[] more)
    {
        model.Save(g, name);
        return g.Object(name, at.X, at.Y, at.Z, [new MeshRenderer { Model = new AssetRef(name) }, new ModelCollider3D(), .. more]);
    }

    private static GameObject Hero(GameOnDisk g, float x, float y, float z) => g.Object("Hero", x, y, z,
        new Rigidbody3D(), new CapsuleCollider3D { Radius = 0.35f, Height = 1.6f, Center = new(0, 0.8f, 0) }, new CharacterController3D { CameraRelative = false, MoveSpeed = 4 });

    private static GameObject Ball(GameOnDisk g, float x, float y, float z, Vector3 speed = default, float radius = 0.25f) =>
        g.Object("Ball", x, y, z, new Rigidbody3D { CanRotate = true, Velocity = speed, AngularDamping = 0 }, new SphereCollider3D { Radius = radius });

    private static void Hold(GameOnDisk g, Key key, int frames, Action? each = null) { g.Keys.SetKey(key, true); g.Frames(frames, each); g.Keys.SetKey(key, false); }

    [Theory]
    [InlineData(0, true)]   // straight through the door
    [InlineData(1.8f, false)] // next to it
    public void OneWalksThroughTheDoorOfAHouse_ButNotThroughItsWall(float x, bool inside)
    {
        using var g = Yard();
        Level(g, LevelModel.House());
        Hero(g, x, 0, 6);
        g.Play();
        Hold(g, Key.W, 180);
        var at = g.At("Hero");
        if (inside) Assert.InRange(at.Z, 0.43f, 0.47f); // the wall inside
        else Assert.InRange(at.Z, 3.33f, 3.37f);
        Assert.InRange(at.Y, -0.02f, 0.02f);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void ATurnedAndMirroredHouse_HasItsDoorWhereItIsDrawn()
    {
        using var g = Yard();
        var house = Level(g, LevelModel.House());
        house.Transform!.Rotation = new(0, 90, 0); // the door looks to +x now
        house.Transform.Scale = new(-1, 1, 1);     // and the way past the wall inside is on the other side
        g.Play().Frames(1);
        var world = g.Run.Scene.Services!.Physics3D!;
        Assert.InRange(world.Raycast(new(6, 1, 0), -Vector3.UnitX, 20)!.Value.Distance, 5.89f, 5.91f); // in at the door, up to the wall inside
        var wall = world.Raycast(new(6, 1, 2), -Vector3.UnitX, 20)!.Value;
        Assert.InRange(wall.Distance, 2.99f, 3.01f);
        Assert.True(wall.Normal.X > 0.99f);
        // The opening at x = -3 to -1.4 of the model is mirrored to +1.4..2.8, and turned by 90 degrees that is z = -2.8..-1.4.
        Assert.InRange(world.Raycast(new(1, 1, -2), -Vector3.UnitX, 20)!.Value.Distance, 3.79f, 3.81f);
        Assert.InRange(world.Raycast(new(1, 1, 2), -Vector3.UnitX, 20)!.Value.Distance, 0.89f, 0.91f);
    }

    [Fact]
    public void ABallRollsOverAGroundOfManyTriangles_LikeOverASmoothFloor()
    {
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        Level(g, new LevelModel().Ground(10, 40, (_, _) => 0), "Ground");
        Ball(g, -8, 0.25f, 0.13f, new(5, 0, 0.7f));
        g.Play();
        float highest = 0, lowest = 1;
        g.Frames(150, () => { highest = MathF.Max(highest, g.At("Ball").Y); lowest = MathF.Min(lowest, g.At("Ball").Y); });
        Assert.InRange(lowest, 0.23f, 0.25f);
        Assert.InRange(highest, 0.249f, 0.262f);
        var end = g.At("Ball");
        // Sliding turns into rolling at 5/7 of the speed; no edge may turn it aside.
        Assert.InRange((end.Z - 0.13f) / (end.X + 8), 0.13f, 0.15f);
        Assert.InRange(end.X, 0.8f, 2.5f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AWallWithoutABackSide_HoldsFromBothSides(int side)
    {
        using var g = Yard();
        var wall = g.Object("Wall", 0, 1.5f, 0, new MeshRenderer { Shape = PrimitiveShape.Plane }, new ModelCollider3D());
        wall.Transform!.Rotation = new(90, 0, 0);
        wall.Transform.Scale = new(6, 1, 3);
        Hero(g, 0.3f, 0, 3 * side);
        g.Play();
        Hold(g, side > 0 ? Key.W : Key.S, 120);
        Assert.InRange(g.At("Hero").Z * side, 0.33f, 0.37f);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    public void SomethingFast_DoesNotFallThroughAThinSurface(float speed)
    {
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        Level(g, new LevelModel().Ground(10, 20, (x, z) => 0.1f * MathF.Sin(x) * MathF.Cos(z)), "Ground");
        Ball(g, 0.3f, 9, 0.2f, new(0, -speed, 0), 0.1f);
        g.Play();
        g.Frames(120);
        Assert.InRange(g.At("Ball").Y, 0, 1);
    }

    [Fact]
    public void SomethingThatFalls_UsesTheBoxAroundItsModel()
    {
        using var g = Yard();
        var o = g.Object("Pill", 0, 4, 0, new MeshRenderer { Shape = PrimitiveShape.Capsule }, new ModelCollider3D(), new Rigidbody3D { CanRotate = true });
        o.Transform!.Rotation = new(0, 0, 90);
        g.Play().Frames(120);
        Assert.InRange(g.At("Pill").Y, 0.48f, 0.51f); // it lies on its side and doesn't roll
    }

    [Fact]
    public void AModelMovedByBlocks_TakesItsShapeAlong_AndChangesWithIt()
    {
        using var g = Yard();
        var house = Level(g, LevelModel.House());
        g.Script(house, "house", "when message(\"away\") { movement.setY(50) }\nwhen message(\"big\") { movement.setY(0)\n motion3d.setScaleOf(\"me\", vectors.make(2, 2, 2)) }");
        g.Play().Frames(2);
        float Far() => g.Run.Scene.Services!.Physics3D!.Raycast(new(2, 1, 20), -Vector3.UnitZ, 100)?.Distance ?? -1;
        Assert.InRange(Far(), 16.99f, 17.01f);
        g.Send("away");
        g.Frames(2);
        Assert.Equal(-1, Far());
        g.Send("big");
        g.Frames(2);
        Assert.InRange(Far(), 13.99f, 14.01f);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void AGhostRoom_NoticesWhoComesIn_AndALiftThatIsAModelCarries()
    {
        using var g = Yard();
        var lift = Level(g, new LevelModel().Box(-1, 0, -1, 1, 0.2f, 1), "Lift", new(0, 0.1f, 0), new Rigidbody3D { BodyType = BodyType3D.Kinematic, Velocity = new(0, 1, 0) });
        Ball(g, 0, 0.6f, 0);
        var room = g.Object("Room", 0, 3, 0, new MeshRenderer { Shape = PrimitiveShape.Cube, Visible = false }, new ModelCollider3D { IsTrigger = true });
        room.Transform!.Scale = new(2, 1, 2);
        g.Script(room, "room", "var n = 0\nwhen triggerEnter(\"\") { n += 1 }");
        g.Play().Frames(170);
        Assert.InRange(g.At("Ball").Y - g.At("Lift").Y, 0.42f, 0.47f);
        Assert.True(g.At("Lift").Y > 2.8f);
        Assert.True(g.Number("Room", "n") >= 1);
        Assert.NotNull(lift);
    }

    [Fact]
    public void InAnOlderProject_AModelIsTheBoxAroundIt()
    {
        using var g = Yard();
        g.Project.Settings.Physics.Realistic3D = false;
        g.Project.SaveSettings();
        Level(g, LevelModel.House());
        Hero(g, 0, 0, 6);
        g.Play();
        Hold(g, Key.W, 180);
        Assert.InRange(g.At("Hero").Z, 3.3f, 3.4f);
    }

    [Fact]
    public void Checking_TellsWhatCantWork()
    {
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        string[] Check()
        {
            var issues = new Validation.IssueList();
            Physics3DValidation.Validate(g.Scene, issues);
            return issues.Items.Select(i => i.Code).ToArray();
        }
        var o = g.Object("House", 0, 0, 0, new ModelCollider3D(), new FirstPersonCamera());
        Assert.Equal(["TS1717", "TS1719"], Check());
        o.AddComponent(new MeshRenderer());
        o.AddComponent(new Camera());
        Assert.Empty(Check());
        o.AddComponent(new Rigidbody3D());
        o.AddComponent(new CameraFollow3D());
        Assert.Equal(["TS1718", "TS1720"], Check());
        o.GetComponent<Rigidbody3D>()!.BodyType = BodyType3D.Kinematic;
        o.GetComponent<ModelCollider3D>()!.IsTrigger = true;
        Assert.Equal(["TS1718", "TS1720"], Check());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneCanStepOffTheRimOfAFloor(bool closed)
    {
        // A floor a little higher than the ground, in one model with it. Its rim must not hold someone who comes from above.
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        var level = new LevelModel().Ground(10, 20, (_, _) => 0);
        if (closed) level.Box(-3, -0.2f, -3, 3, 0.04f, 3); else level.OpenBox(-3, -0.2f, -3, 3, 0.04f, 3);
        level.Save(g, "level");
        g.Object("Level", 0, 0, 0, new MeshRenderer { Model = new AssetRef("level") }, new ModelCollider3D { Friction = 0 });
        g.Script(g.Object("Hero", 0.3f, 0.9f, 0, new Rigidbody3D(), new CapsuleCollider3D { Radius = 0.35f, Height = 1.6f, Friction = 0 }), "hero", "when gameStarts { forever { motion3d.walk(vectors.make(0, 0, 1), 3) } }");
        g.Play().Frames(120);
        Assert.InRange(g.At("Hero").Z, 5.5f, 6.1f);
        Assert.InRange(g.At("Hero").Y, 0.75f, 0.85f);
    }

    [Fact]
    public void ABigLevel_StartsQuickly_AndCostsLittleWhilePlaying()
    {
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        var hills = new LevelModel().Ground(100, 220, (x, z) => 2 * MathF.Sin(x / 9) * MathF.Cos(z / 7));
        Level(g, hills, "Hills");
        for (int i = 0; i < 20; i++) Ball(g, i * 2 - 20, 6, i - 10);
        g.Play();
        var watch = Stopwatch.StartNew();
        g.Frames(1);
        g.Frames(1);
        double first = watch.Elapsed.TotalMilliseconds;
        double slowest = 0, sum = 0;
        g.Frames(120, () => { double ms = g.Run.Runner.PhysicsMs; slowest = Math.Max(slowest, ms); sum += ms; });
        output.WriteLine($"{hills.Triangles} triangles: ready after {first:F0} ms, then {sum / 120:F2} ms on average, slowest {slowest:F1} ms, {GC.GetTotalMemory(false) / 1_000_000} MB");
        Assert.True(first < 8000 && sum / 120 < 10);
    }

    // ---- finding a way

    private static void Bot(GameOnDisk g, float x, float y, float z, string to)
    {
        var o = g.Object("Bot", x, y, z, new Rigidbody3D(), new CapsuleCollider3D { Radius = 0.35f, Height = 1.6f, Center = new(0, 0.8f, 0), Friction = 0 });
        g.Script(o, "bot", $"var n = 0\nvar no = 0\nwhen gameStarts {{ walking.walkTo(\"{to}\", 4, \"and wait\") }}\nwhen walking.whenArrived {{ n += 1 }}\nwhen walking.whenNoWay {{ no += 1 }}");
    }

    [Fact]
    public void ACharacterFindsItsWayIntoTheBackRoomOfAHouse()
    {
        using var g = Yard();
        Level(g, LevelModel.House());
        Bot(g, 5, 0, -5, "2, 0, -1.5"); // behind the house; the door is at the front, the way into the back room on the left
        g.Play();
        float front = 0, left = 0;
        g.Frames(720, () =>
        {
            var at = g.At("Bot");
            front = MathF.Max(front, at.Z);
            if (at.Z < 1 && at.Z > -1 && at.X < 3) left = MathF.Min(left, at.X);
        });
        Assert.True(Vector3.Distance(new(2, 0, -1.5f), g.At("Bot")) < 0.15f, $"{g.At("Bot")}, front {front}, left {left}, arrived {g.Number("Bot", "n")}, no way {g.Number("Bot", "no")}");
        Assert.True(front > 3.2f && left < -1.7f);
        Assert.Equal(1, g.Number("Bot", "n"));
        Assert.Equal(0, g.Number("Bot", "no"));
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void ACharacterWalksOverAHill_ButAroundACliff()
    {
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        // A gentle ridge along x = -5..5, and a steep one behind it that is open on the right.
        Level(g, new LevelModel().Ground(15, 60, (x, z) => 1.5f * MathF.Exp(-z * z / 9) + (z is > -9 and < -7 && x < 8 ? 3 : 0)), "Hills");
        Bot(g, 0, 0.1f, 8, "0, 0, -12");
        g.Play();
        float highest = 0, right = 0;
        g.Frames(900, () => { highest = MathF.Max(highest, g.At("Bot").Y); right = MathF.Max(right, g.At("Bot").X); });
        Assert.True(Vector3.Distance(new(0, 0, -12), g.At("Bot")) < 0.25f, $"{g.At("Bot")}, highest {highest}, right {right}, no way {g.Number("Bot", "no")}");
        Assert.InRange(highest, 1.3f, 1.6f);
        Assert.True(right > 8);
    }

    // ---- slopes

    [Theory]
    [InlineData(20, false)]
    [InlineData(45, false)]
    [InlineData(45, true)]
    public void ACharacterStandsStillOnASlope_AndWalksUpAndDownWithoutHops(float degrees, bool model)
    {
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        float steep = MathF.Tan(degrees * MathF.PI / 180);
        if (model) Level(g, new LevelModel().Ground(20, 40, (x, _) => x * steep), "Slope");
        else g.Object("Slope", 0, -0.5f / MathF.Cos(degrees * MathF.PI / 180), 0, new BoxCollider3D { Size = new(100, 1, 20) }).Transform!.Rotation = new(0, 0, degrees);
        Hero(g, 0, 0.5f, 0);
        g.Play().Frames(60);
        var body = g.Run.Scene.Objects.First(o => o.Name == "Hero").GetComponent<Rigidbody3D>()!;
        Assert.True(body.IsGrounded);
        var stood = g.At("Hero");
        g.Frames(180);
        Assert.True(Vector3.Distance(stood, g.At("Hero")) < 0.01f, $"slid from {stood} to {g.At("Hero")}");

        int inTheAir = 0;
        float x = stood.X;
        Hold(g, Key.D, 60, () => inTheAir += body.IsGrounded ? 0 : 1);
        Assert.InRange(g.At("Hero").X - x, 3.4f, 4.05f);
        g.Frames(20);
        x = g.At("Hero").X;
        Hold(g, Key.A, 60, () => inTheAir += body.IsGrounded ? 0 : 1);
        Assert.InRange(x - g.At("Hero").X, 3.4f, 4.05f);
        Assert.InRange(inTheAir, 0, 2);
        float before = g.At("Hero").Y;
        Hold(g, Key.Space, 10);
        Assert.True(g.At("Hero").Y > before + 0.7f, "it can't jump there");
    }

    [Fact]
    public void ASlopeThatIsTooSteep_StillLetsOneSlideDown()
    {
        using var g = new GameOnDisk(SceneDimension.ThreeD);
        Level(g, new LevelModel().Ground(20, 40, (x, _) => x * 2), "Slope");
        Hero(g, 0, 1, 0);
        g.Play().Frames(90);
        Assert.True(g.At("Hero").Y < -2);
    }
}
