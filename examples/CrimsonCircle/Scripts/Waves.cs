using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>What a saved run needs to know about the waves.</summary>
public sealed class WaveState
{
    public float Credit { get; set; }
    public float NextElite { get; set; }
    public float NextBoss { get; set; }
    public int BossesSent { get; set; }
    public int LastSurge { get; set; }
    public uint Dice { get; set; }
}

/// <summary>Decides when which enemies come. More and stronger ones over time, fewer while the player is nearly dead.</summary>
[ComponentInfo("WaveDirector", Category = "Crimson Circle", Description = "Sends enemies: more and stronger ones over time, elites now and then, and a boss every few minutes.")]
public sealed class WaveDirector : GamePart
{
    [Property("Sends enemies. Off = a quiet map, for trying things out.")] public bool SendEnemies { get; set; } = true;
    [Property("Enemies per second at the start.", Min = 0, Max = 100)] public float StartRate { get; set; } = 1.1f;
    [Property("Extra enemies per second for every minute.", Min = 0, Max = 100)] public float RatePerMinute { get; set; } = 1.1f;
    [Property("Extra health and damage of enemies per minute. 0.2 = 20 %.", Min = 0, Max = 10)] public float StrengthPerMinute { get; set; } = 0.31f;
    [Property("Enemies at the same time at the start.", Min = 1, Max = 1000)] public int StartCrowd { get; set; } = 26;
    [Property("More enemies at the same time for every minute.", Min = 0, Max = 1000)] public int CrowdPerMinute { get; set; } = 42;
    [Property("Seconds of one wave.", Min = 5, Max = 600)] public float WaveSeconds { get; set; } = 30;
    [Property("Every so many waves a ring of enemies closes in.", Min = 1, Max = 100)] public int SurgeEvery { get; set; } = 3;
    [Property("Seconds between elite enemies.", Min = 5, Max = 3600)] public float EliteEvery { get; set; } = 55;
    [Property("Seconds between bosses.", Min = 10, Max = 3600)] public float BossEvery { get; set; } = 180;
    [Property("Bosses to defeat to win the run.", Min = 1, Max = 100)] public int BossesToWin { get; set; } = 3;

    private WaveState _state = new();
    private Dice _dice = new(1);

    public float Minutes => World.Run.Time / 60;
    public int Wave => 1 + (int)(World.Run.Time / WaveSeconds);
    public float Strength => 1 + Minutes * StrengthPerMinute + Minutes * Minutes * StrengthPerMinute * 0.12f;
    public int Crowd => Math.Min(World.Swarm.MaxEnemies, StartCrowd + (int)(Minutes * CrowdPerMinute));
    /// <summary>0.55 when the player is nearly dead, up to 1.25 when all goes well.</summary>
    public float Pressure
    {
        get
        {
            float health = World.Hero.Health / MathF.Max(1, World.Hero.MaxHealth);
            return health < 0.35f ? 0.55f + health : health > 0.9f && World.Swarm.Count < Crowd / 3 ? 1.25f : 1;
        }
    }

    public override void Clear()
    {
        _state = new WaveState { NextElite = EliteEvery, NextBoss = BossEvery, Credit = 4 };
        _dice = new Dice(World.Run.Seed ^ 0x3C3C);
    }

    public WaveState Remember() { _state.Dice = _dice.State; return _state; }
    public void Recall(WaveState state) { _state = state ?? new WaveState(); _dice.State = _state.Dice == 0 ? 1 : _state.Dice; }

    /// <summary>A walkable place just outside the screen, never near the player.</summary>
    public Vector2? FindSpawn()
    {
        var half = World.Camera.HalfView;
        float near = half.Length() + 0.5f;
        for (int i = 0; i < 4; i++)
            if (World.Map.FindSpot(ref _dice, World.Hero.Position, near * 0.62f, near + 5) is { } p && !World.Camera.Sees(p, 0.8f)) return p;
        return null;
    }

    private EnemyDefinition? Choose()
    {
        float minutes = Minutes, total = 0;
        foreach (var k in World.Swarm.Kinds) if (k.SpawnWeight > 0 && k.Boss == BossStyle.None && k.FromMinute <= minutes) total += k.SpawnWeight;
        float left = _dice.Float() * total;
        EnemyDefinition? last = null;
        foreach (var k in World.Swarm.Kinds)
        {
            if (k.SpawnWeight <= 0 || k.Boss != BossStyle.None || k.FromMinute > minutes) continue;
            last = k;
            if ((left -= k.SpawnWeight) < 0) return k;
        }
        return last;
    }

