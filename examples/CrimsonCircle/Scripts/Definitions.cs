namespace CrimsonCircle;

public enum Stat
{
    Damage, AttackSpeed, ProjectileSpeed, ProjectileCount, CritChance, CritDamage, MoveSpeed, MaxHealth, Armor, Regeneration, PickupRange, Cooldown, Area,
    Knockback, Pierce, Frost, Venom, BloodPower, FirePower, ArcanePower, LightningPower, ShadowPower, Experience,
}

public enum Rarity { Common, Rare, Epic, Legendary }

/// <summary>Bolt: flies. Nova: ring around the player. Chain: jumps between enemies. Rain: falls on enemies. Beam: a ray.
/// Orbit: circles the player. Aura: hurts everything close. Rift: a portal that pulls enemies in.</summary>
public enum AttackPattern { Bolt, Nova, Chain, Rain, Beam, Orbit, Aura, Rift }

public enum HeldLook { None, Rifle, Staff, Cannon, Orb }

/// <summary>One weapon. Add an object with this component under "Weapons" to add a new one; the object's name is its name.</summary>
[ComponentInfo("WeaponDefinition", Category = "Crimson Circle", Description = "One weapon of the game. Copy a weapon object and change its numbers to make a new weapon.")]
public sealed class WeaponDefinition : Component
{
    [Property("What it does, shown when choosing an upgrade.")] public string Description { get; set; } = "";
    [Property("Kind of damage. Fire burns, Ice slows, Lightning jumps, Blood heals, Poison lasts, Shadow weakens.")] public DamageType Element { get; set; }
    [Property("How it attacks.")] public AttackPattern Pattern { get; set; }
    [Property("On: fires at the mouse while the button is held. Off: works by itself.")] public bool Aimed { get; set; } = true;
    [Property("Damage of one hit.", Min = 0, Max = 100000)] public float Damage { get; set; } = 10;
    [Property("Seconds between attacks.", Min = 0.02, Max = 120)] public float Cooldown { get; set; } = 0.5f;
    [Property("Projectile speed in units per second. For orbiting weapons: turns per second.", Min = 0, Max = 100)] public float Speed { get; set; } = 18;
    [Property("How far it reaches, in units.", Min = 0.1, Max = 100)] public float Range { get; set; } = 14;
    [Property("Projectiles, strikes, jumps or orbiting objects per attack.", Min = 1, Max = 60)] public int Count { get; set; } = 1;
    [Property("Angle over which the projectiles are spread, in degrees.", Min = 0, Max = 360)] public float Spread { get; set; } = 8;
    [Property("Random inaccuracy in degrees.", Min = 0, Max = 90)] public float Scatter { get; set; } = 2;
    [Property("Half the width of a projectile, strike, beam or orbiting object.", Min = 0.02, Max = 20)] public float Area { get; set; } = 0.16f;
    [Property("Enemies a projectile passes through.", Min = 0, Max = 1000)] public int Pierce { get; set; }
    [Property("Times a projectile bounces off walls.", Min = 0, Max = 100)] public int Bounce { get; set; }
    [Property("How fast projectiles turn toward enemies.", Min = 0, Max = 60)] public float Homing { get; set; }
    [Property("Radius of the explosion on impact. 0 = none.", Min = 0, Max = 20)] public float Explosion { get; set; }
    [Property("Enemies that lightning jumps to from the one hit.", Min = 0, Max = 20)] public int Jumps { get; set; }
    [Property("Pulls enemies in.", Min = 0, Max = 500)] public float Pull { get; set; }
    [Property("Seconds that a rift stays.", Min = 0, Max = 60)] public float Duration { get; set; } = 3;
    [Property("Chance of a critical hit, 0 to 1.", Min = 0, Max = 1)] public float CritChance { get; set; } = 0.06f;
    [Property("Damage factor of critical hits.", Min = 1, Max = 20)] public float CritPower { get; set; } = 2;
    [Property("How strongly it pushes enemies away.", Min = 0, Max = 100)] public float Knockback { get; set; } = 4;
    [Property("Strength of its burn, slow, poison or healing.", Min = 0, Max = 20)] public float Status { get; set; } = 1;
    [Property("Highest level.", Min = 1, Max = 50)] public int MaxLevel { get; set; } = 8;
    [Property("Extra damage per level. 0.2 = 20 %.", Min = 0, Max = 5)] public float DamagePerLevel { get; set; } = 0.22f;
    [Property("One more projectile every so many levels. 0 = never.", Min = 0, Max = 50)] public int CountEveryLevels { get; set; } = 3;
    [Property("Cooldown saved per level. 0.05 = 5 %.", Min = 0, Max = 0.5)] public float FasterPerLevel { get; set; } = 0.04f;
    [Property("Extra size per level.", Min = 0, Max = 2)] public float AreaPerLevel { get; set; } = 0.04f;
    [Property("How rarely it is offered.")] public Rarity Rarity { get; set; }
    [Property("Can be chosen before a run.")] public bool Starter { get; set; }
    [Property("Only exists as the result of an evolution.")] public bool Evolved { get; set; }
    [Property("Color of the weapon and its effects.")] public Color Color { get; set; } = Ink.Crimson;
    [Property("Look of its projectiles.")] public ShotLook Look { get; set; }
    [Property("What the hands hold while this is the main weapon.")] public HeldLook Held { get; set; }
    [Property("Symbol in menus.")] public Shape Icon { get; set; } = Shape.Drop;
    [Property("Effect behind projectiles (an object with a Particle System).")] public string Trail { get; set; } = "";
    [Property("Effect of explosions and strikes.")] public string ImpactEffect { get; set; } = "";
    [Property("Sound: shot, magic, fire, zap or void.")] public string Sound { get; set; } = "shot";

