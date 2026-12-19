using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>A weapon the player owns.</summary>
public sealed class WeaponSlot(WeaponDefinition kind, int level = 1)
{
    public WeaponDefinition Kind { get; } = kind;
    public int Level { get; set; } = level;
    public float Wait { get; set; }
    public float Angle { get; set; }
    public float Dealt { get; set; }
}

/// <summary>An upgrade the player owns.</summary>
public sealed class PassiveSlot(UpgradeDefinition kind, int level = 1)
{
    public UpgradeDefinition Kind { get; } = kind;
    public int Level { get; set; } = level;
}

/// <summary>A weapon's numbers after its level and all upgrades.</summary>
public readonly record struct WeaponPower(Blow Blow, float Cooldown, float Speed, float Range, float Area, int Count, int Pierce, float Explosion, int Jumps);

/// <summary>Owns the weapons and upgrades of a run and fires the weapons.</summary>
[ComponentInfo("Arsenal", Category = "Crimson Circle", Description = "The weapons and upgrades of the player. It fires the weapons; their numbers come from the objects with a WeaponDefinition.")]
public sealed class Arsenal : GamePart, ISpriteSource2D
{
    [Property("Most weapons at once.", Min = 1, Max = 12)] public int MaxWeapons { get; set; } = 6;
    [Property("Most different upgrades at once.", Min = 1, Max = 24)] public int MaxPassives { get; set; } = 8;

    private Dice _dice = new(11);

    public IReadOnlyList<WeaponDefinition> AllWeapons { get; private set; } = [];
    public IReadOnlyList<UpgradeDefinition> AllUpgrades { get; private set; } = [];
    public IReadOnlyList<UpgradeDefinition> Perks { get; private set; } = [];
    public IReadOnlyList<EvolutionDefinition> Evolutions { get; private set; } = [];
    public List<WeaponSlot> Weapons { get; } = [];
    public List<PassiveSlot> Passives { get; } = [];
    /// <summary>The aimed weapon the hands hold.</summary>
    public WeaponSlot? Main => Weapons.FirstOrDefault(w => w.Kind.Aimed);
    public int ShotsFired { get; private set; }

    public override void OnStart()
    {
        var objects = GameObject!.Scene!.Objects;
        AllWeapons = objects.Select(o => o.GetComponent<WeaponDefinition>()).OfType<WeaponDefinition>().ToList();
        var upgrades = objects.Select(o => o.GetComponent<UpgradeDefinition>()).OfType<UpgradeDefinition>().ToList();
        AllUpgrades = upgrades.Where(u => u.Price <= 0).ToList();
        Perks = upgrades.Where(u => u.Price > 0).ToList();
        Evolutions = objects.Select(o => o.GetComponent<EvolutionDefinition>()).OfType<EvolutionDefinition>().ToList();
    }

    public override void Clear()
    {
        Weapons.Clear();
        Passives.Clear();
        ShotsFired = 0;
        _dice = new Dice(World.Run.Seed ^ 0x2F1);
    }

    public WeaponDefinition? Weapon(string name) => AllWeapons.FirstOrDefault(w => Same(w.Name, name));
    public UpgradeDefinition? Upgrade(string name) => AllUpgrades.FirstOrDefault(u => Same(u.Name, name));
    public WeaponSlot? Owned(WeaponDefinition kind) => Weapons.FirstOrDefault(w => w.Kind == kind);
    public int LevelOf(UpgradeDefinition kind) => Passives.FirstOrDefault(p => p.Kind == kind)?.Level ?? 0;
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gives the weapon, or one more level of it.</summary>
    public void Add(WeaponDefinition kind)
    {
        if (Owned(kind) is { } slot) slot.Level = Math.Min(slot.Level + 1, kind.MaxLevel);
        else if (Weapons.Count < MaxWeapons) Weapons.Add(new WeaponSlot(kind));
    }

