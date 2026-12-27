using System.Diagnostics;
using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Navigation;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.SceneManagement;
using Tessera.Tilemaps;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>Characters that find their own way, in played games.</summary>
public sealed class WalkingTests
{
    private static GameOnDisk Yard(float size = 30)
    {
        var g = new GameOnDisk(SceneDimension.ThreeD);
        Block(g, "Ground", 0, -0.5f, 0, size, 1, size);
        return g;
    }

    private static GameObject Block(GameOnDisk g, string name, float x, float y, float z, float w, float h, float d, Vector3 turn = default)
    {
        var o = g.Object(name, x, y, z, new BoxCollider3D { Size = new(w, h, d) });
        o.Transform!.Rotation = turn;
        return o;
    }

    private static GameObject Bot(GameOnDisk g, string name, float x, float y, float z, string? code = null)
    {
        var o = g.Object(name, x, y, z, new Rigidbody3D { CanRotate = false }, new CapsuleCollider3D { Radius = 0.35f, Height = 1.5f, Center = new(0, 0.75f, 0), Friction = 0 });
        if (code is not null) g.Script(o, name.ToLowerInvariant(), "var n = 0\nvar no = 0\nvar yes = false\nvar far = 0\n" + code);
        return o;
    }

    private const string Go = "when gameStarts { walking.walkTo(\"0, 0, -6\", 4, \"and wait\")\n n += 1 }\nwhen walking.whenArrived { n += 10 }\nwhen walking.whenNoWay { no += 1 }";

    private static void Near(Vector3 expected, Vector3 real, float within = 0.12f) => Assert.True(Vector3.Distance(expected, real) < within, $"expected {expected}, but it is at {real}");
    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    // ---- 3D

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WalksAroundAWall_AndTellsThatItArrived(bool realistic)
    {
        using var g = Yard();
        g.Project.Settings.Physics.Realistic3D = realistic;
        g.Project.SaveSettings();
        Block(g, "Wall", 0, 1, 0, 8, 2, 0.4f);
        Bot(g, "Bot", 0, 0, 6, Go);
        g.Play();
        float side = 0, touched = float.MaxValue;
        g.Frames(400, () =>
        {
            var at = g.At("Bot");
            side = MathF.Max(side, MathF.Abs(at.X));
            touched = MathF.Min(touched, Vector2.Distance(new(at.X, at.Z), new(Math.Clamp(at.X, -4, 4), Math.Clamp(at.Z, -0.2f, 0.2f))));
        });
        Near(new(0, 0, -6), g.At("Bot"));
        Assert.InRange(side, 4.3f, 5.2f);
        Assert.True(touched > 0.33f, $"{touched}");
        Assert.Equal(11, g.Number("Bot", "n"));
        Assert.Equal(0, g.Number("Bot", "no"));
        Assert.Empty(g.Problems);
        var stood = g.At("Bot");
        g.Frames(60);
        Near(stood, g.At("Bot"), 0.01f);
    }

