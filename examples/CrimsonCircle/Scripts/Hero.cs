using Tessera.Gameplay;
using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>
/// The player: one circle with two small hands that always point at the mouse. Walking is the engine's TopDownController2D;
/// this adds map collision, aiming, dash, special attack, health and the drawing.
/// </summary>
[ComponentInfo("Hero", Category = "Crimson Circle", Description = "The player. Walks with a TopDownController2D on the same object and aims at the mouse.")]
public sealed class Hero : GamePart, ISpriteSource2D
{
    [Property("Half the width of the body.", Min = 0.1, Max = 3)] public float Radius { get; set; } = 0.42f;
    [Property("Color of body and hands.")] public Color Color { get; set; } = Ink.Skin;
    [Property("Health at the start.", Min = 1, Max = 100000)] public float StartHealth { get; set; } = 100;
    [Property("Walking speed before upgrades.", Min = 0, Max = 50)] public float WalkSpeed { get; set; } = 5.4f;
    [Property("Distance from which experience flies to the player.", Min = 0, Max = 50)] public float StartPickupRange { get; set; } = 2.3f;
    [Property("Seconds without damage after a hit.", Min = 0, Max = 5)] public float SafeAfterHit { get; set; } = 0.3f;
    [Property("Speed while dashing.", Min = 0, Max = 100)] public float DashSpeed { get; set; } = 19;
    [Property("Seconds a dash takes. Nothing hurts during it.", Min = 0.02, Max = 2)] public float DashTime { get; set; } = 0.17f;
    [Property("Seconds until the next dash.", Min = 0, Max = 60)] public float DashCooldown { get; set; } = 1.7f;
    [Property("Damage of the special attack (E).", Min = 0, Max = 100000)] public float SpecialDamage { get; set; } = 45;
    [Property("Radius of the special attack.", Min = 0, Max = 50)] public float SpecialRadius { get; set; } = 6;
    [Property("Seconds until the next special attack.", Min = 0, Max = 600)] public float SpecialCooldown { get; set; } = 13;
    [Property("Damage of a punch, when the weapon is put away (key 1).", Min = 0, Max = 10000)] public float PunchDamage { get; set; } = 16;

    private readonly float[] _bonus = new float[Enum.GetValues<Stat>().Length];
    private Dice _dice = new(5);
    private Vector2 _last, _dash;
    private float _dashing, _safe, _kick, _hurt, _punch, _punchWait, _regen;
    private bool _left;
    private TopDownController2D? _walk;

    public float Health { get; set; } = 100;
    public float MaxHealth => StartHealth + Get(Stat.MaxHealth);
    public float PickupRange => StartPickupRange * (1 + Get(Stat.PickupRange));
    public float DashWait { get; private set; }
    public float SpecialWait { get; private set; }
    public bool HandsOnly { get; private set; }
    public Vector2 AimDirection { get; private set; } = Vector2.UnitX;
    public Vector2 MouseWorld { get; private set; }
    public Vector2 Velocity => _walk?.Velocity ?? default;
    public bool IsDashing => _dashing > 0;
    /// <summary>True while the fire button is held and a weapon is in the hands.</summary>
    public bool Firing { get; private set; }

    public Vector2 Position
    {
        get => GameObject?.Transform is { } t ? new Vector2(t.Position.X, t.Position.Y) : default;
        set { if (GameObject?.Transform is { } t) t.Position = new Vector3(value, t.Position.Z); _last = value; }
    }

    private float Length => World.Arsenal.Main?.Kind.Held switch { HeldLook.Rifle => 1.25f, HeldLook.Staff => 1.2f, HeldLook.Cannon => 1.05f, _ => 0.8f };
    /// <summary>Where projectiles start: the end of the weapon, on the line from the body to the mouse.</summary>
    public Vector2 Muzzle
    {
        get
        {
            var tip = Position + AimDirection * Length;
            return World.Map.Data.At(tip) == Ground.Wall ? Position : tip;
        }
    }

    /// <summary>The sum of all upgrades for a value.</summary>
    public float Get(Stat stat) => _bonus[(int)stat];

    public void Recalculate()
    {
        float before = MaxHealth;
        Array.Clear(_bonus);
        foreach (var p in World.Arsenal.Passives) _bonus[(int)p.Kind.Stat] += p.Kind.Amount * p.Level;
        foreach (var p in World.Arsenal.Perks) _bonus[(int)p.Stat] += p.Amount * World.Run.Progress.LevelOf(p.Name);
        if (MaxHealth > before) Health += MaxHealth - before;
        Health = MathF.Min(Health, MaxHealth);
        if (_walk is not null) _walk.Speed = WalkSpeed * (1 + Get(Stat.MoveSpeed));
    }

    public override void OnStart()
    {
        _walk = GameObject?.GetComponent<TopDownController2D>();
        _last = Position;
    }

