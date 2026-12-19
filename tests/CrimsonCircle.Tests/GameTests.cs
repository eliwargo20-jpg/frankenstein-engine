using CrimsonCircle;
using Tessera.Runtime.GameLoop;
using Tessera.Validation;

namespace CrimsonCircleTests;

/// <summary>Everything around the 20 acceptance tests: menus, abilities, enemies, bosses, evolutions, saved files and blocks.</summary>
public class GameTests
{
    [Fact]
    public void TheProjectIsValid_AndItsScriptsCompileTheWayTheGameDoesIt()
    {
        var compiled = ScriptCompiler.Compile(TestGame.ProjectPath);
        Assert.True(compiled.Success, string.Join("\n", compiled.Issues));
        Assert.Empty(compiled.Issues);
        using var g = new TestGame();
        var issues = ProjectValidator.Validate(TestGame.ProjectPath).Issues.Where(i => !(i.Code == IssueCodes.MissingFolder && i.Message.Contains("Builds"))).ToList();
        Assert.True(issues.Count == 0, string.Join("\n", issues));
    }

    [Fact]
    public void AllNamesInTheSceneExist()
    {
        using var g = new TestGame();
        var a = g.W.Arsenal;
        Assert.Equal(28, a.AllWeapons.Count);
        Assert.All(a.Evolutions, e => { Assert.NotNull(a.Weapon(e.Weapon)); Assert.NotNull(a.Upgrade(e.Upgrade)); Assert.True(a.Weapon(e.Result)!.Evolved); });
        Assert.Equal(a.AllWeapons.Count(w => w.Evolved), a.Evolutions.Count);
        Assert.All(g.W.Swarm.Kinds.Where(k => k.Summons.Length > 0), k => Assert.NotNull(g.W.Swarm.Kind(k.Summons)));
        var effects = g.Scene.Objects.Where(o => o.GetComponent<Tessera.Particles.ParticleSystem2D>() is not null).Select(o => o.Name).ToHashSet();
        foreach (var name in a.AllWeapons.SelectMany(w => new[] { w.Trail, w.ImpactEffect }).Concat(g.W.Swarm.Kinds.SelectMany(k => new[] { k.HitEffect, k.DeathEffect })).Where(n => n.Length > 0))
            Assert.Contains(name, effects);
    }

    [Fact]
    public void TheMenusWorkWithTheMouse()
    {
        using var g = new TestGame();
        Assert.Equal(RunState.Title, g.W.Run.State);
        g.Click("Settings");
        float volume = g.W.Run.Progress.Volume;
        g.Click("Sound");
        Assert.NotEqual(volume, g.W.Run.Progress.Volume);
        g.Click("Back");
        g.Click("New run");
        Assert.Equal(RunState.Playing, g.W.Run.State);
        g.Tap(Key.Escape); Assert.Equal(RunState.Paused, g.W.Run.State);
        g.Click("Keep playing"); Assert.Equal(RunState.Playing, g.W.Run.State);
        g.Tap(Key.Tab); Assert.Equal(RunState.Inventory, g.W.Run.State);
        g.Tap(Key.Tab); Assert.Equal(RunState.Playing, g.W.Run.State);
        g.Tap(Key.Escape); g.Click("End this run"); Assert.Equal(RunState.Dead, g.W.Run.State);
        g.Click("Title screen"); Assert.Equal(RunState.Title, g.W.Run.State);
    }

    [Fact]
    public void DashNovaAndFists()
    {
        using var g = new TestGame().Play();
        var h = g.W.Hero;
        var from = h.Position;
        g.State.SetKey(Key.D, true); g.Step(2);
        g.Tap(Key.Space);
        Assert.True(h.IsDashing);
        Assert.Equal(0, h.Hurt(50, Vector2.UnitX)); // nothing hurts during a dash
        g.Step(12);
        Assert.True(h.Position.X - from.X > 2.5f, $"{h.Position.X - from.X}");
        Assert.True(h.DashWait > 0);
        g.State.SetKey(Key.D, false); g.Step(20);

        int near = g.Spawn("Crawler", g.Open(1.5f));
        g.Tap(Key.E); g.Step(20);
        Assert.Equal(1, g.W.Swarm.Killed);

        var at = g.Open(1.05f);
        int brute = g.Spawn("Brute", at);
        float health = g.W.Swarm[brute].Health;
        g.Tap(Key.D1);
        int shots = g.W.Arsenal.ShotsFired;
        g.AimAt(at); g.Fire(true); g.Step(20); g.Fire(false);
        Assert.True(g.W.Swarm[brute].Health < health);
        Assert.Equal(shots, g.W.Arsenal.ShotsFired);
        g.Tap(Key.D2); Assert.False(h.HandsOnly);
    }

