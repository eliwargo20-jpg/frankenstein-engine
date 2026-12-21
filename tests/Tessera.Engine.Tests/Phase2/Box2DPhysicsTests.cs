using System.Numerics;
using Tessera.Physics2D;
using Tessera.SceneManagement;

namespace Tessera.Engine.Tests;

/// <summary>Box2D-backed <see cref="PhysicsWorld2D"/>: behaviour that is new with Box2D, and the static outline merger.</summary>
public class Box2DPhysicsTests
{
    // ------------------------------------------------------------------------------------------------ outlines

    private static OutlineBox B(float x0, float y0, float x1, float y1, int group = 0) => new(new Vector2(x0, y0), new Vector2(x1, y1), group);

    private static float SignedArea(OutlineLoop loop)
    {
        float a = 0;
        for (int i = 0; i < loop.Points.Count; i++)
        {
            var p = loop.Points[i];
            var q = loop.Points[(i + 1) % loop.Points.Count];
            a += p.X * q.Y - q.X * p.Y;
        }
        return a / 2;
    }

    [Fact]
    public void Outline_TwoTouchingBoxes_BecomeOneRectangle()
    {
        var unmerged = new List<int>();
        var loops = StaticOutline2D.Build(new[] { B(0, 0, 1, 1), B(1, 0, 2, 1) }, unmerged);
        var loop = Assert.Single(loops);
        Assert.Empty(unmerged);
        Assert.Equal(4, loop.Points.Count);
        Assert.Equal(2f, SignedArea(loop), 4); // counter-clockwise
    }

    [Fact]
    public void Outline_DifferentGroups_KeepTheirOwnSegments()
    {
        var loops = StaticOutline2D.Build(new[] { B(0, 0, 1, 1, group: 0), B(1, 0, 2, 1, group: 1) }, new List<int>());
        var loop = Assert.Single(loops);
        Assert.Equal(6, loop.Points.Count); // the seam corner stays on the top and the bottom
        Assert.Contains(0, loop.SegmentBoxes);
        Assert.Contains(1, loop.SegmentBoxes);
    }

    [Fact]
    public void Outline_SeparateBoxes_GetSeparateLoops_AndAnLShapeHasSixCorners()
    {
        var loops = StaticOutline2D.Build(new[] { B(0, 0, 1, 1), B(5, 5, 6, 6) }, new List<int>());
        Assert.Equal(2, loops.Count);

        var l = StaticOutline2D.Build(new[] { B(0, 0, 2, 1), B(0, 1, 1, 2) }, new List<int>());
        Assert.Equal(6, Assert.Single(l).Points.Count);
        Assert.Equal(3f, SignedArea(l[0]), 4);
    }