    [Fact]
    public void WalksWithoutABody_AlongTheFloor()
    {
        using var g = Yard();
        Block(g, "Wall", 0, 1, 0, 8, 2, 0.4f);
        g.Script(g.Object("Bot", 0, 0, 6), "bot", "var n = 0\nvar no = 0\n" + Go);
        g.Play().Frames(400);
        Near(new(0, 0, -6), g.At("Bot"));
        Assert.Equal(11, g.Number("Bot", "n"));
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void WalksUpARamp_AndOntoAStep_ButNotOntoABox()
    {
        using var g = Yard();
        // A floor 2 high from z -4 on, with a ramp to it that begins at about z 1.7. Then a low step, and a box that is too high.
        Block(g, "Deck", 0, 1, -8, 6, 2, 8);
        float slope = MathF.Atan2(2, 5.7f), length = MathF.Sqrt(2 * 2 + 5.7f * 5.7f);
        Block(g, "Ramp", 0, 1 - 0.1f / MathF.Cos(slope), -4 + 5.7f / 2, 2, 0.2f, length, new(slope * 180 / MathF.PI, 0, 0));
        Block(g, "Step", 0, 2.1f, -9, 2, 0.2f, 2);
        Block(g, "Box", 2.2f, 2.5f, -9, 1, 1, 1);
        Bot(g, "Bot", 4, 0, 6, """
            when gameStarts { walking.walkTo("0, 2.2, -9", 3, "and wait")
             n = 1 }
            when message("ask") { yes = walking.canReach("2.2, 3, -9")
             far = walking.wayLength("0, 2, -5") }
            """);
        g.Play().Frames(480);
        Near(new(0, 2.2f, -9), g.At("Bot"), 0.15f);
        Assert.Equal(1, g.Number("Bot", "n"));
        g.Send("ask");
        g.Frames(2);
        Assert.False(g.Value("Bot", "yes").AsBool());
        Assert.InRange(g.Number("Bot", "far"), 3.9, 4.3);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void AStepThatIsTooHigh_AndASteepRamp_AreNoWay()
    {
        using var g = Yard();
        Block(g, "Deck", 0, 0.25f, -6, 6, 0.5f, 6);
        Block(g, "Steep", 0, 0, -2.7f, 2, 0.2f, 1.4f, new(60, 0, 0));
        Bot(g, "Bot", 0, 0, 6, "when gameStarts { walking.walkTo(\"0, 0.5, -6\", 4, \"and go on\")\n n = 1 }\nwhen walking.whenNoWay { no += 1 }\nwhen walking.whenArrived { n = 5 }");
        g.Play().Frames(300);
        Assert.Equal(1, g.Number("Bot", "n"));
        Assert.Equal(1, g.Number("Bot", "no"));
        Assert.True(g.At("Bot").Y < 0.1f);
        Assert.True(g.At("Bot").Z < 0, "it goes as near as it can");
        Assert.False(g.Get("Bot").GetComponent<PathWalker>()!.IsWalking);
    }

    [Fact]
    public void APlaceInsideAHouse_IsNoWay_ButItGoesToTheWall()
    {
        using var g = Yard();
        Block(g, "House", 0, 2, -5, 8, 4, 8);
        Bot(g, "Bot", 0, 0, 6, "when gameStarts { walking.walkTo(\"0, 0, -4\", 4, \"and wait\")\n n = 1 }\nwhen walking.whenNoWay { no += 1 }");
        g.Play().Frames(200);
        Assert.Equal((1, 1), (g.Number("Bot", "n"), g.Number("Bot", "no")));
        Assert.InRange(g.At("Bot").Z, -0.7f, -0.3f);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void WalksOverABridge_AndUnderIt()
    {
        using var g = Yard();
        Block(g, "Bridge", 0, 2.4f, 0, 14, 0.2f, 2);
        Block(g, "Low", 0, 1.2f, 6, 14, 0.2f, 2);
        Bot(g, "Over", -6, 2.5f, 0, "when gameStarts { walking.walkTo(\"6, 2.5, 0\", 4, \"and wait\")\n n = 1 }");
        Bot(g, "Under", 2, 0, 3, "when gameStarts { walking.walkTo(\"2, 0, -3\", 4, \"and wait\")\n n = 1 }");
        Bot(g, "Long", -3, 0, 4, "when gameStarts { far = walking.wayLength(\"-3, 0, 8\") }");
        g.Play().Frames(240);
        Near(new(6, 2.5f, 0), g.At("Over"));
        Near(new(2, 0, -3), g.At("Under"));
        Assert.True(g.Number("Long", "far") > 9, $"{g.Number("Long", "far")}"); // there is no room under the low one
    }

    [Fact]
    public void ADoorThatOpens_LetsItThrough()
    {
        using var g = Yard();
        foreach (var (name, x, z, w, d) in new[] { ("N", 0f, -3f, 6f, 0.2f), ("W", -3f, 0f, 0.2f, 6f), ("E", 3f, 0f, 0.2f, 6f), ("S1", -2f, 3f, 2.2f, 0.2f), ("S2", 2f, 3f, 2.2f, 0.2f) }) Block(g, name, x, 1, z, w, 2, d);
        Block(g, "Door", 0, 1, 3, 1.8f, 2, 0.2f);
        Bot(g, "Bot", 0, 0, 0, "when gameStarts { yes = walking.canReach(\"0, 0, 8\")\n walking.walkTo(\"0, 0, 8\", 4, \"and wait\")\n n += 1 }\nwhen walking.whenNoWay { no += 1 }\nwhen message(\"again\") { walking.walkTo(\"0, 0, 8\", 4, \"and wait\")\n n += 1 }");
        Bot(g, "Fan", 1.5f, 0, 0, "when gameStarts { walking.follow(\"Flag\", 4, 1) }\nwhen walking.whenNoWay { no += 1 }\nwhen walking.whenArrived { n += 1 }");
        g.Object("Flag", 5, 0, 8);
        g.Play().Frames(120);
        Assert.False(g.Value("Bot", "yes").AsBool());
        Assert.Equal(1, g.Number("Bot", "no"));
        Assert.Equal(1, g.Number("Bot", "n")); // "and wait" doesn't wait for ever
        Assert.True(g.At("Bot").Z is > 1 and < 2.7f);
        Assert.Equal(1, g.Number("Fan", "no"));
        g.Get("Door").Transform!.Position = new(0, 5, 3);
        g.Frames(10);
        g.Send("again");
        g.Frames(300);
        Near(new(0, 0, 8), g.At("Bot"));
        Assert.Equal(2, g.Number("Bot", "n"));
        Assert.Equal(1, g.Number("Fan", "n")); // following goes on by itself when the door is open
        Assert.InRange(Flat(new(5, 0, 8), g.At("Fan")), 0.9f, 1.4f);
    }

    [Fact]
    public void FollowsSomebodyWhoWalksAround_AndStopsWhenAsked()
    {
        using var g = Yard();
        Block(g, "Wall", 0, 1, 0, 8, 2, 0.4f);
        Bot(g, "Player", 0, 0, -3);
        Bot(g, "Bot", 0, 0, 6, "when gameStarts { walking.follow(\"Player\", 4, 2) }\nwhen walking.whenArrived { n += 1 }\nwhen message(\"stop\") { walking.stop() }");
        g.Play().Frames(300);
        float Apart() => Flat(g.At("Bot"), g.At("Player"));
        Assert.InRange(Apart(), 1.7f, 2.4f);
        Assert.Equal(1, g.Number("Bot", "n"));
        var player = g.Get("Player").GetComponent<Rigidbody3D>()!;
        for (int i = 0; i < 180; i++) { player.Velocity = player.Velocity with { X = 3 }; g.Frames(1); }
        Assert.InRange(Apart(), 1.5f, 3.2f);
        for (int i = 0; i < 60; i++) { player.Velocity = player.Velocity with { X = i < 40 ? 8 : 0 }; g.Frames(1); }
        g.Frames(120);
        Assert.Equal(2, g.Number("Bot", "n")); // it was left behind, and caught up
        g.Send("stop");
        g.Frames(5);
        var stood = g.At("Bot");
        for (int i = 0; i < 60; i++) { player.Velocity = player.Velocity with { Z = -3 }; g.Frames(1); }
        Near(stood, g.At("Bot"), 0.05f);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void FollowingWithoutADistance_RunsIntoTheOther()
    {
        using var g = Yard();
        Bot(g, "Player", 0, 0, -3);
        Bot(g, "Bot", 0, 0, 3, "when gameStarts { walking.follow(\"Player\", 4, 0) }");
        var hit = false;
        g.Play();
        g.Frames(200, () => hit |= Flat(g.At("Bot"), g.At("Player")) < 0.75f);
        Assert.True(hit);
    }

    [Fact]
    public void ManyWalkers_InABigYard_AreFastEnough()
    {
        using var g = Yard(100);
        for (int i = 0; i < 60; i++) Block(g, "Box" + i, i * 37 % 90 - 45, 1, i * 53 % 90 - 45, 5, 2, 1, new(0, i * 31, 0));
        for (int i = 0; i < 20; i++) Bot(g, "Bot" + i, i * 4 - 40, 0, 48, i == 0 ? "when gameStarts { walking.follow(\"Player\", 4, 1) }" : null);
        for (int i = 1; i < 20; i++) g.Scene.FindByName("Bot" + i)!.AddComponent(new PathWalker());
        Bot(g, "Player", 0, 0, -48);
        g.Play();
        for (int i = 1; i < 20; i++) g.Get("Bot" + i).GetComponent<PathWalker>()!.Follow(g.Get("Player"), 1, 4);
        var body = g.Get("Player").GetComponent<Rigidbody3D>()!;
        int frame = 0;
        double slowest = 0, whole = 0;
        var clock = new Stopwatch();
        g.Frames(30);
        for (; frame < 600; frame++)
        {
            body.Velocity = body.Velocity with { X = frame / 120 % 2 == 0 ? 3 : -3 };
            clock.Restart();
            g.Frames(1);
            whole += clock.Elapsed.TotalMilliseconds;
            slowest = Math.Max(slowest, clock.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine($"20 walkers: {whole / frame:0.0} ms per frame, slowest {slowest:0.0} ms");
        Assert.True(whole / frame < 16, $"{whole / frame} ms");
        Assert.All(Enumerable.Range(0, 20), i => Assert.True(g.At("Bot" + i).Z < 20, $"Bot{i} is at {g.At("Bot" + i)}"));
    }

    // ---- 2D, seen from above

    private static GameObject Flatbot(GameOnDisk g, float x, float y, string code, float gravity = 0)
    {
        var o = g.Object("Bot", x, y, 0, new Rigidbody2D { GravityScale = gravity, CanRotate = false }, new CircleCollider2D { Radius = 0.35f }, new SpriteRenderer());
        g.Script(o, "bot", "var n = 0\nvar no = 0\nvar yes = false\nvar far = 0\n" + code);
        return o;
    }

    [Fact]
    public void In2D_WalksAroundTurnedAndRoundAndPointedThings()
    {
        using var g = new GameOnDisk();
        var wall = g.Object("Wall", 0, 0, 0, new BoxCollider2D { Size = new(6, 0.5f) });
        wall.Transform!.Rotation = new(0, 0, 90);
        g.Object("Round", -3, 0, 0, new CircleCollider2D { Radius = 1 });
        g.Object("Pointed", 3, 0, 0, new PolygonCollider2D { Points = [new(-1, -1), new(1, -1), new(0, 1)] });
        Flatbot(g, -6, 0, "when gameStarts { walking.walkTo(\"6, 0\", 5, \"and wait\")\n n = 1 }");
        g.Play();
        float high = 0;
        g.Frames(300, () => high = MathF.Max(high, MathF.Abs(g.At("Bot").Y)));
        Near(new(6, 0, 0), g.At("Bot"));
        Assert.InRange(high, 3.3f, 4.2f);
        Assert.Equal(1, g.Number("Bot", "n"));
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void In2D_WalksThroughAMazeOfTiles()
    {
        using var g = new GameOnDisk();
        // S goes to E; the corridors are one tile wide.
        string[] rows = ["#########", "#S#     #", "# # ### #", "# # # # #", "#   # #E#", "#########"];
        var tiles = rows.SelectMany(r => r.Select(c => c == '#' ? 0 : -1)).ToArray();
        g.Object("Maze", 0, 0, 0, new Tilemap { Columns = 9, Tiles = tiles, CellSize = new(1, 1) });
        var map = g.Scene.FindByName("Maze")!.GetComponent<Tilemap>()!;
        Vector2 start = map.CellToWorld(g.Scene, 1, 1), end = map.CellToWorld(g.Scene, 7, 4);
        Flatbot(g, start.X, start.Y, System.FormattableString.Invariant($"when gameStarts {{ far = walking.wayLength(\"{end.X}, {end.Y}\")\n walking.walkTo(\"{end.X}, {end.Y}\", 4, \"and wait\")\n n = 1 }}"));
        g.Play().Frames(400);
        Near(new(end, 0), g.At("Bot"));
        Assert.Equal(1, g.Number("Bot", "n"));
        Assert.InRange(g.Number("Bot", "far"), 11, 15);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void InASideView_ItWalksLeftAndRight_AndSaysWhy()
    {
        using var g = new GameOnDisk();
        g.Object("Ground", 0, -1, 0, new BoxCollider2D { Size = new(30, 1) });
        Flatbot(g, 4, 0, "when gameStarts { walking.walkTo(\"-4, 3\", 4, \"and wait\")\n n = 1 }", gravity: 1);
        g.Play().Frames(200);
        Assert.Equal(-4, g.At("Bot").X, 0.1);
        Assert.Equal(1, g.Number("Bot", "n"));
        Assert.True(g.Get("Bot").GetComponent<SpriteRenderer>()!.FlipX);
        Assert.Contains("only walks left and right", Assert.Single(g.Problems));
    }

    [Fact]
    public void Checking_TellsWhatCantWalk()
    {
        using var g = new GameOnDisk();
        var o = g.Object("Bot", 0, 0, 0, new Rigidbody2D { GravityScale = 1 }, new CircleCollider2D(), new PathWalker());
        string[] Check()
        {
            var issues = new Validation.IssueList();
            Gameplay.GameplayValidation.Validate(g.Scene, issues);
            return issues.Items.Select(i => i.Code).ToArray();
        }
        Assert.Equal(["TS1715"], Check());
        o.GetComponent<Rigidbody2D>()!.BodyType = BodyType2D.Static;
        Assert.Equal(["TS1716"], Check());
        (o.GetComponent<Rigidbody2D>()!.BodyType, o.GetComponent<Rigidbody2D>()!.GravityScale) = (BodyType2D.Dynamic, 0);
        Assert.Empty(Check());
        o.AddComponent(new Gameplay.TopDownController2D());
        Assert.Equal(["TS1713"], Check());
    }

    [Fact]
    public void TheSameGame_IsPlayedTheSameWay()
    {
        Vector3[] Run()
        {
            using var g = Yard();
            Block(g, "Wall", 0, 1, 0, 8, 2, 0.4f);
            Bot(g, "Bot", 0.3f, 0, 6, Go);
            var way = new List<Vector3>();
            g.Play().Frames(200, () => way.Add(g.At("Bot")));
            return way.ToArray();
        }
        Assert.Equal(Run(), Run());
    }
}
