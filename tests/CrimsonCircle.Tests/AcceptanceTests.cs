using CrimsonCircle;

namespace CrimsonCircleTests;

/// <summary>The 20 acceptance tests of the game, in their order. Each one plays the real project through keys and mouse.</summary>
public class AcceptanceTests
{
    // ------------------------------------------------------------------------------------------------ 1-5 moving and aiming

    [Theory]
    [InlineData(Key.W, 0, 1)]
    [InlineData(Key.A, -1, 0)]
    [InlineData(Key.S, 0, -1)]
    [InlineData(Key.D, 1, 0)]
    public void T01_WasdMovesThePlayer(Key key, int x, int y)
    {
        using var g = new TestGame().Play();
        var from = g.W.Hero.Position;
        g.State.SetKey(key, true);
        g.Step(30);
        var moved = g.W.Hero.Position - from;
        Assert.True(Vector2.Dot(moved, new Vector2(x, y)) > 1, $"{moved}");
        Assert.True(MathF.Abs(moved.X * y) + MathF.Abs(moved.Y * x) < 0.01f);
        g.State.SetKey(key, false);
        g.Step(30);
        Assert.True(g.W.Hero.Velocity.Length() < 0.01f); // it also stops
    }

    [Fact]
    public void T02_DiagonalMovementIsNotFaster()
    {
        using var g = new TestGame().Play();
        g.State.SetKey(Key.D, true); g.Step(40);
        float straight = g.W.Hero.Velocity.Length();
        g.State.SetKey(Key.W, true); g.Step(40);
        Assert.Equal(straight, g.W.Hero.Velocity.Length(), 0.02f);
        Assert.True(g.W.Hero.Velocity.Y > 1);
    }

    [Fact]
    public void T03_T04_ThePlayerAndTheHandsTurnToTheMouse()
    {
        using var g = new TestGame().Play();
        foreach (var way in new[] { new Vector2(1, 0), Vector2.Normalize(new Vector2(1, 1)), new Vector2(0, 1), new Vector2(-1, 0), Vector2.Normalize(new Vector2(-1, -2)) })
        {
            g.AimAt(g.W.Hero.Position + way * 4);
            g.Step();
            Assert.True(Vector2.Dot(g.W.Hero.AimDirection, way) > 0.999f, $"{way} {g.W.Hero.AimDirection}");
            foreach (var fists in new[] { false, true })
            {
                g.Tap(fists ? Key.D1 : Key.D2);
                // What is drawn: the body first, then the two hands, all of them circles of the skin color.
                g.Queue.Clear();
                g.W.Hero.CollectSprites(g.Scene, g.W.Hero.GameObject!, g.Queue);
                var skin = g.Queue.Sprites.Where(s => s.Color == g.W.Hero.Color).Select(s => (s.C0 + s.C1 + s.C2 + s.C3) / 4 - g.W.Hero.Position).ToList();
                Assert.Equal(3, skin.Count);
                Assert.True(skin[0].Length() < 0.01f);
                Assert.All(skin.Skip(1), h => Assert.True(Vector2.Dot(Vector2.Normalize(h), way) > 0.6f, $"hand {h} aim {way} fists {fists}"));
            }
        }
    }

    [Fact]
    public void T05_MovingAndAimingAreIndependent()
    {
        using var g = new TestGame().Play();
        g.State.SetKey(Key.D, true);
        for (int i = 0; i < 40; i++) { g.AimAt(g.W.Hero.Position + new Vector2(-5, 0)); g.Step(); }
        Assert.True(g.W.Hero.Velocity.X > 3);
        Assert.True(g.W.Hero.AimDirection.X < -0.99f);
    }

    // ------------------------------------------------------------------------------------------------ 6-7 firing

    [Fact]
    public void T06_HoldingTheMouseButtonFiresAgainAndAgain()
    {
        using var g = new TestGame().Play();
        g.Step(30);
        Assert.Equal(0, g.W.Arsenal.ShotsFired);
        g.Fire(true); g.Step(120);
        int shots = g.W.Arsenal.ShotsFired;
        Assert.InRange(shots, 9, 14); // two seconds at 0.17 s
        g.Fire(false); g.Step(60);
        Assert.Equal(shots, g.W.Arsenal.ShotsFired);
    }