    protected override void Tick(float dt)
    {
        if (!SendEnemies) return;
        var (swarm, time) = (World.Swarm, World.Run.Time);
        bool boss = BossIndex() >= 0;
        _state.Credit = MathF.Min(_state.Credit + (StartRate + RatePerMinute * Minutes) * Pressure * (boss ? 0.45f : 1) * dt, 30);
        for (int guard = 0; _state.Credit >= 1 && swarm.Count < Crowd && guard < 8; guard++)
        {
            if (Choose() is not { } kind || FindSpawn() is not { } at) break;
            _state.Credit -= MathF.Max(1, kind.GroupSize * 0.6f);
            for (int i = 0; i < kind.GroupSize; i++)
                swarm.Spawn(kind, i == 0 ? at : World.Map.Data.PushOut(at + _dice.Direction() * 0.8f, kind.Radius), Strength);
        }
        if (Wave % SurgeEvery == 0 && Wave != _state.LastSurge)
        {
            _state.LastSurge = Wave;
            Surge(10 + Wave);
        }
        if (time >= _state.NextElite)
        {
            _state.NextElite = time + EliteEvery * (boss ? 0.7f : 1);
            if (Choose() is { } kind && FindSpawn() is { } at) swarm.Spawn(kind, at, Strength, true);
        }
        if (time >= _state.NextBoss && !boss)
        {
            var bosses = swarm.Kinds.Where(k => k.Boss != BossStyle.None).ToList();
            _state.NextBoss = time + BossEvery;
            if (bosses.Count > 0) SendBoss(bosses[_state.BossesSent++ % bosses.Count]);
        }
    }

    private void Surge(int count)
    {
        if (World.Swarm.Kinds.Where(k => k.SpawnWeight > 0 && k.Boss == BossStyle.None && k.FromMinute <= Minutes).OrderBy(k => k.Health).FirstOrDefault() is not { } kind) return;
        World.Decals.Say(World.Hero.Position + new Vector2(0, 1.4f), "THEY ARE COMING", Ink.Crimson, true);
        for (int i = 0; i < count; i++) if (FindSpawn() is { } at) World.Swarm.Spawn(kind, at, Strength);
    }

    public int SendBoss(EnemyDefinition kind)
    {
        Vector2? at = null;
        for (int i = 0; i < 10 && at is null; i++) at = World.Map.FindSpot(ref _dice, World.Hero.Position, 9, 14);
        if (at is not { } p) return -1;
        World.Decals.Ring(p, 10, kind.Color, 0.8f);
        World.Fx.Play("Shadow Wisps", p, Vector2.UnitY, 40, 3);
        World.Sounds.Play("boss", 1);
        World.Camera.Shake(0.8f);
        return World.Swarm.Spawn(kind, p, 1 + (Strength - 1) * 0.9f);
    }

    /// <summary>The index of a living boss, or -1.</summary>
    public int BossIndex()
    {
        var all = World.Swarm.All;
        for (int i = 0; i < all.Length; i++) if (all[i].IsBoss && !all[i].Dead) return i;
        return -1;
    }

    /// <summary>Elites that guard a chest. Returns their ids.</summary>
    public List<int> Ambush(Vector2 at)
    {
        var ids = new List<int>();
        for (int i = 0; i < 5; i++)
            if (Choose() is { } kind && World.Map.FindSpot(ref _dice, at, 1.5f, 5) is { } spot && Vector2.Distance(spot, World.Hero.Position) > 4 && World.Swarm.Spawn(kind, spot, Strength, i == 0) is >= 0 and var index)
                ids.Add(World.Swarm[index].Id);
        return ids;
    }
}

public enum PickupKind { Experience, Heart, Chest, Magnet, Shrine, GuardedChest }

public struct Pickup
{
    public PickupKind Kind;
    public Vector2 Position, Velocity;
    public float Value, Age;
    public bool Flying, Gone;
    /// <summary>The place on the map this belongs to, plus one; 0 = dropped by an enemy.</summary>
    public int Place;
}

