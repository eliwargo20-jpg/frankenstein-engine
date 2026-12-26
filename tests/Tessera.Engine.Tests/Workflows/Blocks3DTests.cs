using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.Prefabs;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>The same tests with the 3D physics of projects that were made before version 0.17. Those keep it, so the blocks have to work there too.</summary>
public sealed class Blocks3DTests_InOlderProjects : Blocks3DTests { protected override bool Older => true; }

/// <summary>Every 3D block in a real 3D game: saved to files, opened, checked and played. The results are places and speeds of real objects.</summary>
[Collection("CSharpScripts")]
public class Blocks3DTests
{
    protected virtual bool Older => false;
    private const string Vars = "var r = 0\nvar n = 0\nvar yes = false\nvar no = true\n";

    /// <summary>A 3D scene with "Me" (the script), "T" at (5, 0, 0) and a camera at (0, 0, 10) that looks along -Z.</summary>
    private GameOnDisk Play(string code, int frames = 3, Action<GameOnDisk>? set = null, Action<GameOnDisk>? started = null)
    {
        var game = new GameOnDisk(SceneDimension.ThreeD);
        if (Older) { game.Project.Settings.Physics.Realistic3D = false; game.Project.SaveSettings(); }
        var me = game.Object("Me");
        game.Object("T", 5);
        set?.Invoke(game);
        game.Script(me, "me", Vars + code);
        game.Play();
        started?.Invoke(game);
        return game.Frames(frames);
    }

    private static string AtStart(string body) => "when gameStarts {\n" + body + "\n}";
    private static Vector3 R(GameOnDisk g, string variable = "r") => g.Value("Me", variable).AsVector();
    private static void Near(Vector3 expected, Vector3 actual, float off = 0.02f) => Assert.True(Vector3.Distance(expected, actual) <= off, $"{actual} is not {expected}");
    private static void Solid(GameOnDisk g, string name = "Me", Vector3 size = default)
    {
        var o = g.Scene.FindByName(name)!;
        o.AddComponent(new Rigidbody3D { GravityScale = 0 });
        o.AddComponent(new BoxCollider3D { Size = size == default ? Vector3.One : size });
    }

    private static void Floor(GameOnDisk g) => g.Object("Floor", 0, -1, 0, new BoxCollider3D { Size = new(40, 1, 40) }).Tag = "Ground";

    // ---- places, rotation, size, directions