    [Fact]
    public void WallsStopThePlayer_EvenDashing()
    {
        using var g = new TestGame();
        foreach (var biome in Enum.GetValues<Biome>())
        {
            g.Play(31 + (int)biome, biome: biome);
            var dice = new Dice(9);
            Key[] keys = [Key.W, Key.A, Key.S, Key.D];
            for (int i = 0; i < 900; i++)
            {
                if (i % 20 == 0) foreach (var k in keys) g.State.SetKey(k, dice.Chance(0.4f));
                g.State.SetKey(Key.Space, i % 70 == 0);
                g.Step();
                g.W.Hero.Health = g.W.Hero.MaxHealth;
                Assert.NotEqual(Ground.Wall, g.W.Map.Data.At(g.W.Hero.Position));
            }
        }
    }

    [Theory]
    [InlineData("Crawler")] [InlineData("Swarmling")] [InlineData("Brute")] [InlineData("Spitter")] [InlineData("Blinker")] [InlineData("Bomber")]
    [InlineData("Shieldbearer")] [InlineData("Blood Leech")] [InlineData("Wraith")] [InlineData("Broodmother")] [InlineData("Plaguebearer")]
    public void EveryEnemyIsDangerous(string kind)
    {
        using var g = new TestGame().Play();
        g.Spawn(kind, g.Open(4));
        float worst = g.W.Hero.MaxHealth;
        int most = 0;
        g.Step(60 * 14, () => { worst = MathF.Min(worst, g.W.Hero.Health); most = Math.Max(most, g.W.Swarm.Count); });
        Assert.True(worst < g.W.Hero.MaxHealth, $"{kind} never hurt a player who stands still.");
        if (kind == "Broodmother") Assert.True(most > 2);
    }

    [Fact]
    public void AShieldHoldsFromTheFront_AndGuardsOthers()
    {
        using var g = new TestGame().Play();
        int i = g.Spawn("Shieldbearer", g.Open(3));
        g.Step(5);
        ref var e = ref g.W.Swarm[i];
        float h = e.Health;
        g.W.Swarm.Damage(i, new Hit(20, DamageType.Physical, -e.Facing));
        float front = h - e.Health;
        h = e.Health;
        g.W.Swarm.Damage(i, new Hit(20, DamageType.Physical, e.Facing));
        Assert.True(h - e.Health > front * 4);
    }

    [Fact]
    public void DamageTypesLeaveTheirMark()
    {
        using var g = new TestGame().Play();
        var at = g.Open(6);
        int i = g.Spawn("Brute", at);
        var s = g.W.Swarm;
        void Hit(DamageType t) => s.Damage(i, new Hit(10, t, Vector2.UnitX));
        Hit(DamageType.Fire); Assert.True(s[i].Burn > 0);
        Hit(DamageType.Ice); Assert.True(s[i].Slow > 0);
        Hit(DamageType.Poison); Assert.True(s[i].Poison > 0);
        Hit(DamageType.Shadow); Assert.True(s[i].Weak > 0);
        float health = s[i].Health;
        g.Step(60);
        Assert.True(s[i].Health < health, "Burning and poison do nothing.");
        g.W.Hero.Health = 10; Hit(DamageType.Blood); Assert.True(g.W.Hero.Health > 10);
        health = s[i].Health; Hit(DamageType.Physical); Assert.Equal(12.5f, health - s[i].Health, 0.1f); // weakened: 25 % more
    }

    [Theory]
    [InlineData("The Crimson Sovereign")]
    [InlineData("Hollow Star")]
    public void BossesHavePhases_AndLeaveAReward(string name)
    {
        using var g = new TestGame().Play();
        int i = g.W.Waves.SendBoss(g.W.Swarm.Kind(name)!);
        Assert.True(i >= 0);
        var phases = new HashSet<int>();
        int id = g.W.Swarm[i].Id, hostile = 0;
        for (int s = 0; s < 60 * 40 && g.W.Swarm.IndexOf(id) is >= 0 and var b; s++)
        {
            g.W.Hero.Health = g.W.Hero.MaxHealth;
            phases.Add(g.W.Swarm[b].Phase);
            if (s % 10 == 0) g.W.Swarm.Damage(b, new Hit(g.W.Swarm[b].MaxHealth / 190, DamageType.Physical, default, Quiet: true));
            hostile = Math.Max(hostile, g.W.Shots.All.ToArray().Count(x => x.Hostile));
            g.Step();
        }
        Assert.Equal(-1, g.W.Swarm.IndexOf(id));
        Assert.True(phases.Count >= 3, $"{phases.Count} phases");
        Assert.True(hostile > 5);
        Assert.Equal(1, g.W.Run.Stats.Bosses);
        Assert.True(g.W.Run.Stats.Chests == 1 || g.W.Pickups.All.ToArray().Any(p => p.Kind == PickupKind.Chest));
    }