    [Fact]
    public void Outline_RingOfTiles_HasAnOuterLoopAndAClockwiseHole()
    {
        var boxes = new List<OutlineBox>();
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 3; x++)
                if (x != 1 || y != 1) boxes.Add(B(x, y, x + 1, y + 1));
        var loops = StaticOutline2D.Build(boxes, new List<int>());
        Assert.Equal(2, loops.Count);
        Assert.Contains(loops, l => MathF.Abs(SignedArea(l) - 9f) < 1e-3f);
        Assert.Contains(loops, l => MathF.Abs(SignedArea(l) + 1f) < 1e-3f);
    }

    [Fact]
    public void Outline_CornerTouchingBoxes_StaySimpleLoops()
    {
        var loops = StaticOutline2D.Build(new[] { B(0, 0, 1, 1), B(1, 1, 2, 2) }, new List<int>());
        Assert.Equal(2, loops.Count);
        Assert.All(loops, l => Assert.Equal(4, l.Points.Count));
    }

    [Fact]
    public void Outline_TooLargeToMerge_IsLeftAsPlainBoxes()
    {
        var unmerged = new List<int>();
        var loops = StaticOutline2D.Build(new[] { B(0, 0, 1, 1), B(1, 0, 2, 1), B(0, 1, 1, 2) }, unmerged, maxCells: 1);
        Assert.Empty(loops);
        Assert.Equal(new[] { 0, 1, 2 }, unmerged.OrderBy(i => i));
    }

    // ------------------------------------------------------------------------------------------------ simulation

    [Fact]
    public void SlidingOverTilesOfDifferentObjects_NeverSnags_AndReportsTheTileUnderneath()
    {
        var s = new Scene();
        for (int x = -2; x <= 20; x++) Phys.Box(s, $"Tile{x}", new Vector2(x, 0), Vector2.One, friction: x % 2 == 0 ? 0f : 0.01f);
        var player = Phys.Box(s, "Player", new Vector2(0, 0.9f), new Vector2(0.8f, 0.8f), BodyType2D.Dynamic, friction: 0);
        var rec = player.AddComponent(new Physics2DRecorder());
        var rb = Phys.Rb(player);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 120, () => rb.Velocity = new Vector2(5, rb.Velocity.Y));
        Assert.InRange(Phys.Pos(player).X, 9.9f, 10.1f);
        var last = rec.Infos[^1];
        Assert.StartsWith("Tile", last.Other.Name);
        Assert.InRange(int.Parse(last.Other.Name[4..]), 9, 11);
        Assert.Equal(new Vector2(0, 1), last.Normal);
    }

    [Fact]
    public void BodyStartingInsideTheFloor_IsPushedOutOnTop()
    {
        var s = new Scene();
        Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 0.2f), Vector2.One, BodyType2D.Dynamic); // centre inside the ground
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.InRange(Phys.Pos(box).Y, 0.98f, 1.02f);
        Assert.True(Phys.Rb(box).IsGrounded);
    }

    [Fact]
    public void PressingIntoAWallInMidAir_SlidesDown_UnlessWallFrictionIsOn()
    {
        float FallWith(bool wallFriction)
        {
            var s = new Scene();
            Phys.Box(s, "Wall", new Vector2(1, 0), new Vector2(1, 40), friction: 0.8f);
            var box = Phys.Box(s, "Box", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic, friction: 0.8f);
            var rb = Phys.Rb(box);
            var w = new PhysicsWorld2D(s, Phys.G) { WallFriction = wallFriction };
            Phys.Run(w, 60, () => rb.Velocity = new Vector2(8, rb.Velocity.Y));
            return -Phys.Pos(box).Y;
        }
        Assert.True(FallWith(false) > 9f, $"fell {FallWith(false)}");
        Assert.True(FallWith(true) < 2f, $"fell {FallWith(true)}");
    }

    [Fact]
    public void BoxesStack_AndStayStacked()
    {
        var s = new Scene();
        Phys.Ground(s);
        var boxes = new List<Tessera.EntityComponentSystem.GameObject>();
        for (int i = 0; i < 6; i++) boxes.Add(Phys.Box(s, $"Box{i}", new Vector2(0, 1 + i * 1.05f), Vector2.One, BodyType2D.Dynamic));
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 300);
        for (int i = 0; i < boxes.Count; i++)
        {
            Assert.InRange(Phys.Pos(boxes[i]).Y, 1 + i - 0.05f, 1 + i + 0.05f);
            Assert.InRange(Phys.Pos(boxes[i]).X, -0.05f, 0.05f);
        }
    }

    [Fact]
    public void BouncyBall_BouncesBackUp()
    {
        var s = new Scene();
        Phys.Ground(s);
        var ball = Phys.Circle(s, "Ball", new Vector2(0, 5), 0.5f, BodyType2D.Dynamic, bounce: 0.9f);
        var w = new PhysicsWorld2D(s, Phys.G);
        float lowest = float.MaxValue, highestAfter = float.MinValue;
        bool bounced = false;
        Phys.Run(w, 180, () =>
        {
            var y = Phys.Pos(ball).Y;
            if (Phys.Rb(ball).Velocity.Y > 0) bounced = true;
            if (!bounced) lowest = MathF.Min(lowest, y);
            else highestAfter = MathF.Max(highestAfter, y);
        });
        Assert.True(bounced);
        Assert.InRange(lowest, 0.95f, 1.05f);
        Assert.True(highestAfter > 3.5f, $"bounced to {highestAfter}");
    }

    [Fact]
    public void HeavyBody_PushesLightBody()
    {
        var s = new Scene();
        var heavy = Phys.Box(s, "Heavy", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        var light = Phys.Box(s, "Light", new Vector2(2, 0), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(heavy).Mass = 10;
        Phys.Rb(heavy).GravityScale = 0;
        Phys.Rb(light).GravityScale = 0;
        Phys.Rb(heavy).Velocity = new Vector2(4, 0);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 60);
        Assert.True(Phys.Rb(light).Velocity.X > 3f, $"light moves at {Phys.Rb(light).Velocity.X}");
        Assert.True(Phys.Rb(heavy).Velocity.X > 2.5f, $"heavy moves at {Phys.Rb(heavy).Velocity.X}");
    }

    [Fact]
    public void ChangingTheGround_RebuildsIt()
    {
        var s = new Scene();
        var ground = Phys.Ground(s);
        var box = Phys.Box(s, "Box", new Vector2(0, 1), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        Phys.Run(w, 30);
        Assert.InRange(Phys.Pos(box).Y, 0.98f, 1.02f);
        s.Remove(ground.Id);
        Phys.Run(w, 30);
        Assert.True(Phys.Pos(box).Y < -1f);
    }

    [Fact]
    public void DisposedWorld_DoesNothing_AndUndisposedWorldsAreReclaimed()
    {
        var s = new Scene();
        var box = Phys.Box(s, "Box", new Vector2(0, 0), Vector2.One, BodyType2D.Dynamic);
        var w = new PhysicsWorld2D(s, Phys.G);
        w.Step(Phys.Dt);
        w.Dispose();
        Assert.True(w.IsDisposed);
        var y = Phys.Pos(box).Y;
        w.Step(Phys.Dt);
        Assert.Equal(y, Phys.Pos(box).Y);

        // Box2D has 128 world slots; worlds nobody disposed are reclaimed instead of running out.
        for (int i = 0; i < 300; i++)
        {
            var scene = new Scene();
            Phys.Box(scene, "B", Vector2.Zero, Vector2.One, BodyType2D.Dynamic);
            new PhysicsWorld2D(scene, Phys.G).Step(Phys.Dt);
        }
    }
}