    [Fact]
    public void T07_ProjectilesFlyToTheMouse_AlsoWhileTheCameraMoves()
    {
        using var g = new TestGame().Play();
        g.W.Arsenal.Weapon("Blood Bolt")!.Scatter = 0;
        g.State.SetKey(Key.D, true);
        g.Step(25); // the camera is behind the player now
        var target = g.Open(5);
        g.AimAt(target);
        g.Fire(true); g.Step(); g.Fire(false);
        float nearest = 99;
        g.Step(40, () => { foreach (var s in g.W.Shots.All) nearest = MathF.Min(nearest, DistanceToSegment(target, s.Previous, s.Position)); });
        Assert.True(nearest < 0.25f, $"missed by {nearest}");
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a;
        float t = d.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + d * t);
    }

    // ------------------------------------------------------------------------------------------------ 8-11 enemies and effects

    [Fact]
    public void T08_EnemiesChase_AlsoAroundWalls()
    {
        using var g = new TestGame().Play();
        var d = g.W.Map.Data;
        g.W.Map.Data.FindWaysTo(g.W.Hero.Position);
        // A floor cell that cannot see the player, 10 to 16 steps away.
        var hidden = Enumerable.Range(0, d.Width * d.Height).Select(i => (X: i % d.Width, Y: i / d.Width))
            .First(c => d[c.X, c.Y] == Ground.Floor && d.StepsFrom(c.X, c.Y) is > 10 and < 16 && !d.IsClear(new Vector2(c.X + 0.5f, c.Y + 0.5f), g.W.Hero.Position, 0.4f));
        int i = g.Spawn("Crawler", new Vector2(hidden.X + 0.5f, hidden.Y + 0.5f));
        g.Step(60 * 9);
        Assert.True(Vector2.Distance(g.W.Swarm[i].Position, g.W.Hero.Position) < 1.2f, "It did not arrive.");
        Assert.True(g.W.Hero.Health < g.W.Hero.MaxHealth, "It did no harm.");
    }

    [Fact]
    public void T09_T10_EnemiesBleedAndDie()
    {
        using var g = new TestGame().Play();
        var at = g.Open(4);
        int i = g.Spawn("Brute", at);
        float full = g.W.Swarm[i].Health;
        g.AimAt(at); g.Fire(true);
        g.Step(25);
        Assert.True(g.W.Swarm[i].Health < full);
        Assert.True(g.W.Fx.Played.GetValueOrDefault("Blood Drops") > 0 && g.W.Fx.Alive > 0, "No blood on impact.");
        int splats = g.W.Fx.Played.GetValueOrDefault("Blood Burst");
        g.Step(60 * 6, () => { if (g.W.Swarm.Count > 0) g.AimAt(g.W.Swarm[0].Position); });
        Assert.Equal(1, g.W.Swarm.Killed);
        Assert.Equal(0, g.W.Swarm.Count);
        Assert.True(g.W.Fx.Played.GetValueOrDefault("Blood Burst") > splats, "No blood on death.");
        g.Queue.Clear();
        g.W.Decals.CollectSprites(g.Scene, g.W.Decals.GameObject!, g.Queue);
        Assert.True(g.Queue.Sprites.Count > 0, "No stain on the ground.");
    }

    public static IEnumerable<object[]> WeaponNames()
    {
        using var g = new TestGame();
        return g.W.Arsenal.AllWeapons.Select(w => new object[] { w.Name }).ToList();
    }

    [Theory]
    [MemberData(nameof(WeaponNames))]
    public void T11_EveryWeaponHits_AndDrawsSomething(string weapon)
    {
        using var g = new TestGame().Play(weapon: weapon);
        var slot = Assert.Single(g.W.Arsenal.Weapons);
        var at = g.Open(2.4f);
        float sprites = 0;
        g.Fire(true);
        g.AimAt(at);
        int frame = 0;
        g.Step(60 * 8, () =>
        {
            if (frame++ == 20) for (int i = 0; i < 4; i++) g.Spawn("Brute", at); // the first shots fly freely and can be seen
            g.W.Hero.Health = g.W.Hero.MaxHealth;
            if (g.W.Swarm.Count > 0) g.AimAt(g.W.Swarm[0].Position);
            g.Queue.Clear();
            foreach (ISpriteSourceOwner s in new ISpriteSourceOwner[] { new(g.W.Arsenal, g.W.Arsenal), new(g.W.Shots, g.W.Shots), new(g.W.Zones, g.W.Zones) }) s.Source.CollectSprites(g.Scene, s.Component.GameObject!, g.Queue);
            sprites = MathF.Max(sprites, g.Queue.Sprites.Count);
        });
        Assert.True(slot.Dealt > 30, $"{weapon} did {slot.Dealt} damage in 8 seconds.");
        Assert.True(sprites > 0, $"{weapon} is invisible.");
        Assert.All(g.W.Fx.Missing, name => Assert.Fail($"Effect '{name}' does not exist."));
    }

    private sealed record ISpriteSourceOwner(Tessera.Rendering2D.ISpriteSource2D Source, Component Component);

    // ------------------------------------------------------------------------------------------------ 12-14 maps

    [Fact]
    public void T12_TheSameSeedGivesTheSameMap()
    {
        var (a, b, c) = (MapGenerator.Create(1234), MapGenerator.Create(1234), MapGenerator.Create(1235));
        Assert.Equal(a.Cells, b.Cells);
        Assert.Equal(a.Places, b.Places);
        Assert.Equal(a.Biome, b.Biome);
        Assert.NotEqual(a.Cells, c.Cells);
        Assert.Equal(a.Cells, MapGenerator.Create(1234, biome: a.Biome).Cells); // a saved run knows its biome
        Assert.Equal(4, Enumerable.Range(1, 60).Select(s => MapGenerator.Create(s).Biome).Distinct().Count());
    }

    [Fact]
    public void T13_EverythingOnAMapCanBeReached()
    {
        for (int seed = 1; seed <= 200; seed++)
        {
            var m = MapGenerator.Create(seed, biome: (Biome)(seed % 4));
            var reached = MapGenerator.Reached(m);
            for (int i = 0; i < m.Cells.Length; i++) Assert.True(m.Cells[i] == Ground.Wall || reached[i], $"Seed {seed}: cell {i % m.Width},{i / m.Width} is closed off.");
            foreach (var p in m.Places.Where(p => p.Kind != PlaceKind.Hazard))
            {
                Assert.True(m.At(p.Position) == Ground.Floor, $"Seed {seed}: {p}");
                Assert.True(reached[(int)p.Position.Y * m.Width + (int)p.Position.X], $"Seed {seed}: {p}");
            }
            foreach (var kind in new[] { PlaceKind.Treasure, PlaceKind.Encounter, PlaceKind.Shrine }) Assert.Contains(m.Places, p => p.Kind == kind);
            for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) Assert.Equal(Ground.Floor, m[(int)m.Start.X + x, (int)m.Start.Y + y]);
            Assert.True(m.Cells.Count(c => c != Ground.Wall) > m.Cells.Length / 2, $"Seed {seed} is mostly walls.");
        }
    }

    [Fact]
    public void T14_EnemiesAppearOutsideTheView_OnTheGround()
    {
        using var g = new TestGame().Play();
        int found = 0;
        foreach (int seed in new[] { 1, 2, 3, 4 })
        {
            g.Play(seed);
            g.Step(5);
            for (int i = 0; i < 60; i++)
            {
                if (g.W.Waves.FindSpawn() is not { } p) continue;
                found++;
                Assert.Equal(Ground.Floor, g.W.Map.Data.At(p));
                Assert.False(g.W.Camera.Sees(p), $"{p} is on the screen");
                Assert.True(Vector2.Distance(p, g.W.Hero.Position) > 6);
            }
        }
        Assert.True(found > 180, $"Only {found} of 240 tries gave a place.");
    }

    // ------------------------------------------------------------------------------------------------ 15-18 growing

    [Fact]
    public void T15_T16_OrbsAreCollected_AndALevelGivesThreeRandomUpgrades()
    {
        using var g = new TestGame().Play();
        g.W.Pickups.DropExperience(g.W.Hero.Position + new Vector2(1.2f, 0), 2, 1);
        g.Step(60);
        Assert.Equal(2, g.W.Run.Experience, 0.01f);
        Assert.Equal(0, g.W.Pickups.All.ToArray().Count(p => p.Kind == PickupKind.Experience));

        var seen = new HashSet<string>();
        for (int round = 0; round < 6; round++)
        {
            g.W.Run.GainExperience(g.W.Run.ExperienceNeeded - g.W.Run.Experience);
            int level = g.W.Run.Level;
            g.Step(2);
            Assert.Equal(RunState.LevelUp, g.W.Run.State);
            Assert.Equal(3, g.W.Run.Choices.Count);
            Assert.Equal(3, g.W.Run.Choices.Select(c => c.Title).Distinct().Count());
            foreach (var c in g.W.Run.Choices) { seen.Add(c.Title); Assert.NotEmpty(c.Description); Assert.NotEmpty(c.LevelText); }
            float time = g.W.Run.Time;
            g.Step(30);
            Assert.Equal(time, g.W.Run.Time); // the game waits
            g.Tap(Key.D2);
            Assert.Equal(RunState.Playing, g.W.Run.State);
            Assert.Equal(level, g.W.Run.Level);
        }
        Assert.True(seen.Count >= 8, $"Only {seen.Count} different choices in 6 rounds.");
        Assert.True(g.W.Arsenal.Weapons.Count + g.W.Arsenal.Passives.Count > 1);
    }

    [Fact]
    public void T17_UpgradesChangeTheFight()
    {
        using var g = new TestGame().Play();
        var a = g.W.Arsenal;
        var slot = a.Weapons[0];
        var before = a.PowerOf(slot);
        void Take(string name) => a.Add(a.Upgrade(name) ?? throw new ArgumentException(name));
        Take("Power"); Assert.Equal(before.Blow.Damage * 1.12f, a.PowerOf(slot).Blow.Damage, 0.01f);
        Take("Attack Speed"); Assert.True(a.PowerOf(slot).Cooldown < before.Cooldown);
        Take("Projectile Count"); Assert.Equal(before.Count + 1, a.PowerOf(slot).Count);
        Take("Projectile Speed"); Assert.True(a.PowerOf(slot).Speed > before.Speed);
        Take("Reach"); Assert.True(a.PowerOf(slot).Area > before.Area);
        Take("Sharp Eye"); Assert.True(a.PowerOf(slot).Blow.CritChance > before.Blow.CritChance);
        Take("Cruelty"); Assert.True(a.PowerOf(slot).Blow.CritPower > before.Blow.CritPower);
        Take("Heavy Hands"); Assert.True(a.PowerOf(slot).Blow.Knockback > before.Blow.Knockback);
        var h = g.W.Hero;
        float health = h.MaxHealth, range = h.PickupRange;
        Take("Big Heart"); Assert.Equal(health + 20, h.MaxHealth);
        Take("Magnetism"); Assert.True(h.PickupRange > range);

        // In play: shots per second and walking speed really change, and armor really protects.
        g.Fire(true); g.Step(120);
        Assert.True(a.ShotsFired > 14 * 1.5f, $"{a.ShotsFired}");
        g.Fire(false);
        g.State.SetKey(Key.D, true); g.Step(30); float slow = h.Velocity.Length();
        Take("Quick Feet"); g.Step(30); Assert.True(h.Velocity.Length() > slow * 1.05f);
        g.State.SetKey(Key.D, false);
        float plain = h.Hurt(20, Vector2.UnitX);
        g.Step(90);
        Take("Armor");
        Assert.True(h.Hurt(20, Vector2.UnitX) < plain);
        h.Health = 50; Take("Regeneration"); g.Step(60 * 4); Assert.True(h.Health > 51);
    }

    [Fact]
    public void T18_ItGetsHarder()
    {
        using var g = new TestGame().Play();
        var w = g.W.Waves;
        (float strength, int crowd, int wave) = (w.Strength, w.Crowd, w.Wave);
        int early = Count();
        g.Step(1);
        for (int i = 0; i < 260 && g.W.Run.Time < 240; i++) g.Step(60, () => g.W.Hero.Health = g.W.Hero.MaxHealth);
        Assert.True(w.Strength > strength * 2 && w.Crowd > crowd * 3 && w.Wave > wave + 6);
        Assert.True(Count() > early * 2);

        int Count() // enemies that arrive in 8 seconds
        {
            w.SendEnemies = true;
            int n = 0, last = g.W.Swarm.Count;
            g.Step(480, () => { g.W.Hero.Health = g.W.Hero.MaxHealth; n += Math.Max(0, g.W.Swarm.Count - last); last = g.W.Swarm.Count; });
            w.SendEnemies = false;
            g.W.Swarm.Clear();
            return n;
        }
    }

    // ------------------------------------------------------------------------------------------------ 19-20

    [Fact]
    public void T19_ThreeHundredEnemiesStayPlayable()
    {
        using var g = new TestGame().Play(weapon: "Fireball");
        foreach (var name in new[] { "Blood Nova", "Magic Ring", "Chain Lightning", "Meteor", "Electric Aura" }) g.W.Arsenal.Add(g.W.Arsenal.Weapon(name)!);
        var dice = new Dice(5);
        foreach (var kind in Enumerable.Repeat(new[] { "Crawler", "Swarmling", "Spitter", "Wraith", "Blood Leech" }, 60).SelectMany(x => x))
            if (g.W.Map.FindSpot(ref dice, g.W.Hero.Position, 4, 18) is { } p) g.Spawn(kind, p);
        Assert.True(g.W.Swarm.Count > 250);
        g.Fire(true);
        g.Step(20);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        long memory = GC.GetAllocatedBytesForCurrentThread();
        g.Step(120, () => g.W.Hero.Health = g.W.Hero.MaxHealth);
        double ms = watch.Elapsed.TotalMilliseconds / 120;
        Assert.True(ms < 16, $"One frame takes {ms:0.0} ms."); // unoptimized test build; a 60 FPS frame has 16.7 ms
        long perFrame = (GC.GetAllocatedBytesForCurrentThread() - memory) / 120;
        Assert.True(perFrame < 40_000, $"{perFrame} bytes per frame");
        Assert.Equal(g.W.Swarm.Count, g.W.Swarm.All.ToArray().Select(e => e.Id).Distinct().Count());
        foreach (var e in g.W.Swarm.All) Assert.True(g.W.Map.Data.At(e.Position) != Ground.Wall || e.Kind.Floating, $"{e.Kind.Name} is inside a wall.");
    }

    [Fact]
    public void T20_ARunIsSavedAndGoesOn()
    {
        string folder = Path.Combine(Path.GetTempPath(), "crimson-" + Guid.NewGuid().ToString("N"));
        try
        {
            RunData saved;
            Ground[] cells;
            using (var g = new TestGame(folder))
            {
                g.Play(77, "Fireball", waves: true);
                var bot = new Bot(g);
                while (g.W.Run.Time < 50) g.Step(1, bot.Think);
                while (g.W.Run.State != RunState.Playing) g.Step(1, bot.Think);
                g.State.ReleaseAll();
                g.Tap(Key.Escape);
                Assert.Equal(RunState.Paused, g.W.Run.State);
                g.Click("Save and leave");
                Assert.Equal(RunState.Title, g.W.Run.State);
                saved = new SaveFiles(folder).LoadRun(out _)!;
                cells = g.W.Map.Data.Cells;
                Assert.True(saved.Weapons.Count > 0 && saved.Level > 1 && saved.Enemies.Count > 0);
            }
            using (var g = new TestGame(folder)) // the game was closed in between
            {
                g.Click("Continue run");
                var r = g.W.Run;
                Assert.Equal(RunState.Paused, r.State);
                Assert.Equal((77, saved.Time, saved.Level, saved.Experience), (r.Seed, r.Time, r.Level, r.Experience));
                Assert.Equal(cells, g.W.Map.Data.Cells);
                Assert.Equal(new Vector2(saved.X, saved.Y), g.W.Hero.Position);
                Assert.Equal(saved.Health, g.W.Hero.Health, 0.01f);
                Assert.Equal(saved.Weapons.Select(w => (w.Name, w.Level)), g.W.Arsenal.Weapons.Select(w => (w.Kind.Name, w.Level)));
                Assert.Equal(saved.Upgrades.Select(w => (w.Name, w.Level)), g.W.Arsenal.Passives.Select(w => (w.Kind.Name, w.Level)));
                Assert.Equal(saved.Enemies.Count, g.W.Swarm.Count);
                Assert.Equal(saved.Killed, g.W.Swarm.Killed);
                Assert.Equal(saved.Items.Count, g.W.Pickups.Count);
                g.Tap(Key.Escape);
                g.Step(60);
                Assert.True(r.Time > saved.Time + 0.9f);
            }
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
