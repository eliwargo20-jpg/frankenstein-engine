using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>Capsule and polygon colliders, and one-way platforms, in <see cref="PhysicsWorld2D"/>.</summary>
public class ShapesOneWayTests
{
    private static GameObject Capsule(Scene s, string name, Vector2 pos, Vector2 size, BodyType2D? body = null, bool trigger = false, float degrees = 0)
    {
        var o = s.CreateObject(name);
        o.Transform!.Position = new Vector3(pos, 0);
        o.Transform.Rotation = new Vector3(0, 0, degrees);
        if (body is { } t) o.AddComponent(new Rigidbody2D { BodyType = t });
        o.AddComponent(new CapsuleCollider2D { Size = size, IsTrigger = trigger });
        return o;
    }

    private static GameObject Polygon(Scene s, string name, Vector2 pos, Vector2[] points, BodyType2D? body = null, bool trigger = false, float friction = 0.2f)
    {
        var o = s.CreateObject(name);
        o.Transform!.Position = new Vector3(pos, 0);
        if (body is { } t) o.AddComponent(new Rigidbody2D { BodyType = t });
        o.AddComponent(new PolygonCollider2D { Points = points, IsTrigger = trigger, Friction = friction });
        return o;
    }

    private static GameObject Platform(Scene s, Vector2 pos, float width = 6, float degrees = 0, BodyType2D? body = null)
    {
        var o = Phys.Box(s, "Platform", pos, new Vector2(width, 0.4f), body);
        o.GetComponent<BoxCollider2D>()!.OneWay = true;
        o.Transform!.Rotation = new Vector3(0, 0, degrees);
        return o;
    }

    private static float Area(Vector2[] p)
    {
        float a = 0;
        for (int i = 0; i < p.Length; i++) a += p[i].X * p[(i + 1) % p.Length].Y - p[(i + 1) % p.Length].X * p[i].Y;
        return a / 2;
    }