    [Fact]
    public void Place_Rotation_AndSize_AreSetAndReadBack_AlsoOfOtherObjects()
    {
        using var g = Play(AtStart("""
            motion3d.put("T", vectors.make(1, 2, 3))
            motion3d.setRotationOf("T", vectors.make(10, 20, 30))
            motion3d.setScaleOf("me", vectors.make(1, 2, 3))
            r = vectors.add(motion3d.rotationOf("T"), motion3d.scaleOf("me"))
            n = vectors.part("z", vectors.positionOf("T"))
            """));
        Near(new(1, 2, 3), g.At("T"));
        Near(new(10, 20, 30), g.Get("T").Transform!.Rotation);
        Near(new(11, 22, 33), R(g));
        Assert.Equal(3, g.Number("Me", "n"), 3);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void AnObjectInsideATurnedOne_IsPutAndTurnedInTheWorld()
    {
        using var g = Play(AtStart("motion3d.put(\"Child\", vectors.make(1, 2, 3))\n motion3d.lookAt(\"Child\", vectors.make(1, 2, -7))\n r = motion3d.direction(\"forward\", \"Child\")"), set: x =>
        {
            var t = x.Scene.FindByName("T")!;
            t.Transform!.Rotation = new(0, 90, 0);
            x.Scene.CreateObject("Child", t.Id);
        });
        Near(new(1, 2, 3), g.At("Child"));
        Near(new(0, 0, -1), R(g));
    }

    [Theory]
    [InlineData(0, 90, 0, "forward", -1, 0, 0)]
    [InlineData(0, 90, 0, "right", 0, 0, -1)]
    [InlineData(0, 90, 0, "back", 1, 0, 0)]
    [InlineData(90, 0, 0, "forward", 0, 1, 0)]
    [InlineData(90, 0, 0, "up", 0, 0, 1)]
    [InlineData(0, 0, 90, "left", 0, -1, 0)]
    [InlineData(0, 0, 90, "down", 1, 0, 0)]
    public void Directions_FollowTheRotation(float x, float y, float z, string side, float dx, float dy, float dz)
    {
        using var g = Play(AtStart($"motion3d.setRotation({x}, {y}, {z})\n r = motion3d.direction(\"{side}\", \"me\")"));
        Near(new(dx, dy, dz), R(g));
    }

    [Theory]
    [InlineData(0, 5, -5)]
    [InlineData(3, -2, 4)]
    [InlineData(0, 8, 0)]
    [InlineData(-1, 0, 0)]
    public void LookAt_PointsForwardAtAPlace_AlsoUpAndDown(float x, float y, float z)
    {
        using var g = Play(AtStart($"motion3d.lookAt(\"me\", vectors.make({x}, {y}, {z}))\n r = motion3d.direction(\"forward\", \"me\")\n motion3d.moveForward(1)"));
        var d = Vector3.Normalize(new Vector3(x, y, z));
        Near(d, R(g));
        Near(d, g.At("Me"));
    }

    [Fact]
    public void LookAt_AnotherObject_AndTheOwnPlace_ChangesNothingWrong()
    {
        using var g = Play(AtStart("motion3d.lookAt(\"me\", objects.named(\"T\"))\n r = motion3d.direction(\"forward\", \"me\")\n motion3d.lookAt(\"me\", vectors.myPosition())"));
        Near(new(1, 0, 0), R(g));
        Near(new(0, -90, 0), g.Get("Me").Transform!.Rotation); // looking at itself: stays
    }

    // ---- objects

    [Fact]
    public void Objects_AreCopiedAndAddedAtAPlace_SwitchedOffAndDeleted()
    {
        using var g = Play(AtStart("""
            scene.spawnCopyAt("T", vectors.make(1, 2, 3))
            r = vectors.positionOf(objects.lastCopy())
            scene.spawnPrefabAt("Tree", vectors.make(-4, 0, -6))
            motion3d.setScaleOf(objects.lastCopy(), vectors.make(2, 2, 2))
            scene.setActive("Me too", false)
            no = objects.isActive("Me too")
            yes = objects.isActive("T")
            objects.delete("T")
            if not scene.objectExists("T") { n = 1 }
            """), set: x =>
        {
            x.Object("Me too");
            var tree = x.Object("Tree");
            PrefabEdit.Make(x, tree, "Tree");
            x.Scene.Remove(tree.Id);
        });
        Near(new(1, 2, 3), R(g));
        Assert.Equal((false, true, 1.0), (g.Value("Me", "no").AsBool(), g.Value("Me", "yes").AsBool(), g.Number("Me", "n")));
        Near(new(-4, 0, -6), g.At("Tree"));
        Assert.Equal(new Vector3(2), g.Get("Tree").Transform!.Scale);
        Assert.Single(g.Run.Scene.Objects, o => o.Name.StartsWith('T') && o.Name != "Tree");
    }

    [Fact]
    public void MissingObjects_AndMissingBodies_AreNamedOnce_AndNothingBreaks()
    {
        using var g = Play(AtStart("""
            forever {
                motion3d.put("Gone", vectors.make(1, 1, 1))
                motion3d.lookAt("me", objects.named("Gone"))
                r = motion3d.velocityOf("T")
                motion3d.pushObject("T", vectors.make(0, 5, 0))
                motion3d.setBodyValue("mass", "T", 3)
                camera.use("T")
                motion3d.castRay(vectors.myPosition(), vectors.make(0, 0, 0), 10)
                yes = motion3d.rayHit()
                n += 1
            }
            """), 10);
        Assert.Equal(10, g.Number("Me", "n"));
        Assert.False(g.Value("Me", "yes").AsBool());
        Assert.Single(g.Problems, p => p.Contains("'Gone'"));
        Assert.Single(g.Problems, p => p.Contains("'T' has no Rigidbody3D"));
        Assert.Single(g.Problems, p => p.Contains("'T' has no Camera"));
        Assert.Equal(3, g.Problems.Count);
    }

    [Fact]
    public void NoObject_NeverMeansThisObject()
    {
        // "object the ray hit" with no hit is nothing; it must not be read as "me".
        using var g = Play(AtStart("motion3d.put(motion3d.rayObject(), vectors.make(9, 9, 9))\n motion3d.setScaleOf(objects.touched(), vectors.make(9, 9, 9))"));
        Near(Vector3.Zero, g.At("Me"));
        Assert.Equal(Vector3.One, g.Get("Me").Transform!.Scale);
    }

    // ---- the camera

    [Fact]
    public void Camera_IsMovedTurnedZoomedAndSwitched()
    {
        using var g = Play(AtStart("""
            camera.goTo(vectors.make(0, 3, 6))
            r = camera.position()
            camera.lookAt(objects.named("T"))
            n = camera.zoom()
            wait 0.05
            camera.setFieldOfView(40)
            n = camera.fieldOfView()
            """), 10);
        Near(new(0, 3, 6), R(g));
        var cam = g.Get("Main Camera");
        Near(Vector3.Normalize(new Vector3(5, -3, -6)), Space3D.Direction(g.Run.Scene, cam, -Vector3.UnitZ));
        Assert.Equal((40f, 40.0), (cam.GetComponent<Camera>()!.FieldOfView, g.Number("Me", "n")));

        using var h = Play(AtStart("camera.setZoom(200)\n n = camera.zoom()\n camera.setRotation(vectors.make(-10, 20, 0))\n r = camera.rotation()"));
        Assert.Equal(200, h.Number("Me", "n"), 1);
        Assert.Equal(MathF.Tan(30 * MathF.PI / 180) / 2, MathF.Tan(h.Get("Main Camera").GetComponent<Camera>()!.FieldOfView * MathF.PI / 360), 3); // twice as close
        Near(new(-10, 20, 0), R(h));

        using var k = Play(AtStart("camera.use(\"Second\")\n r = vectors.positionOf(camera.current())"), set: x =>
        {
            var second = x.Object("Second", 1, 2, 3, new Camera { Projection = CameraProjection.Perspective, Primary = false });
            second.Active = false;
        });
        Near(new(1, 2, 3), R(k));
        Assert.Equal("Second", CameraMath.FindMainCamera(k.Run.Scene)!.GameObject!.Name);
        Assert.Empty(g.Problems.Concat(h.Problems).Concat(k.Problems));
    }

    [Fact]
    public void Camera_FollowsIn3D_KeepingItsDistance_OrFromAPlaceBehind()
    {
        using var g = Play(AtStart("camera.follow(\"me\")\n motion3d.moveBy(4, 1, -7)"), 240);
        Near(new(4, 1, 3), g.At("Main Camera"));
        Near(Vector3.Zero, g.Get("Main Camera").Transform!.Rotation);
        using var h = Play(AtStart("camera.followFrom(\"me\", vectors.make(0, 5, 5))\n motion3d.moveBy(4, 0, -7)"), 240);
        Near(new(4, 5, -2), h.At("Main Camera"));
        Assert.True(Space3D.Direction(h.Run.Scene, h.Get("Main Camera"), -Vector3.UnitZ) is { Y: < -0.6f, Z: < -0.6f });
        using var k = Play(AtStart("camera.followFrom(\"me\", vectors.make(0, 5, 5))\n wait 0.1\n camera.goTo(vectors.make(1, 1, 1))"), 60);
        Near(new(1, 1, 1), k.At("Main Camera"));
    }

    // ---- bodies

    [Fact]
    public void Velocity_Impulse_AndForce_MoveBodies_ByTheirMass()
    {
        using var g = Play(AtStart("""
            motion3d.setBodyValue("mass", "me", 2)
            motion3d.pushObject("me", vectors.make(0, 0, -8))
            r = motion3d.velocityOf("me")
            n = motion3d.bodyValue("mass", "me")
            motion3d.setVelocityOf("T", vectors.make(0, 6, 0))
            """), 61, x => { Solid(x); Solid(x, "T"); });
        Near(new(0, 0, -4), R(g));
        Assert.Equal(2, g.Number("Me", "n"));
        Near(new(0, 0, -4), g.At("Me"), 0.1f);
        Near(new(5, 6, 0), g.At("T"), 0.15f);
        using var h = Play("when gameStarts { forever { motion3d.force(vectors.make(3, 0, 0), \"me\") } }", 61, x => Solid(x));
        Assert.Equal(3, h.Get("Me").GetComponent<Rigidbody3D>()!.Velocity.X, 0.06f); // 3 N on 1 kg for a second
    }

    /// <summary>Scripts run once for every picture, physics 60 times in a second. A push has to be the same on every screen.</summary>
    [Theory, InlineData(30), InlineData(60), InlineData(144), InlineData(240)]
    public void AForce_IsAsStrong_OnFastAndSlowScreens(int pictures)
    {
        using var g = Play("when gameStarts { forever { motion3d.force(vectors.make(3, 0, 0), \"me\") } }", 0, x => Solid(x));
        g.Frames(pictures * 2, perSecond: pictures);
        Assert.Equal(6, g.Get("Me").GetComponent<Rigidbody3D>()!.Velocity.X, 0.25f); // 3 N on 1 kg for two seconds
        using var h = Play("when gameStarts { forever { physics.applyForce(3, 0) } }", 0, x => Solid(x));
        h.Frames(pictures * 2, perSecond: pictures);
        Assert.Equal(6, h.Get("Me").GetComponent<Rigidbody3D>()!.Velocity.X, 0.25f);
    }

    [Fact]
    public void Friction_Bounciness_AndTurningDrag_AreSetAndRead_AlsoOfAFloorWithoutABody()
    {
        using var g = Play(AtStart("""
            motion3d.setBodyValue("friction", "Floor", 0)
            motion3d.setBodyValue("bounciness", "me", 3)
            motion3d.setBodyValue("turning drag", "me", -2)
            n = motion3d.bodyValue("friction", "Floor")
            r = vectors.make(motion3d.bodyValue("bounciness", "me"), motion3d.bodyValue("turning drag", "me"), motion3d.bodyValue("friction", "me"))
            motion3d.setVelocityOf("T", vectors.make(3, 0, 0))
            """), 60, x =>
        {
            Floor(x);
            Solid(x);
            Solid(x, "T");
            x.Scene.FindByName("T")!.GetComponent<Rigidbody3D>()!.GravityScale = 1;
        });
        Assert.Equal(0, g.Number("Me", "n"));
        Near(new(1, 0, 0.4f), R(g)); // 0 to 1, and never less than no drag
        Assert.Equal(3, g.Get("T").GetComponent<Rigidbody3D>()!.Velocity.X, 0.05f); // the floor is as smooth as ice now
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void TurningSpeed_TurnsWhatMayTurn_AndSaysWhyWhenItCannot()
    {
        using var g = Play(AtStart("""
            motion3d.setPushed("T", false)
            motion3d.setSpinOf("T", vectors.make(0, 90, 0))
            motion3d.setSpinOf("me", vectors.make(0, 90, 0))
            wait(0.5)
            r = motion3d.spinOf("T")
            motion3d.setCanRotate("me", true)
            motion3d.setSpinOf("me", vectors.make(0, 0, 60))
            """), 60, x => { Solid(x); Solid(x, "T"); });
        if (Older)
        {
            Near(Vector3.Zero, R(g));
            Assert.Equal(Vector3.Zero, g.Get("T").Transform!.Rotation);
            Assert.Contains("project settings", Assert.Single(g.Problems));
            return;
        }
        Near(new(0, 90, 0), R(g));
        Near(new(0, 90, 0), g.Get("T").Transform!.Rotation, 3);
        Assert.InRange(g.Get("Me").Transform!.Rotation.Z, 25, 31); // half a second at 60, with a little drag
        Assert.Contains("let bumps turn", Assert.Single(g.Problems)); // before it was allowed to
    }

    [Fact]
    public void Gravity_Slowing_AndMovingPlatforms()
    {
        using var g = Play(AtStart("motion3d.setBodyValue(\"gravity\", \"me\", 0.5)\n motion3d.setPushed(\"T\", false)\n motion3d.setVelocityOf(\"T\", vectors.make(0, 1, 0))"), 60, x => { Solid(x); Solid(x, "T"); x.Scene.FindByName("T")!.GetComponent<Rigidbody3D>()!.GravityScale = 1; });
        float gravity = g.Project.Settings.Physics.Gravity.Y;
        Assert.Equal(gravity / 2, g.Get("Me").GetComponent<Rigidbody3D>()!.Velocity.Y, 0.4f);
        Near(new(5, 1, 0), g.At("T"), 0.05f); // gravity doesn't move it any more
        using var h = Play(AtStart("motion3d.setBodyValue(\"slowing down\", \"me\", 5)\n motion3d.setVelocityOf(\"me\", vectors.make(10, 0, 0))"), 60, x => Solid(x));
        Assert.InRange(h.At("Me").X, 1.7f, 2.1f); // 10 / 5
    }

    [Fact]
    public void TheOlderPhysicsBlocks_WorkWithA3DBody_AndKeepDepth()
    {
        using var g = Play(AtStart("""
            motion3d.setVelocity(0, 0, -6)
            physics.setVelocity(3, 0)
            physics.applyImpulse(0, 2)
            n = physics.velocityX() + physics.velocityY()
            physics.setGravity(0)
            """), 60, x => Solid(x));
        Near(new(3, 2, -6), g.At("Me"), 0.15f);
        Assert.Equal(5, g.Number("Me", "n"), 3);
        using var h = Play(AtStart("physics.setVelocityTo(vectors.make(1, 2, 3))\n n = physics.raycast(1, 0, 20)"), 60, x => { Solid(x); Solid(x, "T"); });
        Near(new(1, 2, 3), h.At("Me"), 0.1f);
        Assert.Equal(4.5, h.Number("Me", "n"), 2);
        Assert.Empty(g.Problems.Concat(h.Problems));
    }

    [Theory]
    [InlineData(1, 1, 0, 2, 2)]
    [InlineData(3, 1, 0, 3, 3)]
    [InlineData(1, 3, 0, 1, 1)]
    [InlineData(1, 1, 1, 0, 4)]
    [InlineData(1, 3, 1, -2, 2)]
    public void ABodyThatHitsAnother_GivesItItsSpeed_ByTheirMass(float mine, float other, float bounce, float mineAfter, float otherAfter)
    {
        using var g = Play(AtStart("motion3d.setVelocity(4, 0, 0)"), 120, x =>
        {
            Solid(x);
            Solid(x, "T");
            foreach (var (name, mass) in new[] { ("Me", mine), ("T", other) })
            {
                var o = x.Scene.FindByName(name)!;
                o.GetComponent<Rigidbody3D>()!.Mass = mass;
                o.GetComponent<BoxCollider3D>()!.Bounciness = bounce;
            }
        });
        Near(new(mineAfter, 0, 0), g.Get("Me").GetComponent<Rigidbody3D>()!.Velocity, 0.05f);
        Near(new(otherAfter, 0, 0), g.Get("T").GetComponent<Rigidbody3D>()!.Velocity, 0.05f);
    }

    [Fact]
    public void AHit_TellsWhatWhereWhichWayAndHowFast()
    {
        using var g = Play("""
            when collision("Ground") {
                n = physics.hitSpeed()
                r = vectors.add(physics.hitDirection(), vectors.scale(physics.hitPoint(), 100))
                yes = physics.isTouching("Ground")
                if events.otherName() == "Floor" { no = false }
            }
            """, 90, x => { Floor(x); Solid(x); x.Scene.FindByName("Me")!.Transform!.Position = new(2, 4, -3); }, x => x.Get("Me").GetComponent<Rigidbody3D>()!.Velocity = new(0, -6, 0));
        Assert.Equal(6, g.Number("Me", "n"), 2);
        Near(new(200, -49, -300), R(g), 2); // pushed up, touched the floor (its top is at -0.5) under itself
        Assert.Equal((true, false), (g.Value("Me", "yes").AsBool(), g.Value("Me", "no").AsBool()));
        Near(new(2, 0, -3), g.At("Me"));
    }

    [Fact]
    public void Touching_StartsAndEnds_WithTriggers_AndASideHitPointsSideways()
    {
        using var g = Play("when gameStarts { motion3d.setVelocity(4, 0, 0)\n forever { if physics.isTouching(\"Coin\") { n += 1 } } }\nwhen triggerEnter(\"Coin\") { r = physics.hitDirection() }", 120, x =>
        {
            Solid(x);
            var coin = x.Object("C", 3, 0, 0, new SphereCollider3D { IsTrigger = true });
            coin.Tag = "Coin";
        });
        Near(new(-1, 0, 0), R(g));
        Assert.InRange(g.Number("Me", "n"), 25, 35); // two units of overlap at speed 4 are half a second, then it is over
        Assert.True(g.At("Me").X > 7);
    }

    [Fact]
    public void WalkingWithTheKeys_GoesAwayFromTheCamera_StopsAtWalls_AndKeepsFalling()
    {
        void Wall(GameOnDisk x) { Floor(x); Solid(x); x.Scene.FindByName("Me")!.GetComponent<Rigidbody3D>()!.GravityScale = 1; x.Object("Wall", 0, 1, -6, new BoxCollider3D { Size = new(10, 4, 1) }); }
        const string Walk = "when gameStarts { forever { motion3d.walk(motion3d.walkDirection(), 5) } }";
        using var g = Play(Walk, 60, Wall, x => x.Keys.SetKey(Key.W, true));
        Near(new(0, 0, -5), g.At("Me"), 0.2f); // a few steps short: the first frame, and friction with the floor
        g.Frames(60);
        Near(new(0, 0, -5), g.At("Me"), 0.05f); // the wall
        g.Keys.SetKey(Key.W, false);
        g.Keys.SetKey(Key.D, true);
        g.Frames(30);
        Near(new(2.5f, 0, -5), g.At("Me"), 0.15f);
        g.Keys.SetKey(Key.D, false);
        g.Frames(20);
        var there = g.At("Me");
        g.Frames(20);
        Near(there, g.At("Me"), 0.001f);

        // With the camera on the other side, W goes the other way.
        using var h = Play(Walk, 30, x => { Wall(x); var c = x.Scene.FindByName("Main Camera")!.Transform!; (c.Position, c.Rotation) = (new(0, 5, -10), new(-30, 180, 0)); }, x => x.Keys.SetKey(Key.W, true));
        Near(new(0, 0, 2.5f), h.At("Me"), 0.15f);
    }

    // ---- rays and the mouse

    [Fact]
    public void ARay_TellsWhatItHits_AndIgnoresItsOwnObjectAndTriggers()
    {
        using var g = Play(AtStart("""
            motion3d.castRay(vectors.myPosition(), vectors.make(0, 0, -1), 20)
            yes = motion3d.rayHit()
            n = motion3d.rayDistance()
            r = vectors.add(motion3d.rayPoint(), motion3d.raySide())
            objects.setTag(motion3d.rayObject(), "Seen")
            motion3d.castRay(vectors.myPosition(), vectors.make(0, 1, 0), 7)
            no = motion3d.rayHit()
            motion3d.put("T", vectors.make(motion3d.rayDistance(), 0, 0))
            """), set: x =>
        {
            Solid(x);
            x.Object("Ghost", 0, 0, -3, new BoxCollider3D { IsTrigger = true });
            x.Object("Wall", 0, 0, -8, new BoxCollider3D { Size = new(4, 4, 2) });
        });
        Assert.Equal((true, false, 7.0), (g.Value("Me", "yes").AsBool(), g.Value("Me", "no").AsBool(), Math.Round(g.Number("Me", "n"), 3)));
        Near(new(0, 0, -6), R(g)); // the front of the wall is at -7, and it faces us
        Assert.Equal("Seen", g.Get("Wall").Tag);
        Near(new(7, 0, 0), g.At("T"));
    }

    [Fact]
    public void TheMouse_PointsAndClicksIn3D()
    {
        const string code = """
            when gameStarts { forever { motion3d.castMouseRay(100)
              r = input.mouseOnScreen()
              if motion3d.rayHit() { yes = true } else { yes = false } } }
            when ui.whenClicked("Box") { n += 1 }
            """;
        using var g = Play(code, 1, x => { x.Object("Box", 0, 0, 0, new BoxCollider3D()); x.Object("Behind", 0, 0, -5, new BoxCollider3D { Size = new(9, 9, 1) }); });
        void Click(Vector2 at) { g.Keys.SetMousePosition((at + Vector2.One) / 2 * g.Run.Services.ScreenSize); g.Keys.SetMouseButton(MouseButton.Left, true); g.Frames(1); g.Keys.SetMouseButton(MouseButton.Left, false); g.Frames(1); }
        Click(Vector2.Zero);
        Assert.Equal((1.0, true), (g.Number("Me", "n"), g.Value("Me", "yes").AsBool()));
        Click(new(0, 0.3f)); // on the wall behind it
        Assert.Equal((1.0, true), (g.Number("Me", "n"), g.Value("Me", "yes").AsBool()));
        Click(new(0.99f, -0.99f)); // the sky; y is up
        Assert.Equal((1.0, false), (g.Number("Me", "n"), g.Value("Me", "yes").AsBool()));
        Near(new(0.99f, 0.99f, 0), R(g));
    }

    [Fact]
    public void Keys_MouseButtons_Wheel_AndGamepad_AreRead()
    {
        using var g = Play("""
            when gameStarts { forever {
              if input.keyPressed("F") { n += 1 }
              if input.mouseButtonPressed("right") { n += 10 }
              if input.mouseButtonHeld("middle") { n += 100 }
              n += input.mouseWheel() * 1000
              if input.gamepadHeld("RightBumper") { n += 100000 }
              r = vectors.make(input.gamepadStick("RightX"), input.gamepadStick("LeftTrigger"), 0)
            } }
            """, 1);
        g.Keys.SetKey(Key.F, true);
        g.Keys.SetMouseButton(MouseButton.Right, true);
        g.Frames(3);
        Assert.Equal(11, g.Number("Me", "n")); // held, but pressed once
        g.Keys.SetMouseButton(MouseButton.Middle, true);
        g.Frames(2);
        g.Keys.SetMouseButton(MouseButton.Middle, false);
        g.Keys.AddScroll(2);
        g.Frames(2);
        Assert.Equal(2211, g.Number("Me", "n"));
        g.Keys.SetGamepadButton(0, GamepadButton.RightBumper, true);
        g.Keys.SetGamepadAxis(0, GamepadAxis.RightX, 0.5f);
        g.Frames(1);
        Assert.Equal(102211, g.Number("Me", "n"));
        Assert.True(R(g).X > 0.3f);
    }

    // ---- checks before playing

    [Theory]
    [InlineData("motion3d.put(\"me\", 5)", "Expected a vector")]
    [InlineData("motion3d.put(\"me\", motion3d.x())", "Expected a vector")]
    [InlineData("wait motion3d.velocityOf(\"me\")", "reports a vector")]
    [InlineData("if motion3d.rayPoint() { n = 1 }", "reports a vector")]
    [InlineData("motion3d.lookAt(motion3d.rayDistance(), vectors.make(0, 0, 0))", "Expected an object")]
    [InlineData("r = motion3d.direction(\"sideways\", \"me\")", "sideways")]
    public void ConnectionsThatDontFit_AreExplained(string step, string says)
    {
        var read = BlockCode.Parse("script \"S\"\n" + Vars + AtStart(step));
        var issues = new IssueList();
        foreach (var i in read.Issues) if (i.Severity == IssueSeverity.Error) issues.Error(i.Code, i.Message); else issues.Warning(i.Code, i.Message);
        if (read.Document is { } doc) BlockCompiler.Compile(doc, issues, BlockLibrary.Default);
        Assert.Contains(issues.Items, i => i.Severity >= IssueSeverity.Warning && i.Message.Contains(says));
    }

    /// <summary>A new 3D or camera block that no test uses fails here.</summary>
    [Fact]
    public void EveryBlockFor3D_IsPlayedInATest()
    {
        var tests = string.Concat(Directory.EnumerateFiles(Path.Combine(Assertions.RepoRoot(), "tests", "Tessera.Engine.Tests"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        var missing = BlockLibrary.Default.All.Where(b => b.Id.StartsWith("motion3d.", StringComparison.Ordinal) || b.Id.StartsWith("camera.", StringComparison.Ordinal))
            .Where(b => !tests.Contains(b.Id + "(", StringComparison.Ordinal) && !tests.Contains($"\"{b.Id}\"", StringComparison.Ordinal)).Select(b => b.Id);
        Assert.Empty(missing);
    }

    private static class PrefabEdit
    {
        public static void Make(GameOnDisk game, GameObject root, string name)
        {
            var prefab = PrefabSync.CreateFrom(game.Scene, root, name);
            Directory.CreateDirectory(game.Project.FullPath("Prefabs"));
            File.WriteAllText(game.Project.FullPath("Prefabs/" + name + ".prefab.json"), prefab.Serialize());
        }
    }
}