    public void Add(UpgradeDefinition kind)
    {
        if (Passives.FirstOrDefault(p => p.Kind == kind) is { } slot) slot.Level = Math.Min(slot.Level + 1, kind.MaxLevel);
        else Passives.Add(new PassiveSlot(kind));
        World.Hero.Recalculate();
    }

    /// <summary>Evolutions whose weapon and upgrade are ready.</summary>
    public IEnumerable<(EvolutionDefinition Evolution, WeaponSlot From, WeaponDefinition To)> ReadyEvolutions()
    {
        foreach (var e in Evolutions)
            if (Weapons.FirstOrDefault(w => Same(w.Kind.Name, e.Weapon)) is { } from && from.Level >= e.WeaponLevel && Upgrade(e.Upgrade) is { } upgrade
                && LevelOf(upgrade) >= e.UpgradeLevel && Weapon(e.Result) is { } to && Owned(to) is null)
                yield return (e, from, to);
    }

    public void Evolve(WeaponSlot from, WeaponDefinition to)
    {
        int at = Weapons.IndexOf(from);
        if (at >= 0) Weapons[at] = new WeaponSlot(to) { Dealt = from.Dealt };
    }

    public void Credit(int weapon, float damage)
    {
        World.Run.Stats.DamageDealt += damage;
        if ((uint)weapon < (uint)Weapons.Count) Weapons[weapon].Dealt += damage;
    }

    // ------------------------------------------------------------------------------------------------ numbers

    public WeaponPower PowerOf(WeaponSlot slot, int? level = null)
    {
        var (k, hero) = (slot.Kind, World.Hero);
        int up = (level ?? slot.Level) - 1;
        float power = hero.Get(Stat.Damage) + k.Element switch
        {
            DamageType.Blood => hero.Get(Stat.BloodPower), DamageType.Fire => hero.Get(Stat.FirePower), DamageType.Arcane => hero.Get(Stat.ArcanePower),
            DamageType.Lightning => hero.Get(Stat.LightningPower), DamageType.Shadow => hero.Get(Stat.ShadowPower), _ => 0,
        };
        float area = (1 + k.AreaPerLevel * up) * (1 + hero.Get(Stat.Area));
        bool shots = k.Pattern == AttackPattern.Bolt;
        var blow = new Blow(k.Damage * (1 + k.DamagePerLevel * up) * (1 + power), k.Element, k.Knockback * (1 + hero.Get(Stat.Knockback)), k.CritChance + hero.Get(Stat.CritChance), k.CritPower + hero.Get(Stat.CritDamage), k.Status, Weapons.IndexOf(slot));
        float faster = k.Aimed ? 1 + hero.Get(Stat.AttackSpeed) : 1 / MathF.Max(0.25f, 1 - hero.Get(Stat.Cooldown));
        return new WeaponPower(blow, MathF.Max(0.03f, k.Cooldown * MathF.Max(0.3f, 1 - k.FasterPerLevel * up) / faster), k.Speed * (shots ? 1 + hero.Get(Stat.ProjectileSpeed) : 1),
            k.Range * (shots || k.Pattern == AttackPattern.Beam ? 1 : area), k.Area * area, k.Pattern is AttackPattern.Aura or AttackPattern.Nova ? 1 : k.Count + (k.CountEveryLevels > 0 ? up / k.CountEveryLevels : 0) + (int)hero.Get(Stat.ProjectileCount),
            k.Pierce + (shots ? (int)hero.Get(Stat.Pierce) : 0), k.Explosion * area, k.Jumps + (k.Jumps > 0 && k.CountEveryLevels > 0 ? up / k.CountEveryLevels : 0));
    }

    // ------------------------------------------------------------------------------------------------ firing