/// <summary>Experience, hearts, chests and shrines on the ground.</summary>
[ComponentInfo("Pickups", Category = "Crimson Circle", Description = "Everything that can be collected: experience, hearts, magnets, chests and shrines.")]
public sealed class Pickups : GamePart, ISpriteSource2D
{
    [Property("Most experience orbs on the ground. After that, new experience joins orbs that are there.", Min = 10, Max = 5000)] public int MaxItems { get; set; } = 420;
    [Property("Health that a heart gives back.", Min = 0, Max = 10000)] public float HeartHeals { get; set; } = 22;

    private Pickup[] _all = [];
    private Dice _dice = new(1);
    private readonly Dictionary<int, List<int>> _guards = new();

    public int Count { get; private set; }
    public ReadOnlySpan<Pickup> All => _all.AsSpan(0, Count);
    public float Collected { get; private set; }

    public override void Clear()
    {
        if (_all.Length != MaxItems + 64) _all = new Pickup[MaxItems + 64];
        Count = 0;
        Collected = 0;
        _guards.Clear();
        _dice = new Dice(World.Run.Seed ^ 0x99);
        var places = World.Map.Data.Places;
        for (int i = 0; i < places.Count; i++)
        {
            PickupKind? kind = places[i].Kind switch { PlaceKind.Treasure => PickupKind.Chest, PlaceKind.Encounter => PickupKind.GuardedChest, PlaceKind.Shrine => PickupKind.Shrine, _ => null };
            if (kind is { } k) Add(new Pickup { Kind = k, Position = places[i].Position, Place = i + 1 });
        }
    }

    public void Restore(List<RunData.Item> items)
    {
        Count = 0;
        _guards.Clear();
        foreach (var i in items) Add(new Pickup { Kind = i.Kind, Position = new Vector2(i.X, i.Y), Value = i.Value, Place = i.Place });
    }

    private void Add(Pickup p) { if (Count < _all.Length) _all[Count++] = p; }

    public void Drop(PickupKind kind, Vector2 at) => Add(new Pickup { Kind = kind, Position = World.Map.Data.PushOut(at, 0.4f) });

    public void DropExperience(Vector2 at, float amount, int orbs)
    {
        if (amount <= 0) return;
        if (Count + orbs > MaxItems)
        {
            for (int i = 0; i < Count; i++)
                if (_all[i] is { Kind: PickupKind.Experience, Flying: false }) { _all[i].Value += amount; _all[i].Position = World.Map.Data.PushOut(at, 0.2f); return; }
        }
        for (int i = 0; i < orbs; i++)
            Add(new Pickup { Kind = PickupKind.Experience, Position = World.Map.Data.PushOut(at + _dice.Direction() * (orbs > 1 ? _dice.Range(0.3f, 1.6f) : 0.1f), 0.2f), Value = amount / orbs });
    }

    protected override void Tick(float dt)
    {
        var hero = World.Hero;
        float range = hero.PickupRange;
        int kept = 0, count = Count;
        for (int i = 0; i < count; i++)
        {
            ref var p = ref _all[i];
            p.Age += dt;
            var to = hero.Position - p.Position;
            float far = to.Length();
            bool loose = p.Kind is PickupKind.Experience or PickupKind.Heart or PickupKind.Magnet;
            if (loose && far < range) p.Flying = true;
            if (p.Flying)
            {
                p.Velocity = Aim.Unit(to) * MathF.Min(26, p.Velocity.Length() + 60 * dt + 0.5f);
                p.Position += p.Velocity * dt;
            }
            if (p.Kind == PickupKind.GuardedChest) Guard(ref p, far);
            if (far < hero.Radius + (loose ? 0.35f : 0.75f) || (p.Flying && far < p.Velocity.Length() * dt)) Take(ref p);
        }
        for (int i = 0; i < Count; i++) if (!_all[i].Gone) { if (kept != i) _all[kept] = _all[i]; kept++; }
        Count = kept;
    }

    private void Guard(ref Pickup p, float far)
    {
        if (!_guards.TryGetValue(p.Place, out var ids))
        {
            if (far > 9) return;
            _guards[p.Place] = World.Waves.Ambush(p.Position);
            World.Decals.Say(p.Position + new Vector2(0, 1), "GUARDED", Ink.Gold, true);
            return;
        }
        ids.RemoveAll(id => World.Swarm.IndexOf(id) < 0);
        if (ids.Count > 0) return;
        _guards.Remove(p.Place);
        p.Kind = PickupKind.Chest;
        World.Decals.Ring(p.Position, 3, Ink.Gold, 0.5f);
    }

