using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Tilemaps;
using Tessera.UI;
using Tessera.Validation;
using Tessera.VisualScripting;
using Xunit;

namespace Tessera.Engine.Tests.Games;

/// <summary>
/// The yardstick for the block language: Crimson Circle made only with blocks does what the C# version does. The numbers T01–T20 are
/// the acceptance points of the game's specification, as in <c>tests/CrimsonCircle.Tests</c>.
/// </summary>
public class CrimsonCircleBlocksTests
{
    [Fact]
    public void Project_IsValid_AndHasNoCSharp()
    {
        var report = ProjectValidator.Validate(BlocksGame.ProjectPath);
        var issues = report.Issues.Where(i => i.Severity != IssueSeverity.Info && i.Code != IssueCodes.MissingFolder).ToList();
        Assert.True(issues.Count == 0, string.Join("\n", issues));
        Assert.Empty(Directory.EnumerateFiles(BlocksGame.ProjectPath, "*.cs", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(Key.W, 0, 1)]
    [InlineData(Key.S, 0, -1)]
    [InlineData(Key.A, -1, 0)]
    [InlineData(Key.D, 1, 0)]
    public void T01_WasdMovesThePlayer(Key key, int x, int y)
    {
        using var game = new BlocksGame().Play();
        var from = game.HeroAt;
        game.State.SetKey(key, true);
        game.Step(20);
        var moved = game.HeroAt - from;
        Assert.True(Vector2.Dot(moved, new Vector2(x, y)) > 0.8f, $"moved {moved}");
        Assert.True(MathF.Abs(moved.X * y) + MathF.Abs(moved.Y * x) < 0.05f, $"moved {moved}");
    }

    [Fact]
    public void T02_DiagonalMovementIsNotFaster()
    {
        using var game = new BlocksGame().Play();
        game.State.SetKey(Key.D, true);
        game.Step(20);
        float straight = game.Hero.GetComponent<Rigidbody2D>()!.Velocity.Length();
        game.State.SetKey(Key.W, true);
        game.Step(20);
        Assert.Equal(straight, game.Hero.GetComponent<Rigidbody2D>()!.Velocity.Length(), 0.1f);
        Assert.Equal(5.4f, straight, 0.1f);
    }

    [Fact]
    public void T03_T05_ThePlayerTurnsToTheMouse_AlsoWhileWalking()
    {
        using var game = new BlocksGame().Play();
        game.State.SetKey(Key.A, true);
        foreach (var (d, angle) in new[] { (new Vector2(5, 0), 0f), (new Vector2(0, 4), 90f), (new Vector2(-5, 0), 180f) })
        {
            game.Step(12, () => game.AimAt(game.HeroAt + d));
            float off = (game.Hero.Transform!.Rotation.Z - angle + 900) % 360 - 180;
            Assert.True(MathF.Abs(off) < 4, $"aims {game.Hero.Transform.Rotation.Z}, not {angle}");
        }
        Assert.True(game.Hero.GetComponent<Rigidbody2D>()!.Velocity.X < -5);
    }

    [Fact]
    public void T06_T07_HoldingTheButtonFiresAgainAndAgain_TowardTheMouse()
    {
        using var game = new BlocksGame().Play();
        void Aim() => game.AimAt(game.HeroAt + new Vector2(0, 5));
        game.Step(20, Aim);
        game.Fire(true);
        var seen = new HashSet<string>();
        game.Step(60, () => { Aim(); foreach (var s in game.Tagged("Shot")) seen.Add(s.Id); });
        Assert.InRange(seen.Count, 5, 7);
        Assert.All(game.Tagged("Shot"), s => { var v = s.GetComponent<Rigidbody2D>()!.Velocity; Assert.True(v.Y > 15 && MathF.Abs(v.X) < v.Y * 0.1f, $"flies {v}"); });
        game.Fire(false);
        game.Step(60);
        Assert.Empty(game.Tagged("Shot"));
    }

    [Fact]
    public void T08_EnemiesFindTheWay_AlsoAroundWalls()
    {
        using var game = new BlocksGame().Play();
        // A wall between them: the straight way is closed.
        var ground = game.Obj("Ground").GetComponent<Tilemap>()!;
        var (column, row) = ground.WorldToCell(game.Scene, game.HeroAt);
        for (int c = -7; c <= 7; c++)
            for (int r = -1; r <= 9; r++) Assert.True(ground.SetTile(column + c, row - r, r == 3 && Math.Abs(c) < 6 ? 16 : 0));
        Assert.True(ground.IsSolidTile(16));
        game.Step(2);
        var start = game.HeroAt + new Vector2(0, 6);
        var enemy = game.Spawn("Crawler", start);
        game.Set("health", 1e6);
        float aside = 0;
        game.StepUntil(() => Vector2.Distance(BlocksGame.At(enemy), game.HeroAt) < 1.2f, 900, () => aside = MathF.Max(aside, MathF.Abs(BlocksGame.At(enemy).X - start.X)));
        Assert.True(aside > 4.5f, $"it only went {aside} aside, through the wall?");
        game.StepUntil(() => game.Number("taken") > 0, 200);
    }

    [Fact]
    public void T09_T10_EnemiesBleedAndDie_AndLeaveExperience()
    {
        using var game = new BlocksGame().Play();
        var enemy = game.Spawn("Crawler", game.HeroAt + new Vector2(4, 0));
        game.Fire(true);
        game.StepUntil(() => !game.Scene.Objects.Contains(enemy), 300, () => game.AimAt(BlocksGame.At(enemy)));
        Assert.Equal(1, game.Number("killed"));
        Assert.NotEmpty(game.Tagged("Orb"));
        Assert.NotEmpty(game.Tagged("Mark"));
        Assert.True(game.NumberOf("Blood Bolt", "dealt") >= 20);
    }

    public static TheoryData<string> Weapons()
    {
        var data = new TheoryData<string>();
        using var game = new BlocksGame();
        foreach (var w in game.Tagged("Weapon")) data.Add(w.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Weapons))]
    public void T11_EveryWeaponHits(string weapon)
    {
        using var game = new BlocksGame().Play();
        game.Value("owned").AsList()!.Clear();
        game.Script(game.Obj("Blood Bolt")).SetVariable("level", BlockValue.Number(0));
        game.Give(weapon);
        game.Set("health", 1e6);
        for (int i = 0; i < 6; i++) game.Spawn("Brute", game.HeroAt + new Vector2(3 + i % 2, i - 2.5f), 50);
        game.Fire(true);
        game.StepUntil(() => game.NumberOf(weapon, "dealt") > 0, 400, () => game.AimAt(game.HeroAt + new Vector2(5, 0)));
    }

    [Fact]
    public void T12_TheSameSeedGivesTheSameMap()
    {
        int[] Map(int seed) { using var game = new BlocksGame(seed); return game.Obj("Ground").GetComponent<Tilemap>()!.Tiles.ToArray(); }
        var first = Map(11);
        Assert.Equal(96 * 96, first.Length);
        Assert.Equal(first, Map(11));
        Assert.NotEqual(first, Map(12));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void T13_EverythingOnAMapCanBeReached(int seed)
    {
        using var game = new BlocksGame(seed);
        var map = game.Obj("Ground").GetComponent<Tilemap>()!;
        bool Free(int i) => map.Tiles[i] % 48 / 16 != 1;
        var reached = new bool[map.Tiles.Length];
        var open = new Queue<int>([Array.FindIndex(Enumerable.Range(0, map.Tiles.Length).ToArray(), Free)]);
        reached[open.Peek()] = true;
        while (open.TryDequeue(out int i))
            foreach (int n in new[] { i - 1, i + 1, i - map.Columns, i + map.Columns })
                if (Free(n) && !reached[n]) { reached[n] = true; open.Enqueue(n); }
        Assert.All(Enumerable.Range(0, map.Tiles.Length), i => Assert.True(!Free(i) || reached[i], $"cell {i % map.Columns}, {i / map.Columns} is closed off"));
        Assert.InRange(map.Tiles.Where((_, i) => Free(i)).Count(), 4000, 8600); // of 9216
        Assert.Equal(8, game.Tagged("Pickup").Count()); // 3 chests, 3 guarded chests, 2 shrines
    }

    [Fact]
    public void T14_T18_EnemiesComeFromOutsideTheView_AndItGetsHarder()
    {
        using var game = new BlocksGame().Play(waves: true);
        game.Set("health", 1e6);
        var known = game.Tagged("Enemy").ToHashSet();
        float nearest = float.MaxValue;
        game.Step(600, () =>
        {
            foreach (var e in game.Tagged("Enemy")) if (known.Add(e)) nearest = MathF.Min(nearest, Vector2.Distance(BlocksGame.At(e), game.HeroAt));
        });
        Assert.InRange(known.Count, 8, 60);
        Assert.True(nearest > 12.5f, $"one appeared {nearest} away"); // half the view is 12.4 wide
        int early = known.Count;
        game.Set("runTime", 400);
        game.Set("health", 1e6);
        game.Step(600, () => { foreach (var e in game.Tagged("Enemy")) known.Add(e); });
        Assert.True(known.Count - early > early * 2, $"{early} at first, {known.Count - early} later");
        Assert.True(game.Number("strength") > 4);
    }

    [Fact]
    public void T15_T16_OrbsAreCollected_AndALevelGivesThreeCards()
    {
        using var game = new BlocksGame().Play();
        for (int i = 0; i < 6; i++) game.SpawnCopy("Orb", game.HeroAt + new Vector2(1.5f, i * 0.2f));
        game.StepUntil(() => game.Text("state") == "choice", 200);
        Assert.Equal(2, game.Number("level"));
        var cards = game.Value("options").AsList()!.Items.Select(v => v.AsText()).ToList();
        Assert.Equal(3, cards.Distinct().Count());
        double time = game.Number("runTime");
        game.Step(20);
        Assert.Equal(time, game.Number("runTime")); // the fight waits
        int things = game.Value("owned").AsList()!.Count + game.Value("passives").AsList()!.Count;
        double levels = game.Tagged("Weapon").Sum(w => game.Script(w).GetVariable("level").AsNumber());

        game.Tap(Key.D1); // picks the first card, and doesn't put the weapon away although 1 also means fists
        game.Step(3);
        Assert.Equal("playing", game.Text("state"));
        Assert.False(game.Value("hands").AsBool());
        Assert.True(game.Value("owned").AsList()!.Count + game.Value("passives").AsList()!.Count > things
            || game.Tagged("Weapon").Sum(w => game.Script(w).GetVariable("level").AsNumber()) > levels);
    }

    [Fact]
    public void T17_UpgradesAndEvolutionsChangeTheFight()
    {
        using var game = new BlocksGame().Play();
        double damage = game.NumberOf("Blood Bolt", "damage");
        game.Give("Power", 5);
        Assert.Equal(damage * 1.6, game.NumberOf("Blood Bolt", "damage"), 3);

        // Blood Bolt 5 and Blood Power 2 make the Blood Lance; it is the first card then.
        game.Give("Blood Bolt", 5);
        game.Give("Blood Power", 2);
        game.Send("experience", 1000);
        game.StepUntil(() => game.Text("state") == "choice", 10);
        game.Step(2);
        game.Click("Card 1");
        game.Step(2);
        Assert.Equal(1, game.NumberOf("Blood Lance", "level"));
        Assert.Equal(0, game.NumberOf("Blood Bolt", "level"));
        Assert.Contains(game.Value("owned").AsList()!.Items, v => v.AsText() == "Blood Lance");
    }

    [Fact]
    public void T19_ThreeHundredEnemiesStayPlayable()
    {
        using var game = new BlocksGame().Play();
        game.Set("health", 1e9);
        for (int i = 0; i < 300; i++) game.Spawn(i % 3 == 0 ? "Swarmling" : "Crawler", game.HeroAt + 6 * new Vector2(MathF.Cos(i), MathF.Sin(i)) * (1 + i / 300f), 100);
        game.Step(60);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        game.Step(120);
        double each = clock.Elapsed.TotalMilliseconds / 120;
        Assert.True(each < 60, $"{each:0.0} ms for a frame"); // generous: a debug build on a busy computer. Release: see TESTING.md
        Assert.True(game.Tagged("Enemy").Count() >= 300);
    }

    [Fact]
    public void T20_ARunIsSavedAndGoesOn()
    {
        string saves = Path.Combine(Path.GetTempPath(), "crimson-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            int[] map;
            using (var game = new BlocksGame(21, saves).Play())
            {
                game.Give("Fireball", 3);
                game.Give("Armor", 2);
                game.Set("runTime", 95);
                game.Step(5);
                map = game.Obj("Ground").GetComponent<Tilemap>()!.Tiles.ToArray();
                game.Tap(Key.Escape);
                game.Click("Save Button");
                Assert.Equal("title", game.Text("state"));
            }
            using (var game = new BlocksGame(99, saves))
            {
                Assert.True(game.Shows("Continue Button"));
                game.Click("Continue Button");
                game.StepUntil(() => game.Text("state") == "paused", 200);
                Assert.Equal(map, game.Obj("Ground").GetComponent<Tilemap>()!.Tiles);
                Assert.Equal(3, game.NumberOf("Fireball", "level"));
                Assert.Equal(2, game.NumberOf("Armor", "level"));
                Assert.Equal("1:35", game.Text("clock"));
                game.Click("Resume Button");
                game.Step(2);
                Assert.Equal("playing", game.Text("state"));
            }
        }
        finally { if (Directory.Exists(saves)) Directory.Delete(saves, true); }
    }
}

/// <summary>The parts of the block version around the fight: bosses, chests, the altar, losing and winning.</summary>
public class CrimsonCircleBlocksRunTests
{
    [Theory]
    [InlineData("The Crimson Sovereign")]
    [InlineData("Hollow Star")]
    public void Bosses_GoThroughThreePhases_AndLeaveAChest(string name)
    {
        using var game = new BlocksGame().Play();
        game.Set("health", 1e9);
        var boss = game.Spawn(name, game.HeroAt + new Vector2(5, 0));
        var mind = boss.GetComponents<VisualScript>().Last();
        var attacks = new HashSet<string>();
        for (int phase = 0; phase < 3; phase++)
        {
            game.Step(500, () => attacks.Add(mind.GetVariable("now").AsText()));
            Assert.Equal(phase, mind.GetVariable("phase").AsNumber());
            var body = game.Script(boss);
            body.SetVariable("health", BlockValue.Number(body.GetVariable("full").AsNumber() * (phase == 0 ? 0.6 : 0.3)));
        }
        Assert.True(attacks.Count >= 5, string.Join(", ", attacks));
        int chests = game.Tagged("Pickup").Count(p => p.Name.StartsWith("Chest"));
        game.Script(boss).SetVariable("health", BlockValue.Number(1));
        game.Script(boss).SetVariable("poison", BlockValue.Number(3));
        game.Script(boss).SetVariable("poisonPower", BlockValue.Number(50));
        game.StepUntil(() => game.Number("bosses") == 1, 120);
        Assert.Equal(chests + 1, game.Tagged("Pickup").Count(p => p.Name.StartsWith("Chest")));
    }

    [Fact]
    public void ThreeBosses_WinTheRun_AndTheFightCanGoOn()
    {
        using var game = new BlocksGame().Play();
        for (int i = 0; i < 3; i++) { game.Send("boss down"); game.Step(); }
        game.Step(2);
        Assert.Equal("won", game.Text("state"));
        Assert.Equal(75, game.Number("shards"));
        game.Click("Keep Fighting Button");
        game.Step(2);
        Assert.Equal("playing", game.Text("state"));
        game.Step(70); // the first second is safe
        game.Send("hurt", 1e6); // everyone hears it; only the player has health to lose
        game.StepUntil(() => game.Text("state") == "over", 60);
        Assert.Equal(75, game.Number("shards")); // paid once
    }

    [Fact]
    public void AGuardedChest_OpensWhenItsGuardsAreGone()
    {
        using var game = new BlocksGame().Play();
        var chest = game.Tagged("Pickup").First(p => p.Name.StartsWith("Guarded Chest"));
        game.Set("health", 1e6);
        game.Hero.Transform!.Position = new Vector3(BlocksGame.At(chest) + new Vector2(4, 0), 0);
        game.StepUntil(() => game.Tagged("Enemy").Any(), 60);
        game.Step(5);
        double guards = game.Script(chest).GetVariable("guards").AsNumber();
        Assert.InRange(guards, 2, 5);
        Assert.Equal(guards, game.Tagged("Enemy").Count());
        foreach (var e in game.Tagged("Enemy").ToList())
        {
            game.Script(e).SetVariable("health", BlockValue.Number(1));
            game.Script(e).SetVariable("burn", BlockValue.Number(3));
            game.Script(e).SetVariable("burnPower", BlockValue.Number(50));
        }
        game.StepUntil(() => game.Script(chest).GetVariable("kind").AsText() == "chest", 120);
        game.Hero.Transform.Position = new Vector3(BlocksGame.At(chest) + new Vector2(0.9f, 0), 0);
        game.StepUntil(() => game.Text("state") == "choice", 60);
        Assert.Equal(1, game.Number("chests"));
        Assert.Equal("TREASURE!", game.Obj("Choice Title").GetComponent<Tessera.UI.UiLabel>()!.Text);
    }

    [Fact]
    public void Shards_BuyLastingUpgrades()
    {
        string saves = Path.Combine(Path.GetTempPath(), "crimson-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var game = new BlocksGame(saves: saves))
            {
                game.Set("shards", 100);
                game.Click("Altar Button");
                game.Click("Perk 2"); // Thick Blood: +10 health for 30 shards
                Assert.Equal(70, game.Number("shards"));
                Assert.Equal(1, game.NumberOf("Thick Blood", "level"));
            }
            using (var game = new BlocksGame(saves: saves).Play()) // closed and opened again
            {
                Assert.Equal(70, game.Number("shards"));
                Assert.Equal(110, game.Number("maxHealth"));
                Assert.Equal(110, game.Number("health"));
            }
        }
        finally { if (Directory.Exists(saves)) Directory.Delete(saves, true); }
    }

    [Fact]
    public void ANewRun_StartsClean()
    {
        using var game = new BlocksGame().Play(waves: true);
        game.Give("Magic Ring", 3);
        game.Give("Armor", 2);
        game.Step(200);
        Assert.NotEmpty(game.Tagged("Around"));
        game.Set("health", 1);
        game.Send("burn", 1000);
        game.StepUntil(() => game.Text("state") == "over", 60);
        game.Click("Again Button");
        game.StepUntil(() => game.Text("state") == "playing", 200);
        Assert.Equal(["Blood Bolt"], game.Value("owned").AsList()!.Items.Select(v => v.AsText()));
        Assert.Empty(game.Value("passives").AsList()!.Items);
        Assert.Equal(0, game.Number("killed"));
        Assert.Equal(100, game.Number("health"));
        Assert.Empty(game.Tagged("Around"));
        Assert.Empty(game.Tagged("Enemy"));
    }

    [Fact]
    public void Menus_WorkWithOnlyAGamepad()
    {
        using var g = new BlocksGame();
        var ui = g.Services.Get<UiInput>()!;
        string? Chosen() => ui.Chosen?.GameObject!.Name;
        void Pad(GamepadButton b) { g.State.SetGamepadButton(0, b, true); g.Step(2); g.State.SetGamepadButton(0, b, false); g.Step(3); }
        bool Shown(string screen) => g.Obj(screen).GetComponent<UiPanel>()!.Visible;
        g.Step(5);
        Assert.Equal("New Button", Chosen());
        for (int i = 0; i < 4; i++) Pad(GamepadButton.DPadDown);
        Pad(GamepadButton.A);
        Assert.True(Shown("Settings Screen"));
        double volume = g.Number("volume");
        Pad(GamepadButton.A);
        Assert.NotEqual(volume, g.Number("volume"));
        Pad(GamepadButton.B);
        Assert.True(Shown("Title Screen"));
        Assert.Equal("Title Settings Button", Chosen());

        Pad(GamepadButton.DPadDown); // round to the top
        Pad(GamepadButton.A);
        g.StepUntil(() => g.Text("state") == "playing", 300);
        var at = g.HeroAt;
        Pad(GamepadButton.Start);
        Assert.Equal("paused", g.Text("state"));
        Assert.Equal("Resume Button", Chosen());
        Pad(GamepadButton.A);
        Assert.Equal("playing", g.Text("state"));
        g.Step(10);
        Assert.True((g.HeroAt - at).Length() < 0.05f, "Going on with A must not dash as well.");

        for (int i = 0; i < 6; i++) g.SpawnCopy("Orb", g.HeroAt + new Vector2(1.5f, i * 0.2f));
        g.StepUntil(() => g.Text("state") == "choice", 200);
        g.Step(3);
        Assert.Equal("Card 1", Chosen());
        Pad(GamepadButton.DPadRight);
        Assert.Equal("Card 2", Chosen());
        Pad(GamepadButton.A);
        g.StepUntil(() => g.Text("state") == "playing", 60);
    }

    [Fact]
    public void Dash_Nova_AndFists()
    {
        using var game = new BlocksGame().Play();
        var from = game.HeroAt;
        game.AimAt(from + new Vector2(5, 0));
        game.Step(2);
        game.Tap(Key.Space);
        game.Step(12);
        Assert.InRange(Vector2.Distance(from, game.HeroAt), 2.4f, 4.5f);
        Assert.True(game.Number("dashWait") > 1);

        var enemy = game.Spawn("Brute", game.HeroAt + new Vector2(3, 0));
        game.Step(5);
        game.Tap(Key.E);
        game.Step(40);
        Assert.True(game.NumberOf("Crimson Burst", "dealt") > 30);

        game.Tap(Key.D1);
        game.Fire(true);
        game.StepUntil(() => game.NumberOf("Fists", "dealt") > 0, 400, () => game.AimAt(BlocksGame.At(enemy)));
        Assert.Empty(game.Tagged("Shot"));
    }
}
