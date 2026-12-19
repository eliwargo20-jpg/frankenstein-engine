namespace CrimsonCircle;

public enum EnemyMove { Chase, KeepDistance, Circle }
public enum EnemyAttack { None, Shoot, Charge, Teleport, Summon, Explode, DropHazard }
public enum BossStyle { None, Sovereign, HollowStar }

/// <summary>One kind of enemy. Add an object with this component under "Enemies" to add a new one to the game.</summary>
[ComponentInfo("EnemyDefinition", Category = "Crimson Circle", Description = "One kind of enemy: how it looks, moves and attacks. The object's name is the enemy's name. Copy an enemy object to make a new kind.")]
public sealed class EnemyDefinition : Component
{
    [Property("Hit points.", Min = 1, Max = 1000000)] public float Health { get; set; } = 20;
    [Property("Units per second.", Min = 0, Max = 30)] public float Speed { get; set; } = 3;
    [Property("Damage when it touches the player.", Min = 0, Max = 1000)] public float Damage { get; set; } = 8;
    [Property("Half its width, in units.", Min = 0.1, Max = 5)] public float Radius { get; set; } = 0.42f;
    [Property("Body color.")] public Color Color { get; set; } = Ink.Crimson;
    [Property("Shape of the body.")] public Shape Body { get; set; } = Shape.Disc;
    [Property("Two small hands in front, like the player.")] public bool Hands { get; set; } = true;
    [Property("Starts hunting the player within this distance.", Min = 0, Max = 500)] public float AggroRange { get; set; } = 80;
    [Property("Distance for its special attack, and the distance kept by enemies that keep away or circle.", Min = 0, Max = 100)] public float AttackRange { get; set; } = 8;
    [Property("How often it is chosen compared with others. 0 = only by name.", Min = 0, Max = 100)] public float SpawnWeight { get; set; } = 1;
    [Property("Appears from this minute on.", Min = 0, Max = 60)] public float FromMinute { get; set; }
    [Property("How many appear together.", Min = 1, Max = 30)] public int GroupSize { get; set; } = 1;
    [Property("Experience it leaves behind.", Min = 0, Max = 10000)] public int Experience { get; set; } = 1;
    [Property("Chase: straight at the player. KeepDistance: stays at its attack range. Circle: runs around the player.")] public EnemyMove Move { get; set; }
    [Property("Its special attack.")] public EnemyAttack Attack { get; set; }
    [Property("Seconds between special attacks.", Min = 0.2, Max = 60)] public float AttackEvery { get; set; } = 2.5f;
    [Property("Seconds of warning before the attack.", Min = 0, Max = 5)] public float Windup { get; set; } = 0.45f;
    [Property("Shots, or summoned enemies.", Min = 1, Max = 60)] public int AttackCount { get; set; } = 1;
    [Property("Damage of shots, explosions and pools.", Min = 0, Max = 1000)] public float AttackDamage { get; set; } = 8;
    [Property("Speed of shots and charges.", Min = 0, Max = 60)] public float AttackSpeed { get; set; } = 7;
    [Property("Name of the enemy it summons.")] public string Summons { get; set; } = "";
    [Property("A shield blocks most damage from the front.")] public bool Shield { get; set; }
    [Property("Allies within this distance take less damage. 0 = none.", Min = 0, Max = 20)] public float GuardRadius { get; set; }
    [Property("Part of the damage it deals that heals it.", Min = 0, Max = 20)] public float Leech { get; set; }
    [Property("Runs away below this part of its health.", Min = 0, Max = 1)] public float FleeBelow { get; set; }
    [Property("Floats over walls and pools.")] public bool Floating { get; set; }
    [Property("0 is pushed around freely, 1 cannot be pushed.", Min = 0, Max = 1)] public float Weight { get; set; }
    [Property("Makes it a boss with several phases.")] public BossStyle Boss { get; set; }
    [Property("Effect when it is hit (an object under Effects).")] public string HitEffect { get; set; } = "Blood Drops";
    [Property("Effect when it dies (an object under Effects).")] public string DeathEffect { get; set; } = "Blood Burst";

    public string Name => GameObject?.Name ?? "Enemy";
}