    private void Take(ref Pickup p)
    {
        var hero = World.Hero;
        switch (p.Kind)
        {
            case PickupKind.Experience:
                Collected += p.Value;
                World.Run.GainExperience(p.Value);
                World.Sounds.Play("orb", 0.3f, 0.05f);
                break;
            case PickupKind.Heart:
                hero.Heal(HeartHeals);
                World.Decals.Say(hero.Position, "+" + (int)HeartHeals, Ink.Toxic, false);
                World.Sounds.Play("pick", 0.5f);
                break;
            case PickupKind.Magnet:
                for (int i = 0; i < Count; i++) if (_all[i].Kind == PickupKind.Experience) _all[i].Flying = true;
                World.Sounds.Play("pick", 0.6f);
                break;
            case PickupKind.Chest: World.Run.OpenChest(); World.Fx.Play("Critical", p.Position, Vector2.UnitY, 20); break;
            case PickupKind.Shrine:
                if (hero.Health > hero.MaxHealth * 0.95f) return; // keep it for later
                hero.Heal(hero.MaxHealth * 0.5f);
                World.Decals.Say(p.Position, "HEALED", Ink.Toxic, true);
                World.Decals.Ring(p.Position, 5, Ink.Toxic, 0.6f);
                World.Sounds.Play("level", 0.7f);
                break;
            default: return;
        }
        p.Gone = true;
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null) return;
        var b = new Brush(queue, 3);
        float time = (float)Game.Time.Time;
        for (int i = 0; i < Count; i++)
        {
            ref var p = ref _all[i];
            if (b.Hidden(p.Position, 2)) continue;
            var at = p.Position;
            switch (p.Kind)
            {
                case PickupKind.Experience:
                    float size = p.Value >= 10 ? 0.21f : p.Value >= 3 ? 0.17f : 0.13f;
                    b.Outlined(Shape.Diamond, at + new Vector2(0, MathF.Sin(time * 4 + at.X * 3) * 0.04f), size * 2, 0, p.Value >= 10 ? Ink.Gold : p.Value >= 3 ? Ink.Arcane : Ink.Electric, 0.05f);
                    break;
                case PickupKind.Heart:
                    b.Body(at, 0.27f, Ink.Bone, 0.06f);
                    b.Line(at - new Vector2(0.13f, 0), at + new Vector2(0.13f, 0), 0.1f, Ink.Crimson);
                    b.Line(at - new Vector2(0, 0.13f), at + new Vector2(0, 0.13f), 0.1f, Ink.Crimson);
                    break;
                case PickupKind.Magnet:
                    b.Body(at, 0.3f, Ink.Electric, 0.06f);
                    b.Draw(Shape.SmallRing, at, 0.8f + 0.1f * MathF.Sin(time * 5), 0, Ink.Electric);
                    break;
                case PickupKind.Shrine:
                    b.Body(at, 0.55f, Ink.Grey, 0.08f);
                    b.Outlined(Shape.Drop, at, 0.5f, MathF.PI / 2, Ink.Toxic, 0.05f);
                    b.Draw(Shape.DashedRing, at, 2 + 0.1f * MathF.Sin(time * 2), time * 0.5f, Ink.Toxic.Fade(0.7f));
                    break;
                default:
                    bool locked = p.Kind == PickupKind.GuardedChest;
                    b.Draw(Shape.SmallGlow, at, 2.6f, 0, Ink.Gold.Fade(0.35f + 0.1f * MathF.Sin(time * 3)));
                    b.Draw(Shape.Square, at, 1.16f, 0.9f, 0, Ink.Black);
                    b.Draw(Shape.Square, at, 1, 0.74f, 0, Color.Parse("#9A5B32"));
                    b.Draw(Shape.Square, at + new Vector2(0, 0.06f), 1, 0.09f, 0, Ink.Black);
                    b.Draw(Shape.Square, at + new Vector2(0, 0.04f), 0.22f, 0.26f, 0, locked ? Ink.Crimson : Ink.Gold);
                    break;
            }
        }
    }
}