    public override void Clear()
    {
        Position = World.Map.Data.Start;
        _dashing = _safe = _kick = _hurt = _punch = _regen = DashWait = SpecialWait = 0;
        HandsOnly = Firing = false;
        Recalculate();
        Health = MaxHealth;
    }

    public void Heal(float amount) { if (Health > 0) Health = MathF.Min(MaxHealth, Health + MathF.Max(0, amount)); }

    /// <summary>Takes damage and returns how much it really was.</summary>
    public float Hurt(float damage, Vector2 from)
    {
        if (damage <= 0 || _safe > 0 || _dashing > 0 || Health <= 0 || !World.Run.IsPlaying) return 0;
        float real = damage * 25 / (25 + MathF.Max(0, Get(Stat.Armor)));
        Health = MathF.Max(0, Health - real);
        if (from != Vector2.Zero) _safe = SafeAfterHit;
        _hurt = 0.25f;
        World.Run.Stats.DamageTaken += real;
        World.Camera.Shake(MathF.Min(0.6f, 0.25f + real / MaxHealth));
        World.Fx.Play("Blood Drops", Position, Aim.Unit(from, Vector2.UnitY), 9);
        World.Decals.Splat(Position + Aim.Unit(from) * 0.5f, 1.3f, Ink.Blood, _dice.Float() * 6);
        World.Sounds.Play("hurt", 0.7f, 0.1f);
        if (Health <= 0)
        {
            World.Fx.Play("Blood Burst", Position, Vector2.UnitY, 60, 1.6f);
            World.Run.HeroDied();
        }
        return real;
    }

    /// <summary>Pushes the weapon back for a moment, like every shot does.</summary>
    public void Kick(float power) => _kick = MathF.Max(_kick, 0.35f + 0.65f * power);

    protected override void Tick(float dt)
    {
        var input = Game!.Input;
        var map = World.Map.Data;
        // The controller has moved the object already; here it is stopped by walls, and a dash is added.
        var step = Position - _last;
        DashWait -= dt; SpecialWait -= dt; _safe -= dt; _hurt -= dt;
        _kick = MathF.Max(0, _kick - dt * 9);
        _punch = MathF.Max(0, _punch - dt * 7);
        if (input.WasActionPressed("Dash") && DashWait <= 0)
        {
            _dash = Aim.Unit(_walk?.MoveInput ?? default, AimDirection);
            (_dashing, DashWait) = (DashTime, DashCooldown * (1 - MathF.Min(0.6f, Get(Stat.Cooldown))));
            World.Sounds.Play("dash", 0.6f);
        }
        if (_dashing > 0)
        {
            _dashing -= dt;
            step = _dash * DashSpeed * dt;
            World.Fx.Play("Smoke", _last, -_dash, 1);
        }
        Position = map.Move(_last, step, Radius);

        MouseWorld = Game.ScreenToWorld(GameObject!.Scene!, input.MousePosition);
        AimDirection = Aim.Unit(MouseWorld - Position, AimDirection);

        if (input.WasActionPressed("Fists")) HandsOnly = true;
        if (input.WasActionPressed("Weapon")) HandsOnly = false;
        bool held = input.IsActionDown("Fire");
        bool punches = HandsOnly || World.Arsenal.Main is null;
        Firing = held && !punches;
        _punchWait -= dt;
        if (held && punches && _punchWait <= 0) Punch();
        if (input.WasActionPressed("Special") && SpecialWait <= 0) Special();

        _regen += Get(Stat.Regeneration) * dt;
        if (_regen >= 1) { Heal(_regen); _regen = 0; }
        if (map.At(Position) == Ground.Hazard) Scald(dt);
    }

    private float _scald;
    private void Scald(float dt)
    {
        _scald -= dt;
        if (_scald > 0) return;
        _scald = 0.4f;
        World.Fx.Play("Poison Bubbles", Position, Vector2.UnitY, 4);
        Hurt(World.Map.HazardDamage * 0.4f, Vector2.Zero);
    }

    private void Punch()
    {
        _left = _dice.Chance(0.5f); // left or right by chance
        (_punch, _punchWait) = (1, 0.24f / (1 + Get(Stat.AttackSpeed)));
        Span<int> found = stackalloc int[16];
        int n = World.Swarm.Find(Position + AimDirection * 0.95f, 0.6f, found);
        for (int i = 0; i < n; i++) World.Swarm.Strike(found[i], new Blow(PunchDamage * (1 + Get(Stat.Damage)), DamageType.Physical, 9, 0.1f + Get(Stat.CritChance)), AimDirection);
        World.Sounds.Play("dash", 0.25f, 0.1f);
    }