    protected override void Tick(float dt)
    {
        var hero = World.Hero;
        foreach (var slot in Weapons)
        {
            var k = slot.Kind;
            slot.Wait = MathF.Max(slot.Wait - dt, -0.1f);
            if (k.Pattern == AttackPattern.Orbit) slot.Angle += k.Speed * MathF.Tau * dt;
            if (slot.Wait > 0 || (k.Aimed && !hero.Firing)) continue;
            var p = PowerOf(slot);
            if (!Attack(slot, p)) { slot.Wait = 0.15f; continue; } // nothing in reach: look again soon
            slot.Wait = MathF.Max(0, slot.Wait + p.Cooldown);
            if (slot == Main) hero.Kick(MathF.Min(1, p.Cooldown * 3));
        }
    }

    private bool Attack(WeaponSlot slot, WeaponPower p)
    {
        var (k, w) = (slot.Kind, World);
        var (hero, swarm) = (w.Hero, w.Swarm);
        var at = hero.Position;
        string impact = k.ImpactEffect.Length > 0 ? k.ImpactEffect : "Explosion";
        Span<int> found = stackalloc int[200];
        switch (k.Pattern)
        {
            case AttackPattern.Bolt:
            {
                var way = hero.AimDirection;
                if (!k.Aimed)
                {
                    int target = swarm.Nearest(at, p.Range);
                    if (target < 0) return false;
                    way = Aim.Unit(swarm[target].Position - at, way);
                }
                var from = k.Aimed ? hero.Muzzle : at + way * hero.Radius;
                for (int i = 0; i < p.Count; i++)
                {
                    float angle = (p.Count == 1 ? 0 : (i / (p.Count - 1f) - 0.5f) * k.Spread * (k.Spread >= 350 ? (p.Count - 1f) / p.Count : 1)) + _dice.Range(-k.Scatter, k.Scatter);
                    w.Shots.Add(new Shot
                    {
                        Position = from, Velocity = Aim.Turn(way, angle * MathF.PI / 180) * p.Speed, Life = p.Range / MathF.Max(0.1f, p.Speed), Radius = p.Area, Pierce = p.Pierce, Bounce = k.Bounce,
                        Homing = k.Homing, Explode = p.Explosion, Chain = p.Jumps, Pull = k.Pull, Blow = p.Blow, Look = k.Look, Color = k.Color, Trail = k.Trail.Length > 0 ? k.Trail : null, ExplodeEffect = impact,
                    });
                }
                ShotsFired += p.Count;
                if (k.Aimed) { w.Fx.Play("Muzzle", from, way, 4); w.Decals.Flash(from, 0.9f, k.Color); if (p.Blow.Damage > 25) w.Camera.Shake(0.22f); }
                break;
            }
            case AttackPattern.Nova:
                if (swarm.Nearest(at, p.Range) < 0) return false;
                w.Zones.Add(new Zone { Kind = ZoneKind.Nova, Position = at, Radius = p.Range, Life = 0.45f, Blow = p.Blow, Color = k.Color });
                w.Fx.Play(impact, at, Vector2.UnitY, 26, 1.5f);
                break;
            case AttackPattern.Chain:
            {
                var from = k.Aimed ? hero.Muzzle : at;
                if (w.Zones.Chain(from, 0, p.Count, p.Range, p.Blow) == 0) return false;
                break;
            }
            case AttackPattern.Rain:
            {
                int n = swarm.Find(at, p.Range, found);
                if (n == 0) return false;
                for (int i = 0; i < p.Count; i++)
                {
                    var spot = swarm[found[_dice.Int(n)]].Position + _dice.Direction() * _dice.Float() * 0.8f;
                    if (k.Element == DamageType.Lightning)
                    {
                        w.Zones.AddArc(spot + new Vector2(_dice.Range(-2, 2), 10), spot, k.Color, 0.16f, 0.22f);
                        w.Zones.Explode(spot, p.Area, p.Blow, k.Color, impact);
                    }
                    else w.Zones.Add(new Zone { Kind = ZoneKind.Blast, Position = spot, Radius = p.Area, Delay = 0.45f + i * 0.09f, Life = 9, Falls = true, Blow = p.Blow, Color = k.Color, Effect = impact, Type = k.Element });
                }
                break;
            }
            case AttackPattern.Beam:
            {
                var (from, way) = (hero.Muzzle, hero.AimDirection);
                float length = 0;
                while (length < p.Range && w.Map.Data.At(from + way * length) != Ground.Wall) length += 0.25f;
                var to = from + way * length;
                int n = swarm.Find(from + way * length / 2, length / 2 + p.Area, found);
                for (int i = 0; i < n; i++)
                    if (Aim.ToLine(swarm[found[i]].Position, from, to) < p.Area + swarm[found[i]].Radius) swarm.Strike(found[i], p.Blow, way);
                w.Zones.Add(new Zone { Kind = ZoneKind.Beam, Position = from, End = to, Radius = p.Area, Life = 0.14f, Color = k.Color });
                w.Fx.Play("Arcane Sparks", to, -way, 3);
                break;
            }
            case AttackPattern.Orbit:
                for (int i = 0; i < p.Count; i++)
                {
                    var orb = at + Aim.Of(slot.Angle + i * MathF.Tau / p.Count) * p.Range;
                    int n = swarm.Find(orb, p.Area, found);
                    for (int f = 0; f < n; f++) swarm.Strike(found[f], p.Blow, Aim.Unit(swarm[found[f]].Position - at));
                    if (k.Trail.Length > 0) w.Fx.Play(k.Trail, orb, Aim.Side(orb - at), 1);
                }
                return true;
            case AttackPattern.Aura:
            {
                int n = swarm.Find(at, p.Range, found);
                if (n == 0) return false;
                for (int i = 0; i < n; i++)
                {
                    if (i < 6 && k.Element is DamageType.Lightning or DamageType.Blood) w.Zones.AddArc(at, swarm[found[i]].Position, k.Color, 0.06f, 0.14f);
                    swarm.Strike(found[i], p.Blow, Aim.Unit(swarm[found[i]].Position - at), true);
                }
                break;
            }
            case AttackPattern.Rift:
            {
                int target = swarm.Nearest(at, p.Range);
                if (target < 0) return false;
                for (int i = 0; i < p.Count; i++)
                    w.Zones.Add(new Zone { Kind = ZoneKind.Rift, Position = swarm[target].Position + _dice.Direction() * i * 2.5f, Radius = p.Area, Life = k.Duration, Pull = k.Pull, Blow = p.Blow, Color = k.Color, Effect = impact, Type = k.Element });
                break;
            }
        }
        w.Sounds.Play(k.Sound, k.Aimed ? 0.5f : 0.35f, 0.05f);
        return true;
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null || World.Run.State == RunState.Title) return;
        var (hero, time) = (World.Hero, (float)Game.Time.Time);
        var b = new Brush(queue, 6);
        foreach (var slot in Weapons)
        {
            var k = slot.Kind;
            if (k.Pattern == AttackPattern.Aura)
            {
                var p = PowerOf(slot);
                b.Draw(Shape.Halo, hero.Position, p.Range * 2, 0, k.Color.Fade(0.22f));
                b.Draw(Shape.DashedRing, hero.Position, p.Range * 2, time * 0.8f, k.Color.Fade(0.6f));
            }
            else if (k.Pattern == AttackPattern.Orbit)
            {
                var p = PowerOf(slot);
                b.Draw(Shape.Ring, hero.Position, p.Range * 2, 0, k.Color.Fade(0.2f));
                for (int i = 0; i < p.Count; i++)
                {
                    float angle = slot.Angle + i * MathF.Tau / p.Count;
                    var orb = hero.Position + Aim.Of(angle) * p.Range;
                    if (k.Look == ShotLook.Crescent) b.Outlined(Shape.Crescent, orb, p.Area * 2.6f, time * 14 + i, k.Color, 0.08f);
                    else { b.Draw(Shape.SmallGlow, orb, p.Area * 5, 0, k.Color.Fade(0.5f)); b.Body(orb, p.Area, k.Color); b.Draw(Shape.Dot, orb, p.Area * 0.9f, 0, Ink.White.Fade(0.6f)); }
                }
            }
        }
    }
}