    private static bool Convex(Vector2[] p)
    {
        for (int i = 0; i < p.Length; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % p.Length];
            var c = p[(i + 2) % p.Length];
            if ((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X) <= 0) return false;
        }
        return true;
    }

    private static readonly Vector2[] LShape = [new(-2, -1), new(2, -1), new(2, 0), new(0, 0), new(0, 2), new(-2, 2)];

    // ------------------------------------------------------------------------------------------------ splitting outlines

    [Fact]
    public void Decompose_SplitsADentedOutlineIntoConvexPiecesOfTheSameArea()
    {
        Assert.True(PolygonDecomposition2D.TryDecompose(LShape, out var outline, out var pieces, out var error), error);
        Assert.True(pieces.Count >= 2);
        Assert.All(pieces, p => Assert.True(Convex(p) && p.Length <= PolygonPieces2D.MaxPieceVertices));
        Assert.Equal(Area(outline), pieces.Sum(Area), 3);
        Assert.Equal(8f, Area(outline), 3);
    }

    [Fact]
    public void Decompose_AcceptsEitherWindingAndDropsRepeatedAndStraightPoints()
    {
        Vector2[] clockwise = [new(0, 0), new(0, 1), new(0, 2), new(2, 2), new(2, 2), new(2, 0)];
        Assert.True(PolygonDecomposition2D.TryDecompose(clockwise, out var outline, out var pieces, out _));
        Assert.Equal(4, outline.Length);
        Assert.Single(pieces);
        Assert.True(Area(outline) > 0);
    }

    [Fact]
    public void Decompose_SplitsAManyCorneredConvexShapeIntoPiecesBox2DCanTake()
    {
        var circle = Enumerable.Range(0, 20).Select(i => new Vector2(MathF.Cos(i * MathF.Tau / 20), MathF.Sin(i * MathF.Tau / 20)) * 3).ToArray();
        Assert.True(PolygonDecomposition2D.TryDecompose(circle, out var outline, out var pieces, out _));
        Assert.True(pieces.Count >= 3);
        Assert.All(pieces, p => Assert.InRange(p.Length, 3, PolygonPieces2D.MaxPieceVertices));
        Assert.Equal(Area(outline), pieces.Sum(Area), 2);
    }

    [Theory]
    [InlineData("cross")]
    [InlineData("line")]
    [InlineData("two")]
    public void Decompose_RefusesOutlinesThatCannotBeAShape(string kind)
    {
        Vector2[] points = kind switch
        {
            "cross" => [new(0, 0), new(2, 2), new(2, 0), new(0, 2)],
            "line" => [new(0, 0), new(1, 1), new(2, 2)],
            _ => [new(0, 0), new(1, 0)],
        };
        Assert.False(PolygonDecomposition2D.TryDecompose(points, out _, out _, out var error));
        Assert.Contains(kind == "cross" ? "crosses itself" : "at least 3", error);
    }

    [Fact]
    public void PolygonPieces_FollowTheScaleAndAreReusedUntilThePointsChange()
    {
        var poly = new PolygonCollider2D { Points = [new(0, 0), new(1, 0), new(0, 1)] };
        var a = PhysicsGeometry2D.PolygonPiecesFor(poly, new Vector2(2, 3));
        Assert.Same(a, PhysicsGeometry2D.PolygonPiecesFor(poly, new Vector2(2, 3)));
        Assert.Equal(new Vector2(2, 3), a.Max);
        poly.Points = [new(0, 0), new(2, 0), new(0, 1)];
        Assert.NotSame(a, PhysicsGeometry2D.PolygonPiecesFor(poly, new Vector2(2, 3)));
        // A mirrored object mirrors the outline; the pieces still come out counter-clockwise.
        var mirrored = PhysicsGeometry2D.PolygonPiecesFor(poly, new Vector2(-1, 1));
        Assert.Null(mirrored.Error);
        Assert.All(mirrored.Pieces, p => Assert.True(Area(p) > 0));
    }

    // ------------------------------------------------------------------------------------------------ capsules

    [Fact]
    public void StandingCapsule_RestsOnItsRoundEnd()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        var pill = Capsule(s, "Pill", new Vector2(0, 4), new Vector2(1, 2), BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.Equal(1.5f, Phys.Pos(pill).Y, 1);
        Assert.True(Phys.Rb(pill).IsGrounded);
    }

    [Fact]
    public void LyingCapsule_RestsOnItsSide()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        var pill = Capsule(s, "Pill", new Vector2(0, 4), new Vector2(1, 2), BodyType2D.Dynamic, degrees: 90);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.Equal(1.0f, Phys.Pos(pill).Y, 1);
    }

    [Fact]
    public void CapsuleCharacter_SlidesOverASmallStepThatStopsABox()
    {
        // A low ledge in the path: the capsule's round end rides up over it; a box of the same size catches on it.
        static float Travel(bool capsule)
        {
            var s = new Scene("t");
            Phys.Ground(s, friction: 0);
            Phys.Box(s, "Ledge", new Vector2(3, 0.55f), new Vector2(4, 0.1f), friction: 0);
            var o = capsule
                ? Capsule(s, "Player", new Vector2(0, 1.5f), new Vector2(1, 2), BodyType2D.Dynamic)
                : Phys.Box(s, "Player", new Vector2(0, 1.5f), new Vector2(1, 2), BodyType2D.Dynamic, friction: 0);
            o.GetComponent<Collider2D>()!.Friction = 0;
            using var w = new PhysicsWorld2D(s, Phys.G);
            Phys.Run(w, 60, () => Phys.Rb(o).Velocity = Phys.Rb(o).Velocity with { X = 3 });
            return Phys.Pos(o).X;
        }
        float pill = Travel(capsule: true), box = Travel(capsule: false);
        Assert.True(pill > 2.5f, $"capsule got to {pill}");
        Assert.True(box < 1.0f, $"box got to {box}");
    }

    [Fact]
    public void Capsule_IsHitByRaysAndFoundByOverlaps()
    {
        var s = new Scene("t");
        var pill = Capsule(s, "Pill", new Vector2(0, 0), new Vector2(1, 3));
        using var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        var top = w.Raycast(new Vector2(0, 5), -Vector2.UnitY, 10);
        Assert.NotNull(top);
        Assert.Equal(1.5f, top.Value.Point.Y, 3);
        Assert.Equal(1f, top.Value.Normal.Y, 3);
        // Off centre, the ray meets the round end lower down, and its normal leans outwards.
        var side = w.Raycast(new Vector2(0.4f, 5), -Vector2.UnitY, 10)!.Value;
        Assert.True(side.Point.Y < 1.4f);
        Assert.True(side.Normal.X > 0.3f);
        // The corner of the capsule's box is empty: a ray just past the round end misses.
        Assert.Null(w.Raycast(new Vector2(0.49f, 5), -Vector2.UnitY, 3.4f));
        Assert.Contains(pill, w.OverlapCircle(new Vector2(0.9f, 0), 0.5f));
        Assert.DoesNotContain(pill, w.OverlapCircle(new Vector2(0.75f, 1.75f), 0.2f));
        Assert.Contains(pill, w.OverlapBox(new Vector2(0, -1.6f), new Vector2(0.5f, 0.5f)));
    }

    [Fact]
    public void CapsuleTrigger_SeesABallGoThrough()
    {
        var s = new Scene("t");
        var zone = Capsule(s, "Zone", new Vector2(0, 0), new Vector2(4, 1), trigger: true);
        var rec = zone.AddComponent(new Physics2DRecorder());
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 3), 0.25f, BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.Contains("TriggerEnter:Ball", rec.Events);
        Assert.True(Phys.Pos(ball).Y < -1);
    }

    // ------------------------------------------------------------------------------------------------ polygons

    [Fact]
    public void BallRollsDownAPolygonRamp()
    {
        var s = new Scene("t");
        Polygon(s, "Ramp", new Vector2(0, 0), [new(-4, 0), new(4, 0), new(-4, 3)]);
        var ball = Phys.Circle(s, "Ball", new Vector2(-3, 4), 0.3f, BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        float x1 = Phys.Pos(ball).X;
        Phys.Run(w, 30);
        Assert.True(x1 > -3f);
        Assert.True(Phys.Pos(ball).X > x1 + 0.5f);
    }

    [Fact]
    public void BoxLandsOnTheLowStepOfADentedPolygon()
    {
        var s = new Scene("t");
        Polygon(s, "Steps", new Vector2(0, 0), LShape);
        var crate = Phys.Box(s, "Crate", new Vector2(1, 3), new Vector2(1, 1), BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.Equal(0.5f, Phys.Pos(crate).Y, 1);
        Assert.Equal(1f, Phys.Pos(crate).X, 1);
    }

    [Fact]
    public void DynamicPolygon_FallsAndRestsOnTheGround()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        var rock = Polygon(s, "Rock", new Vector2(0, 4), [new(-1, -0.5f), new(1, -0.5f), new(0.5f, 0.5f), new(-0.5f, 0.5f)], BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.Equal(1.0f, Phys.Pos(rock).Y, 1);
        Assert.True(Phys.Rb(rock).IsGrounded);
    }

    [Fact]
    public void Polygon_IsHitByRaysAlongItsSlope()
    {
        var s = new Scene("t");
        var ramp = Polygon(s, "Ramp", new Vector2(0, 0), [new(-2, 0), new(2, 0), new(-2, 2)]);
        using var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        var hit = w.Raycast(new Vector2(0, 5), -Vector2.UnitY, 10)!.Value;
        Assert.Same(ramp, hit.Object);
        Assert.Equal(1f, hit.Point.Y, 3);
        Assert.Equal(1 / MathF.Sqrt(5), hit.Normal.X, 3); // the slope rises 2 over 4
        Assert.Contains(ramp, w.OverlapBox(new Vector2(-1, 0.5f), new Vector2(0.2f, 0.2f)));
        Assert.DoesNotContain(ramp, w.OverlapCircle(new Vector2(1.5f, 1.5f), 0.2f));
    }

    [Fact]
    public void TurnedPolygon_TurnsWithItsObject()
    {
        var s = new Scene("t");
        var ramp = Polygon(s, "Ramp", new Vector2(0, 0), [new(-2, 0), new(2, 0), new(-2, 2)]);
        ramp.Transform!.Rotation = new Vector3(0, 0, 180);
        using var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        // Upside down, the slope faces down and the flat side is on top at y = 0.
        var hit = w.Raycast(new Vector2(0, 5), -Vector2.UnitY, 10)!.Value;
        Assert.Equal(0f, hit.Point.Y, 3);
        var below = w.Raycast(new Vector2(0, -5), Vector2.UnitY, 10)!.Value;
        Assert.Equal(-1f, below.Point.Y, 3);
    }

    [Fact]
    public void CrossedPolygon_IsIgnoredWithAWarningInsteadOfBreakingTheStep()
    {
        var s = new Scene("t");
        Polygon(s, "Bad", new Vector2(0, 0), [new(0, 0), new(2, 2), new(2, 0), new(0, 2)]);
        var ball = Phys.Circle(s, "Ball", new Vector2(1, 3), 0.25f, BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.True(Phys.Pos(ball).Y < 0);
    }

    // ------------------------------------------------------------------------------------------------ one-way platforms

    [Fact]
    public void OneWay_JumpUpThroughAndLandOnTop()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        Platform(s, new Vector2(0, 3));
        var player = Phys.Box(s, "Player", new Vector2(0, 1), new Vector2(1, 1), BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 10);
        Phys.Rb(player).Velocity = new Vector2(0, 14);
        Phys.Run(w, 150);
        Assert.Equal(3.7f, Phys.Pos(player).Y, 1);
        Assert.True(Phys.Rb(player).IsGrounded);
    }

    [Fact]
    public void OneWay_StopsAFastFallFromAbove()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        Platform(s, new Vector2(0, 3));
        var player = Phys.Box(s, "Player", new Vector2(0, 30), new Vector2(1, 1), BodyType2D.Dynamic);
        Phys.Rb(player).Velocity = new Vector2(0, -40);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120);
        Assert.Equal(3.7f, Phys.Pos(player).Y, 1);
    }

    [Fact]
    public void OneWay_LetsThingsWalkThroughItsSide()
    {
        var s = new Scene("t");
        Phys.Ground(s, friction: 0);
        Platform(s, new Vector2(0, 1), width: 2);
        var player = Phys.Box(s, "Player", new Vector2(-4, 1), new Vector2(1, 1), BodyType2D.Dynamic, friction: 0);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 90, () => Phys.Rb(player).Velocity = Phys.Rb(player).Velocity with { X = 5 });
        Assert.True(Phys.Pos(player).X > 2.5f);
    }

    [Fact]
    public void OneWay_DropThroughFallsToTheGroundBelow()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        Platform(s, new Vector2(0, 3));
        var player = Phys.Box(s, "Player", new Vector2(0, 4), new Vector2(1, 1), BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.Equal(3.7f, Phys.Pos(player).Y, 1);
        Phys.Rb(player).DropThroughPlatforms();
        Phys.Run(w, 90);
        Assert.Equal(1.0f, Phys.Pos(player).Y, 1);
        // Back on the ground, the platform is solid again from above.
        player.Transform!.Position = new Vector3(0, 4, 0);
        Phys.Rb(player).Velocity = Vector2.Zero;
        Phys.Run(w, 60);
        Assert.Equal(3.7f, Phys.Pos(player).Y, 1);
    }

    [Fact]
    public void OneWay_UpsideDownPlatformBlocksFromBelowInstead()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        Platform(s, new Vector2(0, 3), degrees: 180);
        var falling = Phys.Box(s, "Falling", new Vector2(-2, 6), new Vector2(1, 1), BodyType2D.Dynamic);
        var jumper = Phys.Box(s, "Jumper", new Vector2(2, 1), new Vector2(1, 1), BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 10);
        Phys.Rb(jumper).Velocity = new Vector2(0, 14);
        float highest = 0;
        Phys.Run(w, 150, () => highest = MathF.Max(highest, Phys.Pos(jumper).Y));
        Assert.Equal(1.0f, Phys.Pos(falling).Y, 1); // fell through the top
        Assert.True(highest < 2.4f);                 // bumped its head on the underside
    }

    [Fact]
    public void OneWay_MovingPlatformLiftsWhatStandsOnIt()
    {
        var s = new Scene("t");
        var lift = Platform(s, new Vector2(0, 0), body: BodyType2D.Kinematic);
        var player = Phys.Box(s, "Player", new Vector2(0, 0.71f), new Vector2(1, 1), BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60, () => Phys.Rb(lift).Velocity = new Vector2(0, 2));
        Assert.Equal(Phys.Pos(lift).Y + 0.7f, Phys.Pos(player).Y, 1);
        Assert.True(Phys.Pos(player).Y > 2);
    }

    [Fact]
    public void OneWay_StillBlocksRaysAndIsFoundByOverlaps()
    {
        var s = new Scene("t");
        var platform = Platform(s, new Vector2(0, 3));
        using var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        Assert.Equal(3.2f, w.Raycast(new Vector2(0, 6), -Vector2.UnitY, 10)!.Value.Point.Y, 3);
        Assert.Contains(platform, w.OverlapCircle(new Vector2(0, 3), 0.1f));
    }

    [Fact]
    public void OneWayPolygon_WorksLikeAOneWayBox()
    {
        var s = new Scene("t");
        Phys.Ground(s);
        var hill = Polygon(s, "Hill", new Vector2(0, 3), [new(-3, -0.2f), new(3, -0.2f), new(3, 0.2f), new(-3, 0.2f)]);
        hill.GetComponent<PolygonCollider2D>()!.OneWay = true;
        var player = Capsule(s, "Player", new Vector2(0, 1.5f), new Vector2(1, 2), BodyType2D.Dynamic);
        using var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 10);
        Phys.Rb(player).Velocity = new Vector2(0, 16);
        Phys.Run(w, 150);
        Assert.Equal(4.2f, Phys.Pos(player).Y, 1);
    }

    // ------------------------------------------------------------------------------------------------ validation and files

    [Fact]
    public void Validation_ReportsBadCapsulesPolygonsAndOneWayTriggers()
    {
        var s = new Scene();
        var flat = Capsule(s, "Flat", Vector2.Zero, new Vector2(1, 0));
        var crossed = Polygon(s, "Crossed", new Vector2(5, 0), [new(0, 0), new(2, 2), new(2, 0), new(0, 2)]);
        var sensor = Phys.Box(s, "Sensor", new Vector2(10, 0), Vector2.One, trigger: true);
        sensor.GetComponent<BoxCollider2D>()!.OneWay = true;
        var fine = Polygon(s, "Fine", new Vector2(15, 0), LShape);
        var pill = Capsule(s, "Pill", new Vector2(20, 0), new Vector2(1, 2), BodyType2D.Dynamic);

        var issues = new IssueList();
        Physics2DValidation.Validate(s, issues, "Scenes/Test.scene.json");
        var items = issues.Items;
        Assert.Contains("Flat", Assertions.HasIssue(items, Physics2DIssueCodes.InvalidCapsuleSize).Message);
        var bad = Assertions.HasIssue(items, Physics2DIssueCodes.InvalidPolygon);
        Assert.Contains("crosses itself", bad.Message);
        Assert.EndsWith(".points", bad.JsonPath);
        Assert.Equal(IssueSeverity.Info, Assertions.HasIssue(items, Physics2DIssueCodes.OneWayOnTrigger).Severity);
        Assert.DoesNotContain(items, i => i.Message.Contains("'Fine'") || i.Message.Contains("'Pill'"));
    }

    [Fact]
    public void PolygonPoints_RoundTripThroughASceneFile()
    {
        var s = new Scene("t");
        var rock = Polygon(s, "Rock", Vector2.Zero, [new(-1, 0), new(1.25f, 0), new(0, 0.5f)]);
        rock.GetComponent<PolygonCollider2D>()!.OneWay = true;
        var serializer = new Tessera.Serialization.SceneSerializer();
        var json = serializer.Serialize(s);
        Assert.Contains("1.25", json);
        var back = serializer.Deserialize(json, new IssueList());
        var poly = back.Objects.Single().GetComponent<PolygonCollider2D>()!;
        Assert.Equal(new Vector2[] { new(-1, 0), new(1.25f, 0), new(0, 0.5f) }, poly.Points);
        Assert.True(poly.OneWay);
    }
}
