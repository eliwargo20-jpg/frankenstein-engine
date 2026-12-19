using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>One living enemy. A plain value in an array, so hundreds of them are cheap.</summary>
public struct Enemy
{
    public EnemyDefinition Kind;
    public int Id;
    public Vector2 Position, Velocity, Push, Facing, Goal;
    public float Health, MaxHealth, Radius, Speed, Damage;
    public float Touch, Attack, Windup, Charge, Flash, Guarded, Age, Think, Spin;
    public float Burn, BurnPower, Poison, PoisonPower, Slow, SlowPower, Weak, Tick;
    public float Contact;
    public int Phase, Step, Side;
    public bool Elite, Dead, Sees;
    public readonly bool IsBoss => Kind.Boss != BossStyle.None;
    public readonly float HealthPart => MaxHealth <= 0 ? 0 : Health / MaxHealth;
}

/// <summary>A hit on an enemy.</summary>
public record struct Hit(float Damage, DamageType Type, Vector2 Direction, float Knockback = 0, bool Critical = false, float Status = 1, int Weapon = -1, bool Quiet = false);

/// <summary>Moves, fights and draws all enemies. They are values in one array instead of scene objects, and find each other through a grid.</summary>
[ComponentInfo("Swarm", Category = "Crimson Circle", Description = "Runs all enemies of the game together, which is what makes large groups possible. The kinds of enemies are the objects with an EnemyDefinition.")]
public sealed class Swarm : GamePart, ISpriteSource2D
{
    [Property("Most enemies at the same time.", Min = 10, Max = 2000)] public int MaxEnemies { get; set; } = 420;
    [Property("Enemies farther away than this are brought back near the player.", Min = 20, Max = 200)] public float FarAway { get; set; } = 42;
    [Property("How much stronger elites are.", Min = 1, Max = 50)] public float EliteHealth { get; set; } = 7;

    private Enemy[] _all = [];
    private int _nextId = 1;
    private float _largest = 1;
    private Dice _dice = new(1);

    // Grid of linked lists; rebuilt every frame.
    private const float CellSize = 2;
    private int[] _first = [], _next = [];
    private int _columns, _rows;

    public int Count { get; private set; }
    public int Killed { get; private set; }
    public ref Enemy this[int i] => ref _all[i];
    public ReadOnlySpan<Enemy> All => _all.AsSpan(0, Count);
    public IReadOnlyList<EnemyDefinition> Kinds { get; private set; } = [];

    public override void OnStart() => Kinds = GameObject!.Scene!.Objects.Select(o => o.GetComponent<EnemyDefinition>()).OfType<EnemyDefinition>().ToList();

