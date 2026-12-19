using CrimsonCircle;
using Xunit.Abstractions;

namespace CrimsonCircleTests;

/// <summary>A bot plays whole runs. Prints how they went, for balancing, and checks that nothing breaks.</summary>
public class BalanceTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1, "Blood Bolt", 12)] // a whole run
    [InlineData(2, "Fireball", 3)]
    [InlineData(3, "Arcane Missile", 3)]
    [InlineData(4, "Lightning Bolt", 3)]
    [InlineData(5, "Shadow Orb", 3)]
    public void ABotPlaysARun(int seed, string weapon, int minutes)
    {
        using var g = new TestGame();
        g.Play(seed, weapon, waves: true);
        var bot = new Bot(g);
        var log = new List<string>();
        int minute = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 60 * 60 * minutes && g.W.Run.State is RunState.Playing or RunState.LevelUp; i++)
        {
            g.Step(1, bot.Think);
            if ((int)(g.W.Run.Time / 30) > minute) { minute++; log.Add($"{g.W.Run.Time:0}s L{g.W.Run.Level} hp{g.W.Hero.Health:0} n{g.W.Swarm.Count} k{g.W.Swarm.Killed}"); }
        }
        var r = g.W.Run;
        output.WriteLine($"{weapon}: {r.State} {r.Time:0}s level {r.Level} killed {g.W.Swarm.Killed} bosses {r.Stats.Bosses} evo {r.Stats.Evolutions} real {watch.Elapsed.TotalSeconds:0}s");
        output.WriteLine(string.Join(" | ", log));
        output.WriteLine(string.Join(", ", g.W.Arsenal.Weapons.Select(w => $"{w.Kind.Name} {w.Level}: {w.Dealt:0}")) + " || " + string.Join(", ", g.W.Arsenal.Passives.Select(w => $"{w.Kind.Name} {w.Level}")));
        Assert.True(r.Time > 45, "Even a simple bot should survive the beginning.");
        Assert.True(r.Level > 2);
        if (minutes > 5) Assert.True(r.State == RunState.Dead || r.Stats.Bosses >= 1);
        Assert.True(float.IsFinite(g.W.Hero.Position.X) && g.W.Map.Data.At(g.W.Hero.Position) != Ground.Wall);
    }
}
