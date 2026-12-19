using CrimsonCircle;

namespace CrimsonCircleTests;

/// <summary>A simple player: walks away from danger and towards experience, aims at the nearest enemy and takes the first upgrade.</summary>
public sealed class Bot(TestGame g)
{
    private static readonly Key[] Keys = [Key.W, Key.A, Key.S, Key.D];
    private Vector2 _way;
    private int _frame;
    private readonly int[] _near = new int[64];

    public void Think()
    {
        var (w, state) = (g.W, g.State);
        if (w.Run.State == RunState.LevelUp)
        {
            foreach (var k in Keys) state.SetKey(k, false);
            bool tap = _frame++ % 2 == 0;
            // Prefers better weapons it already has, like most players.
            var choices = w.Run.Choices;
            int best = Enumerable.Range(0, choices.Count).OrderByDescending(i => choices[i].Rarity == Rarity.Legendary ? 9 : w.Arsenal.Weapons.Any(s => s.Kind.Name == choices[i].Title) ? 3 : w.Arsenal.Weapons.Count < 4 && choices[i].LevelText == "New weapon" ? 2 : 1).First();
            state.SetKey(Key.D1 + best, tap);
            return;
        }
        for (int i = 0; i < 5; i++) state.SetKey(Key.D1 + i, false);
        var at = w.Hero.Position;
        if (_frame++ % 6 == 0)
        {
            int n = w.Swarm.Find(at, 5.5f, _near);
            float best = float.MinValue;
            Vector2 goal = default;
            foreach (var p in w.Pickups.All)
                if ((p.Kind != PickupKind.GuardedChest && p.Kind != PickupKind.Shrine) && Vector2.Distance(p.Position, at) < 14) goal += Vector2.Normalize(p.Position - at + new Vector2(0.001f)) / (1 + Vector2.Distance(p.Position, at));
            goal = goal.Length() > 0.01f ? Vector2.Normalize(goal) : default;
            var old = _way;
            for (int d = 0; d < 9; d++)
            {
                var way = d == 8 ? Vector2.Zero : new Vector2(MathF.Round(MathF.Cos(d * MathF.PI / 4)), MathF.Round(MathF.Sin(d * MathF.PI / 4)));
                var to = at + (way == default ? default : Vector2.Normalize(way)) * 1.8f;
                float score = Vector2.Dot(way, goal) * 1.2f + Vector2.Dot(way, old) * 0.3f;
                if (way != default && !w.Map.Data.IsClear(at, to, 0.4f)) score -= 20;
                if (w.Map.Data.At(to) == Ground.Hazard) score -= 8;
                for (int i = 0; i < n; i++) { float far = Vector2.Distance(w.Swarm[_near[i]].Position, to) - w.Swarm[_near[i]].Radius; score -= 4 / MathF.Max(0.15f, far); }
                foreach (var s in w.Shots.All) if (s.Hostile && Vector2.Distance(s.Position + s.Velocity * 0.25f, to) < 1.2f) score -= 4;
                if (score > best) (best, _way) = (score, way);
            }
        }
        state.SetKey(Key.W, _way.Y > 0.5f); state.SetKey(Key.S, _way.Y < -0.5f);
        state.SetKey(Key.D, _way.X > 0.5f); state.SetKey(Key.A, _way.X < -0.5f);
        int target = w.Swarm.Nearest(at, 14);
        g.Fire(target >= 0);
        if (target >= 0) g.AimAt(w.Swarm[target].Position);
        int close = w.Swarm.Find(at, 2.2f, _near);
        state.SetKey(Key.E, close >= 6 && _frame % 2 == 0);
        state.SetKey(Key.Space, close >= 4 && _frame % 2 == 0);
    }
}