    public EnemyDefinition? Kind(string name) => Kinds.FirstOrDefault(k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase));

    public override void Clear()
    {
        // Bosses may come even when the swarm is full, so there is some room on top. The array never grows while playing.
        if (_all.Length != MaxEnemies + 32) { _all = new Enemy[MaxEnemies + 32]; _next = new int[_all.Length]; }
        Count = 0;
        Killed = 0;
        _dice = new Dice(World.Run.Seed ^ 0x51AB);
        Array.Clear(_first);
    }

    /// <summary>Adds an enemy and returns its index, or -1 when there are too many.</summary>
    public int Spawn(EnemyDefinition kind, Vector2 at, float strength = 1, bool elite = false)
    {
        if (Count >= MaxEnemies && kind.Boss == BossStyle.None) return -1;
        if (Count == _all.Length) return -1;
        float size = elite ? 1.35f : 1;
        float health = kind.Health * strength * (elite ? EliteHealth : 1);
        _all[Count] = new Enemy
        {
            Kind = kind, Id = _nextId++, Position = at, Facing = Aim.Unit(World.Hero.Position - at, Vector2.UnitX), Health = health, MaxHealth = health,
            Radius = kind.Radius * size, Speed = kind.Speed * _dice.Range(0.9f, 1.1f) * (elite ? 1.1f : 1), Damage = kind.Damage * (0.75f + 0.25f * strength) * (elite ? 1.5f : 1),
            Attack = kind.AttackEvery * _dice.Range(0.4f, 1.1f), Elite = elite, Side = _dice.Chance(0.5f) ? 1 : -1, Think = _dice.Float() * 0.3f, Spin = _dice.Float() * 6.28f,
        };
        _largest = MathF.Max(_largest, kind.Radius * size);
        return Count++;
    }

    // ------------------------------------------------------------------------------------------------ searching

    private void BuildGrid()
    {
        var m = World.Map.Data;
        _columns = (int)(m.Width / CellSize) + 1;
        _rows = (int)(m.Height / CellSize) + 1;
        if (_first.Length != _columns * _rows) _first = new int[_columns * _rows];
        Array.Clear(_first); // 0 = nothing, otherwise index + 1
        for (int i = 0; i < Count; i++)
        {
            int c = CellOf(_all[i].Position);
            _next[i] = _first[c];
            _first[c] = i + 1;
        }
    }

    private int CellOf(Vector2 p) => Math.Clamp((int)(p.Y / CellSize), 0, _rows - 1) * _columns + Math.Clamp((int)(p.X / CellSize), 0, _columns - 1);

    /// <summary>Writes the living enemies that touch a circle into <paramref name="found"/> and returns how many there are.</summary>
    public int Find(Vector2 center, float radius, Span<int> found)
    {
        if (_first.Length == 0) return 0;
        float reach = radius + _largest;
        int x0 = Math.Clamp((int)((center.X - reach) / CellSize), 0, _columns - 1), x1 = Math.Clamp((int)((center.X + reach) / CellSize), 0, _columns - 1);
        int y0 = Math.Clamp((int)((center.Y - reach) / CellSize), 0, _rows - 1), y1 = Math.Clamp((int)((center.Y + reach) / CellSize), 0, _rows - 1), n = 0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                for (int i = _first[y * _columns + x]; i > 0; i = _next[i - 1])
                {
                    ref var e = ref _all[i - 1];
                    if (e.Dead || Vector2.DistanceSquared(e.Position, center) > (radius + e.Radius) * (radius + e.Radius)) continue;
                    if (n == found.Length) return n;
                    found[n++] = i - 1;
                }
        return n;
    }

    /// <summary>The closest living enemy, or -1. <paramref name="skip"/> holds ids that don't count.</summary>
    public int Nearest(Vector2 at, float range, ReadOnlySpan<int> skip = default)
    {
        int best = -1;
        float closest = range;
        Span<int> near = stackalloc int[256];
        int n = Find(at, range, near);
        for (int k = 0; k < n; k++)
        {
            ref var e = ref _all[near[k]];
            float d = Vector2.Distance(e.Position, at) - e.Radius;
            if (d < closest && !skip.Contains(e.Id)) (closest, best) = (d, near[k]);
        }
        return best;
    }

    public void SetKilled(int count) => Killed = Math.Max(0, count);

    /// <summary>Moves an enemy to a place at a certain distance from the player.</summary>
    public void Blink(int index, float from, float to)
    {
        if (World.Map.FindSpot(ref _dice, World.Hero.Position, from, to) is { } spot) _all[index].Position = spot;
    }

    public int IndexOf(int id)
    {
        for (int i = 0; i < Count; i++) if (_all[i].Id == id) return _all[i].Dead ? -1 : i;
        return -1;
    }

    // ------------------------------------------------------------------------------------------------ damage

    /// <summary>Hits an enemy with an attack: decides whether it is critical and passes it on to <see cref="Damage"/>.</summary>
    public void Strike(int index, in Blow blow, Vector2 direction, bool quiet = false)
    {
        bool critical = blow.CritChance > 0 && _dice.Chance(blow.CritChance);
        Damage(index, new Hit(blow.Damage * (critical ? blow.CritPower : 1) * _dice.Range(0.92f, 1.08f), blow.Type, direction, blow.Knockback, critical, blow.Status, blow.Weapon, quiet));
    }

    /// <summary>Draws enemies toward a point.</summary>
    public void Pull(Vector2 center, float radius, float strength)
    {
        Span<int> found = stackalloc int[128];
        int n = Find(center, radius, found);
        for (int i = 0; i < n; i++)
        {
            ref var e = ref _all[found[i]];
            e.Push += Aim.Unit(center - e.Position) * strength * (1 - e.Kind.Weight);
        }
    }

    /// <summary>Hurts an enemy with everything that belongs to it: shield, status effects, push, blood, numbers and death.</summary>
    public void Damage(int index, Hit hit)
    {
        ref var e = ref _all[index];
        if (e.Dead || hit.Damage <= 0) return;
        var w = World;
        float amount = hit.Damage * (e.Weak > 0 ? 1.25f : 1) * (e.Guarded > 0 && e.Kind.GuardRadius <= 0 ? 0.6f : 1);
        bool blocked = e.Kind.Shield && hit.Direction != Vector2.Zero && Vector2.Dot(-hit.Direction, e.Facing) > 0.35f;
        if (blocked)
        {
            amount *= 0.15f;
            w.Fx.Play("Sparks", e.Position + e.Facing * e.Radius * 1.2f, e.Facing, 5);
        }
        e.Health -= amount;
        if (e.Flash < -0.16f) e.Flash = 0.08f; // a short blink; under steady fire it must not stay white
        e.Push += hit.Direction * hit.Knockback * (1 - e.Kind.Weight) * (e.Elite ? 0.5f : 1);
        w.Arsenal.Credit(hit.Weapon, amount);
        if (!hit.Quiet || hit.Critical) w.Decals.Number(e.Position + new Vector2(0, e.Radius), amount, hit.Critical ? Ink.Gold : Ink.Of(hit.Type), hit.Critical);
        if (!hit.Quiet && !blocked)
        {
            var away = Aim.Unit(hit.Direction, _dice.Direction());
            w.Fx.Play(e.Kind.HitEffect, e.Position + away * e.Radius * 0.6f, away, hit.Critical ? 14 : 6);
            w.Fx.Play(ImpactOf(hit.Type), e.Position - away * e.Radius * 0.8f, -away, 4);
            if (hit.Critical) w.Fx.Play("Critical", e.Position, away, 10);
            w.Sounds.Play("hit", 0.35f, 0.05f);
        }
        Infect(ref e, hit, amount);
        if (e.Health <= 0) Kill(index, hit);
    }

    private static string ImpactOf(DamageType type) => type switch
    {
        DamageType.Fire => "Embers", DamageType.Ice => "Frost", DamageType.Lightning => "Electric Sparks", DamageType.Arcane => "Arcane Sparks",
        DamageType.Poison => "Poison Bubbles", DamageType.Shadow => "Shadow Wisps", DamageType.Blood => "Blood Mist", _ => "Sparks",
    };

    private void Infect(ref Enemy e, Hit hit, float amount)
    {
        if (hit.Status <= 0) return;
        switch (hit.Type)
        {
            case DamageType.Fire: e.Burn = 3; e.BurnPower = MathF.Max(e.BurnPower, amount * 0.22f * hit.Status); break;
            case DamageType.Poison: e.Poison = 5; e.PoisonPower = MathF.Min(e.PoisonPower + amount * 0.1f * hit.Status, amount * 0.6f + 4); break;
            case DamageType.Ice: e.Slow = 2; e.SlowPower = e.IsBoss ? 0.2f : 0.5f; break;
            case DamageType.Shadow: e.Weak = 3; break;
            case DamageType.Blood: World.Hero.Heal(amount * 0.012f * hit.Status); break;
            case DamageType.Lightning:
                if (hit.Status >= 1 && _dice.Chance(0.3f)) World.Zones.Chain(e.Position, e.Id, 1, 4.5f, new Blow(amount * 0.5f, DamageType.Lightning, Status: 0.5f, Weapon: hit.Weapon));
                break;
        }
        var hero = World.Hero;
        if (hit.Quiet) return;
        if (hero.Get(Stat.Frost) > 0 && _dice.Chance(hero.Get(Stat.Frost))) { e.Slow = 1.6f; e.SlowPower = e.IsBoss ? 0.2f : 0.45f; World.Fx.Play("Frost", e.Position, Vector2.UnitY, 5); }
        if (hero.Get(Stat.Venom) > 0 && _dice.Chance(hero.Get(Stat.Venom))) { e.Poison = 4; e.PoisonPower = MathF.Max(e.PoisonPower, amount * 0.3f + 2); }
    }

    private void Kill(int index, Hit hit)
    {
        ref var e = ref _all[index];
        e.Dead = true;
        Killed++;
        var w = World;
        bool big = e.IsBoss || e.Elite;
        var away = Aim.Unit(hit.Direction, _dice.Direction());
        w.Fx.Play(e.Kind.DeathEffect, e.Position, away, big ? 60 : 16, e.Radius * 2);
        w.Fx.Play("Blood Mist", e.Position, away, big ? 16 : 4, e.Radius * 2);
        w.Decals.Splat(e.Position + away * 0.3f, e.Radius * _dice.Range(2.6f, 4), e.Kind.HitEffect == "Blood Drops" ? Ink.Blood : e.Kind.Color, _dice.Float() * 6.28f);
        w.Decals.Ring(e.Position, e.Radius * (big ? 6 : 2.6f), e.Kind.Color, big ? 0.6f : 0.25f);
        w.Sounds.Play(big ? "explode" : "die", big ? 0.9f : 0.4f, 0.08f);
        if (big) w.Camera.Shake(e.IsBoss ? 0.9f : 0.35f);
        w.Pickups.DropExperience(e.Position, e.Kind.Experience * (e.Elite ? 6 : 1), big ? 10 : 1);
        if (e.Elite || _dice.Chance(0.008f)) w.Pickups.Drop(PickupKind.Heart, e.Position + _dice.Direction() * 0.6f);
        if (e.Elite) w.Pickups.Drop(PickupKind.Chest, e.Position);
        var (kind, at) = (e.Kind, e.Position);
        if (kind.Attack == EnemyAttack.Explode) w.Zones.Add(new Zone { Kind = ZoneKind.Blast, Position = at, Radius = kind.AttackRange, Delay = 0.35f, Life = 0.35f, Damage = kind.AttackDamage, Hostile = true, Type = DamageType.Fire, Color = Ink.Fire });
        if (kind.Attack == EnemyAttack.Summon && kind.Boss == BossStyle.None) Summon(kind, at, 2);
        if (kind.Boss != BossStyle.None) w.Run.BossDefeated(kind, at);
    }

    public void Summon(EnemyDefinition by, Vector2 at, int count)
    {
        if (Kind(by.Summons) is not { } kind) return;
        for (int i = 0; i < count; i++)
            if (World.Map.FindSpot(ref _dice, at, 0.3f, 2.2f, 8) is { } spot)
            {
                Spawn(kind, spot, World.Waves.Strength);
                World.Fx.Play("Shadow Wisps", spot, Vector2.UnitY, 6);
            }
    }

    // ------------------------------------------------------------------------------------------------ every frame

    protected override void Tick(float dt)
    {
        int kept = 0;
        for (int i = 0; i < Count; i++) if (!_all[i].Dead) { if (kept != i) _all[kept] = _all[i]; kept++; }
        Count = kept;
        BuildGrid();
        var (hero, map) = (World.Hero, World.Map.Data);
        Span<int> near = stackalloc int[12], friends = stackalloc int[32];
        int count = Count; // enemies summoned in this loop start in the next frame
        for (int i = 0; i < count; i++)
        {
            Suffer(i, dt);
            ref var e = ref _all[i];
            if (e.Dead) continue;
            var kind = e.Kind;
            e.Age += dt;
            e.Flash -= dt; e.Guarded -= dt; e.Touch -= dt; e.Slow -= dt; e.Weak -= dt;
            e.Spin += dt;
            var to = hero.Position - e.Position;
            float far = to.Length();
            var straight = far > 1e-3f ? to / far : Vector2.UnitX;
            if (far > FarAway && !e.IsBoss && World.Waves.FindSpawn() is { } closer) { e.Position = closer; continue; }

            e.Think -= dt;
            if (e.Think <= 0)
            {
                e.Think = _dice.Range(0.12f, 0.25f);
                e.Sees = kind.Floating || (far < 24 && map.IsClear(e.Position, hero.Position, MathF.Min(e.Radius, 0.45f)));
                if (kind.GuardRadius > 0)
                {
                    int n = Find(e.Position, kind.GuardRadius, friends);
                    for (int k = 0; k < n; k++) _all[friends[k]].Guarded = 0.4f;
                }
            }

            Vector2 wish;
            float pace = e.Speed * (e.Slow > 0 ? 1 - e.SlowPower : 1);
            if (e.IsBoss) wish = BossBrain.Think(World, this, i, dt, straight, far, ref pace);
            else
            {
                wish = Steer(ref e, straight, far, map);
                if (!Act(i, dt, straight, far, ref wish, ref pace)) continue;
            }

            // Keep apart from the others.
            int close = Find(e.Position, e.Radius * 0.9f, near);
            var apart = Vector2.Zero;
            for (int k = 0; k < close; k++)
            {
                if (near[k] == i) continue;
                ref var o = ref _all[near[k]];
                var d = e.Position - o.Position;
                float gap = d.Length(), want = (e.Radius + o.Radius) * 0.92f;
                if (gap < want) apart += (gap > 1e-3f ? d / gap : _dice.Direction()) * (want - gap) * (o.Radius >= e.Radius ? 1 : 0.3f);
            }
            e.Velocity = Vector2.Lerp(wish * pace, e.Velocity, MathF.Exp(-9 * dt));
            var step = (e.Velocity + e.Push) * dt + apart * MathF.Min(1, 8 * dt);
            e.Push *= MathF.Exp(-7 * dt);
            e.Position = kind.Floating ? Vector2.Clamp(e.Position + step, new Vector2(2), new Vector2(map.Width - 2, map.Height - 2)) : map.Move(e.Position, step, MathF.Min(e.Radius, 0.95f));
            if (e.Charge <= 0) e.Facing = Aim.Towards(e.Facing, e.Sees || wish == Vector2.Zero ? straight : Aim.Unit(wish, straight), (kind.Shield ? 2.4f : 9) * dt);

            if (far < e.Radius + hero.Radius && e.Touch <= 0)
            {
                e.Touch = 0.6f;
                float dealt = hero.Hurt(e.Damage * (e.Weak > 0 ? 0.7f : 1), straight);
                if (kind.Leech > 0 && dealt > 0) { e.Health = MathF.Min(e.MaxHealth, e.Health + dealt * kind.Leech * 10); World.Fx.Play("Blood Mist", e.Position, -straight, 5); }
                if (kind.Attack == EnemyAttack.Explode) { e.Health = 0; Kill(i, new Hit(1, DamageType.Fire, straight)); }
            }
        }
    }

    /// <summary>Fire, poison and pools.</summary>
    private void Suffer(int i, float dt)
    {
        ref var e = ref _all[i];
        e.Burn -= dt; e.Poison -= dt;
        if (e.Burn <= 0) e.BurnPower = 0;
        if (e.Poison <= 0) e.PoisonPower = 0;
        e.Tick -= dt;
        if (e.Tick > 0) return;
        e.Tick = 0.4f;
        if (e.BurnPower > 0) { World.Fx.Play("Embers", e.Position, Vector2.UnitY, 2); Damage(i, new Hit(e.BurnPower, DamageType.Fire, Vector2.Zero, Status: 0, Quiet: true)); }
        if (!_all[i].Dead && e.PoisonPower > 0) { World.Fx.Play("Poison Bubbles", e.Position, Vector2.UnitY, 1); Damage(i, new Hit(e.PoisonPower, DamageType.Poison, Vector2.Zero, Status: 0, Quiet: true)); }
        if (!_all[i].Dead && !e.Kind.Floating && World.Map.Data.At(e.Position) == Ground.Hazard) Damage(i, new Hit(World.Map.HazardDamage * 0.2f, DamageType.Poison, Vector2.Zero, Status: 0, Quiet: true));
    }

    /// <summary>Where the enemy wants to go.</summary>
    private Vector2 Steer(ref Enemy e, Vector2 straight, float far, MapData map)
    {
        var kind = e.Kind;
        if (far > kind.AggroRange) return Vector2.Zero;
        var way = e.Sees ? straight : map.WayFrom(e.Position);
        if (way == Vector2.Zero) way = straight;
        if (kind.FleeBelow > 0 && e.HealthPart < kind.FleeBelow) return -straight;
        if (!e.Sees) return way;
        return kind.Move switch
        {
            EnemyMove.KeepDistance when far < kind.AttackRange * 0.65f => -straight,
            EnemyMove.KeepDistance when far < kind.AttackRange => Aim.Side(straight) * (e.Side * 0.6f),
            EnemyMove.Circle when far < kind.AttackRange => Aim.Unit(Aim.Side(straight) * e.Side + straight * (MathF.Sin(e.Age * 1.3f) > 0.35f ? 1.6f : 0.05f)),
            _ => way,
        };
    }

    /// <summary>Special attacks: wait, warn, strike. Returns false when nothing more should happen to this enemy in this frame.</summary>
    private bool Act(int i, float dt, Vector2 straight, float far, ref Vector2 wish, ref float pace)
    {
        ref var e = ref _all[i];
        var kind = e.Kind;
        if (kind.Attack is EnemyAttack.None or EnemyAttack.Explode) return true;
        if (e.Charge > 0)
        {
            e.Charge -= dt;
            wish = e.Goal;
            pace = kind.AttackSpeed;
            e.Velocity = wish * pace;
            return true;
        }
        if (e.Windup > 0)
        {
            e.Windup -= dt;
            pace *= 0.15f;
            if (e.Windup > 0) return true;
            Strike(i, straight);
            return !_all[i].Dead;
        }
        e.Attack -= dt;
        if (e.Attack <= 0 && e.Sees && far < kind.AttackRange * 1.15f + (kind.Attack == EnemyAttack.Teleport ? 10 : 0))
        {
            e.Attack = kind.AttackEvery * _dice.Range(0.85f, 1.2f);
            e.Windup = MathF.Max(0.01f, kind.Windup);
            e.Goal = straight;
        }
        return true;
    }

    private void Strike(int i, Vector2 straight)
    {
        ref var e = ref _all[i];
        var (kind, at) = (e.Kind, e.Position);
        switch (kind.Attack)
        {
            case EnemyAttack.Shoot:
                for (int k = 0; k < kind.AttackCount; k++)
                    World.Shots.Hostile(at + straight * e.Radius, Aim.Turn(straight, (k - (kind.AttackCount - 1) / 2f) * 0.22f) * kind.AttackSpeed, kind.AttackDamage * (e.Elite ? 1.4f : 1), kind.Color);
                break;
            case EnemyAttack.Charge:
                e.Goal = straight;
                e.Facing = straight;
                e.Charge = kind.AttackRange * 1.4f / MathF.Max(1, kind.AttackSpeed);
                break;
            case EnemyAttack.Teleport:
                World.Fx.Play("Shadow Wisps", at, Vector2.UnitY, 10);
                if (World.Map.FindSpot(ref _dice, World.Hero.Position, 2.6f, 4.5f) is { } spot) e.Position = spot;
                World.Fx.Play("Shadow Wisps", e.Position, Vector2.UnitY, 10);
                World.Decals.Ring(e.Position, 1.4f, kind.Color, 0.3f);
                break;
            case EnemyAttack.Summon: Summon(kind, at, kind.AttackCount); break;
            case EnemyAttack.DropHazard:
                World.Zones.Add(new Zone { Kind = ZoneKind.Pool, Position = at, Radius = 1.7f, Life = 6, Damage = kind.AttackDamage, Hostile = true, Type = DamageType.Poison, Color = kind.Color });
                break;
        }
    }

    // ------------------------------------------------------------------------------------------------ drawing

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null) return;
        var shadow = new Brush(queue, 4);
        for (int i = 0; i < Count; i++)
        {
            ref var e = ref _all[i];
            if (!e.Dead && !shadow.Hidden(e.Position, e.Radius * 2)) shadow.Draw(Shape.SmallGlow, e.Position + new Vector2(0.06f, -0.14f) * (e.Kind.Floating ? 3 : 1), e.Radius * 2.9f, 0, Ink.Black.Fade(0.35f));
        }
        var b = new Brush(queue, 5);
        for (int i = 0; i < Count; i++)
        {
            ref var e = ref _all[i];
            if (e.Dead || b.Hidden(e.Position, e.Radius * 3)) continue;
            Paint(b, ref e);
        }
    }

    private static void Paint(Brush b, ref Enemy e)
    {
        var kind = e.Kind;
        float r = e.Radius * MathF.Min(1, e.Age * 5 + 0.2f), line = Math.Clamp(r * 0.17f, 0.05f, 0.14f);
        var at = e.Position;
        var side = Aim.Side(e.Facing);
        var color = e.Flash > 0 ? Ink.Mix(kind.Color, Ink.White, 0.7f) : e.Windup > 0 ? Ink.Mix(kind.Color, Ink.White, 0.5f + 0.5f * MathF.Sin(e.Age * 40)) : kind.Color;
        if (e.Slow > 0) color = Ink.Mix(color, Ink.Ice, 0.5f);
        else if (e.Poison > 0) color = Ink.Mix(color, Ink.Toxic, 0.35f);

        if (e.Elite)
        {
            b.Draw(Shape.DashedRing, at, r * 3.1f, e.Spin, Ink.Gold);
            for (int k = 0; k < 3; k++) b.Body(at + Aim.Of(e.Spin * 2 + k * 2.094f) * r * 1.75f, 0.12f, Ink.Gold, 0.045f);
        }
        if (e.IsBoss) BossBrain.PaintBehind(b, ref e, r);
        if (e.Guarded > 0) b.Draw(Shape.Ring, at, r * 2.6f, 0, Ink.Electric.Fade(0.55f));
        if (kind.GuardRadius > 0) b.Draw(Shape.DashedRing, at, kind.GuardRadius * 2, -e.Spin * 0.3f, Ink.Electric.Fade(0.28f));

        float swing = MathF.Sin(e.Age * 9 + e.Id) * 0.1f;
        switch (kind.Body)
        {
            case Shape.Disc: b.Body(at, r, color, line); break;
            case Shape.Spikes: b.Outlined(kind.Body, at, r * 2.5f, e.Spin * 0.8f, color, line); break;
            default: b.Outlined(kind.Body, at, r * 2.1f, Aim.Angle(e.Facing), color, line); break;
        }
        if (kind.Attack == EnemyAttack.Explode) b.Draw(Shape.Dot, at, r * (0.9f + 0.25f * MathF.Sin(e.Age * 12)), 0, Ink.Gold);
        else if (kind.Attack == EnemyAttack.Teleport) b.Draw(Shape.Diamond, at, r * 1.1f, Aim.Angle(e.Facing), Ink.Black);
        else if (kind.Attack == EnemyAttack.Shoot) b.Body(at + e.Facing * r * 0.45f, r * 0.42f, Ink.Black, 0);
        if (e.IsBoss) BossBrain.PaintFace(b, ref e, r);
        if (kind.Hands)
        {
            float reach = r * (0.92f + (e.Windup > 0 ? 0.25f : 0));
            b.Body(at + e.Facing * (reach + swing) + side * r * 0.62f, r * 0.36f, color, line * 0.8f);
            b.Body(at + e.Facing * (reach - swing) - side * r * 0.62f, r * 0.36f, color, line * 0.8f);
        }
        if (kind.Shield)
        {
            float a = Aim.Angle(e.Facing);
            b.Draw(Shape.Shield, at, r * 3.1f, a, Ink.Black);
            b.Draw(Shape.Shield, at + e.Facing * 0.01f, r * 2.95f, a, Ink.Grey);
        }
        if ((e.Elite || e.Health < e.MaxHealth * 0.999f && e.MaxHealth > 60) && !e.IsBoss)
        {
            var bar = at + new Vector2(0, r + 0.32f);
            b.Line(bar - new Vector2(0.5f, 0), bar + new Vector2(0.5f, 0), 0.16f, Ink.Black);
            b.Line(bar - new Vector2(0.45f, 0), bar + new Vector2(-0.45f + 0.9f * Math.Clamp(e.HealthPart, 0, 1), 0), 0.08f, e.Elite ? Ink.Gold : Ink.Crimson);
        }
    }
}