    public string Name => GameObject?.Name ?? "Weapon";
}

/// <summary>One passive upgrade, or a permanent one that is bought on the title screen.</summary>
[ComponentInfo("UpgradeDefinition", Category = "Crimson Circle", Description = "One upgrade that can be chosen when the player reaches a new level. With a price it is permanent and sold on the title screen instead.")]
public sealed class UpgradeDefinition : Component
{
    [Property("What it does.")] public string Description { get; set; } = "";
    [Property("The value it changes.")] public Stat Stat { get; set; }
    [Property("Change per level. Percentages as fractions: 0.1 = 10 %.", Min = 0, Max = 1000)] public float Amount { get; set; } = 0.1f;
    [Property("Highest level.", Min = 1, Max = 50)] public int MaxLevel { get; set; } = 5;
    [Property("How rarely it is offered.")] public Rarity Rarity { get; set; }
    [Property("Symbol in menus.")] public Shape Icon { get; set; } = Shape.Diamond;
    [Property("Color in menus.")] public Color Color { get; set; } = Ink.Gold;
    [Property("Blood shards for the first level. 0 = not permanent.", Min = 0, Max = 100000)] public int Price { get; set; }

    public string Name => GameObject?.Name ?? "Upgrade";
    public int PriceOf(int nextLevel) => Price * nextLevel;
}

/// <summary>Weapon + upgrade = a stronger weapon. Add an object with this component to add an evolution; no code is needed.</summary>
[ComponentInfo("EvolutionDefinition", Category = "Crimson Circle", Description = "A weapon that becomes another one when the player also has a certain upgrade.")]
public sealed class EvolutionDefinition : Component
{
    [Property("Name of the weapon that changes.")] public string Weapon { get; set; } = "";
    [Property("Level the weapon needs.", Min = 1, Max = 50)] public int WeaponLevel { get; set; } = 5;
    [Property("Name of the upgrade that is needed.")] public string Upgrade { get; set; } = "";
    [Property("Level the upgrade needs.", Min = 1, Max = 50)] public int UpgradeLevel { get; set; } = 2;
    [Property("Name of the new weapon.")] public string Result { get; set; } = "";
}