    private void Special()
    {
        SpecialWait = SpecialCooldown * (1 - MathF.Min(0.6f, Get(Stat.Cooldown)));
        float radius = SpecialRadius * (1 + Get(Stat.Area));
        World.Zones.Add(new Zone { Kind = ZoneKind.Nova, Position = Position, Radius = radius, Life = 0.4f, Color = Ink.Crimson, Blow = new Blow(SpecialDamage * (1 + Get(Stat.Damage) + Get(Stat.BloodPower)), DamageType.Blood, 22, Status: 2) });
        World.Shots.ClearHostile(Position, radius);
        World.Fx.Play("Blood Burst", Position, Vector2.UnitY, 50, 2);
        World.Fx.Play("Arcane Sparks", Position, Vector2.UnitY, 20, 2);
        World.Camera.Shake(0.5f);
        World.Sounds.Play("void", 0.9f);
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null || World.Run.State == RunState.Title) return;
        var b = new Brush(queue, 7);
        var at = Position;
        var (way, side) = (AimDirection, Aim.Side(AimDirection));
        float r = Radius, line = r * 0.17f;
        var color = _hurt > 0.12f ? Ink.Crimson : Color;
        if (Health <= 0) { b.Draw(Shape.BigSplat, at, 2.6f, 1, Ink.Blood); return; }
        // A light ring and a pointer, so the player is easy to find in a crowd and it is clear where the aim goes.
        b.Draw(Shape.Ring, at, r * 3.3f, 0, Ink.Bone.Fade(0.55f));
        b.Outlined(Shape.Triangle, at + way * r * 1.95f + way * (HandsOnly ? 0 : 0.55f), r * 0.42f, Aim.Angle(way), Ink.Bone, 0.04f);
        new Brush(queue, 4).Draw(Shape.SmallGlow, at + new Vector2(0.05f, -0.14f), r * 2.9f, 0, Ink.Black.Fade(0.35f));
        if (_dashing > 0) for (int i = 3; i > 0; i--) b.Body(at - _dash * i * 0.5f, r * (1 - i * 0.1f), color.Fade(0.3f / i), line);

        var main = HandsOnly ? null : World.Arsenal.Main;
        float back = _kick * 0.16f; // recoil: the weapon jumps back and returns
        if (main is null)
        {
            // Hands in front; a punch throws one of them forward.
            float bob = MathF.Sin((float)Game.Time.Time * 3) * 0.015f;
            b.Body(at, r, color, line);
            b.Body(at + way * (r * 0.98f + bob + (_left ? _punch * 0.55f : 0)) + side * r * (0.62f - (_left ? _punch * 0.45f : 0)), r * 0.37f, color, line * 0.85f);
            b.Body(at + way * (r * 0.98f + bob + (!_left ? _punch * 0.55f : 0)) - side * r * (0.62f - (!_left ? _punch * 0.45f : 0)), r * 0.37f, color, line * 0.85f);
        }
        else
        {
            var k = main.Kind;
            var grip = at + way * (r * 0.75f - back);
            var tip = at + way * (Length - back);
            switch (k.Held)
            {
                case HeldLook.Staff:
                    b.OutlinedLine(grip - way * 0.15f, tip - way * 0.1f, 0.09f, Color.Parse("#6B4A34"));
                    b.Draw(Shape.SmallGlow, tip, 0.9f, 0, k.Color.Fade(0.6f));
                    b.Outlined(Shape.Diamond, tip, 0.34f, Aim.Angle(way), k.Color, 0.055f);
                    break;
                case HeldLook.Cannon:
                    b.OutlinedLine(grip, tip - way * 0.1f, 0.26f, Color.Parse("#4A4E5C"));
                    b.OutlinedLine(tip - way * 0.16f, tip, 0.34f, k.Color);
                    break;
                case HeldLook.Orb:
                    b.Draw(Shape.SmallGlow, tip, 1.1f, 0, k.Color.Fade(0.6f));
                    b.Body(tip - way * 0.1f, 0.19f, k.Color, 0.05f);
                    break;
                default: // a long gun: thin barrel, thicker stock
                    b.OutlinedLine(grip + way * 0.4f, tip, 0.05f, Color.Parse("#3A3F4D"));
                    b.OutlinedLine(grip, grip + way * 0.55f, 0.13f, Color.Parse("#7A4630"));
                    b.Line(grip + way * 0.1f, grip + way * 0.45f, 0.045f, k.Color);
                    break;
            }
            b.Body(at, r, color, line);
            b.Body(grip + way * 0.06f - side * 0.07f, r * 0.35f, color, line * 0.85f);
            b.Body(grip + way * (k.Held == HeldLook.Orb ? 0.06f : 0.42f) + side * (k.Held == HeldLook.Orb ? 0.32f : 0.1f), r * 0.35f, color, line * 0.85f);
        }
        if (World.Run.State != RunState.Playing) return;
        var aim = new Brush(queue, 30);
        aim.Draw(Shape.SmallRing, MouseWorld, 0.62f, 0, Ink.Black.Fade(0.8f));
        aim.Draw(Shape.SmallRing, MouseWorld, 0.52f, 0, Ink.White);
        aim.Draw(Shape.Dot, MouseWorld, 0.12f, 0, Ink.White);
    }
}