    [Fact]
    public void EveryEvolutionIsOffered_AndReplacesTheWeapon()
    {
        using var g = new TestGame();
        var a = g.W.Arsenal;
        foreach (var e in a.Evolutions)
        {
            g.Play(weapon: e.Weapon);
            for (int i = 1; i < e.WeaponLevel; i++) a.Add(a.Weapon(e.Weapon)!);
            Assert.DoesNotContain(g.W.Run.MakeChoices(3), c => c.Title == e.Result);
            for (int i = 0; i < e.UpgradeLevel; i++) a.Add(a.Upgrade(e.Upgrade)!);
            var before = a.PowerOf(a.Weapons[0]);
            var choice = g.W.Run.MakeChoices(3)[0];
            Assert.Equal(e.Result, choice.Title);
            choice.Take();
            Assert.Equal(e.Result, Assert.Single(a.Weapons).Kind.Name);
            var after = a.PowerOf(a.Weapons[0]);
            Assert.True(after.Blow.Damage * after.Count / after.Cooldown > before.Blow.Damage * before.Count / before.Cooldown, e.Result);
        }
    }

    [Fact]
    public void ShardsBuyPermanentUpgrades_ThatStay()
    {
        string folder = Path.Combine(Path.GetTempPath(), "crimson-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var g = new TestGame(folder))
            {
                var perk = g.W.Arsenal.Perks.First(p => p.Name == "Thick Blood");
                Assert.False(g.W.Run.Buy(perk));
                g.Play();
                for (int i = 0; i < 12 * 40; i++) g.W.Swarm.SetKilled(12 * 40);
                g.W.Run.GiveUp();
                Assert.Equal(40, g.W.Run.Progress.Shards);
                Assert.True(g.W.Run.Buy(perk));
                Assert.Equal(10, g.W.Run.Progress.Shards);
            }
            using (var g = new TestGame(folder))
            {
                g.Play();
                Assert.Equal(110, g.W.Hero.MaxHealth);
                Assert.Equal(10, g.W.Run.Progress.Shards);
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ABrokenSavedRunIsExplained_AndKept()
    {
        string folder = Path.Combine(Path.GetTempPath(), "crimson-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "run.json"), "{ broken");
            File.WriteAllText(Path.Combine(folder, "progress.json"), "not json");
            using var g = new TestGame(folder);
            g.Click("Continue run");
            Assert.Equal(RunState.Title, g.W.Run.State);
            Assert.NotEmpty(g.W.Run.Notice);
            var kept = Directory.GetFiles(folder).Select(File.ReadAllText).ToList();
            Assert.Contains("{ broken", kept);
            Assert.Contains("not json", kept);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void TheBlocksOfTheGameRun()
    {
        using var g = new TestGame().Play();
        g.W.Hero.Health = 20;
        while (g.W.Run.Level < 10)
        {
            g.W.Run.GainExperience(g.W.Run.ExperienceNeeded - g.W.Run.Experience);
            g.Step(2);
            if (g.W.Run.State == RunState.LevelUp) g.Tap(Key.D1);
        }
        g.Step(30); // the gift for level 10
        Assert.True(g.W.Hero.Health >= 70, $"{g.W.Hero.Health}");
    }

    [Fact]
    public void DyingEndsTheRun_AndShowsTheSummary()
    {
        using var g = new TestGame().Play();
        g.W.Hero.Health = 1;
        g.Spawn("Crawler", g.Open(1.2f));
        g.Step(120);
        Assert.Equal(RunState.Dead, g.W.Run.State);
        Assert.Equal(1, g.W.Run.Progress.Runs);
        g.Click("Play again");
        Assert.Equal(RunState.Playing, g.W.Run.State);
        Assert.Equal(g.W.Hero.MaxHealth, g.W.Hero.Health);
    }
}
