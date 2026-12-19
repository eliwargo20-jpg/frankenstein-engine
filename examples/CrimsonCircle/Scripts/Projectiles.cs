using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>What one attack does to whatever it touches.</summary>
public readonly record struct Blow(float Damage, DamageType Type, float Knockback = 0, float CritChance = 0, float CritPower = 2, float Status = 1, int Weapon = -1);

public enum ShotLook { Tracer, Orb, Dart, Flame, Crescent, Bolt }

public struct Shot
{
    public Vector2 Position, Previous, Velocity;
    public float Life, Age, Radius, Homing, Explode, Pull, Rehit;
    public int Pierce, Bounce, Chain;
    public bool Hostile;
    public Blow Blow;
    public ShotLook Look;
    public Color Color;
    public string? Trail, ExplodeEffect;
}

/// <summary>Moves all projectiles. They live in one array that is made once, so shooting creates no garbage.</summary>
[ComponentInfo("Projectiles", Category = "Crimson Circle", Description = "All flying projectiles of the player and the enemies.")]
public sealed class Projectiles : GamePart, ISpriteSource2D
{
    [Property("Most projectiles at the same time.", Min = 20, Max = 4000)] public int MaxProjectiles { get; set; } = 900;
    private const int Memory = 6; // how many enemies a projectile remembers having hit

    private Shot[] _all = [];
    private int[] _hits = [];
    private float _trail;

    public int Count { get; private set; }
    public ReadOnlySpan<Shot> All => _all.AsSpan(0, Count);

    public override void Clear()
    {
        Count = 0;
        if (_all.Length == MaxProjectiles) return;
        _all = new Shot[MaxProjectiles];
        _hits = new int[MaxProjectiles * Memory];
    }

    public void Add(in Shot shot)
    {
        if (Count >= _all.Length) return;
        _all[Count] = shot;
        _all[Count].Previous = shot.Position;
        Array.Clear(_hits, Count * Memory, Memory);
        Count++;
    }

    public void Hostile(Vector2 at, Vector2 velocity, float damage, Color color, float radius = 0.2f, float life = 5, float homing = 0) =>
        Add(new Shot { Position = at, Velocity = velocity, Life = life, Radius = radius, Hostile = true, Homing = homing, Blow = new Blow(damage, DamageType.Physical), Look = ShotLook.Orb, Color = color });

    /// <summary>Removes enemy projectiles in a circle.</summary>
    public int ClearHostile(Vector2 center, float radius)
    {
        int n = 0;
        for (int i = 0; i < Count; i++)
            if (_all[i].Hostile && Vector2.Distance(_all[i].Position, center) < radius) { _all[i].Life = 0; n++; }
        return n;
    }

    protected override void Tick(float dt)
    {
        _trail -= dt;
        bool trail = _trail <= 0;
        if (trail) _trail = 0.035f;
        int kept = 0, count = Count;
        for (int i = 0; i < count; i++)
        {
            if (!(_all[i].Life > 0 && Move(i, dt))) continue;
            if (trail && _all[i].Trail is { } effect) World.Fx.Play(effect, _all[i].Position, -Aim.Unit(_all[i].Velocity), 1);
            Keep(i, kept++);
        }
        for (int i = count; i < Count; i++) Keep(i, kept++); // projectiles added while moving
        Count = kept;
    }

    private void Keep(int from, int to)
    {
        if (from == to) return;
        _all[to] = _all[from];
        Array.Copy(_hits, from * Memory, _hits, to * Memory, Memory);
    }

    private bool Move(int i, float dt)
    {
        ref var s = ref _all[i];
        s.Life -= dt;
        s.Age += dt;
        s.Previous = s.Position;
        var seen = _hits.AsSpan(i * Memory, Memory);
        if (s.Rehit > 0) { s.Rehit -= dt; if (s.Rehit <= 0) seen.Clear(); }
        var map = World.Map.Data;
        if (s.Homing > 0)
        {
            var to = Vector2.Zero;
            if (s.Hostile) to = World.Hero.Position - s.Position;
            else if (World.Swarm.Nearest(s.Position, 9, seen) is >= 0 and var target) to = World.Swarm[target].Position - s.Position;
            if (to != Vector2.Zero) s.Velocity = Aim.Towards(s.Velocity, to, s.Homing * dt) * s.Velocity.Length();
        }
        float distance = s.Velocity.Length() * dt;
        int steps = Math.Clamp((int)MathF.Ceiling(distance / MathF.Max(0.2f, s.Radius)), 1, 24);
        Span<int> found = stackalloc int[16];
        for (int k = 0; k < steps; k++)
        {
            var next = s.Position + s.Velocity * (dt / steps);
            if (map.At(next) == Ground.Wall)
            {
                if (s.Bounce <= 0) { End(ref s, true); return false; }
                s.Bounce--;
                bool x = map.At(new Vector2(next.X, s.Position.Y)) == Ground.Wall, y = map.At(new Vector2(s.Position.X, next.Y)) == Ground.Wall;
                s.Velocity = new Vector2(x || !y ? -s.Velocity.X : s.Velocity.X, y || !x ? -s.Velocity.Y : s.Velocity.Y);
                World.Fx.Play("Sparks", s.Position, Aim.Unit(s.Velocity), 3);
                continue;
            }
            s.Position = next;
            if (s.Hostile)
            {
                var hero = World.Hero;
                if (Vector2.DistanceSquared(hero.Position, next) > (hero.Radius + s.Radius) * (hero.Radius + s.Radius)) continue;
                hero.Hurt(s.Blow.Damage, Aim.Unit(s.Velocity));
                End(ref s, false);
                return false;
            }
            int n = World.Swarm.Find(next, s.Radius, found);
            for (int f = 0; f < n; f++)
            {
                ref var e = ref World.Swarm[found[f]];
                if (e.Dead || seen.Contains(e.Id)) continue;
                int id = e.Id;
                seen[..^1].CopyTo(seen[1..]);
                seen[0] = id;
                if (s.Rehit <= 0) s.Rehit = 0.6f;
                var at = e.Position;
                World.Swarm.Strike(found[f], s.Blow, Aim.Unit(s.Velocity));
                if (s.Chain > 0) World.Zones.Chain(at, id, s.Chain, 5.5f, s.Blow with { Damage = s.Blow.Damage * 0.6f, Knockback = 0 });
                if (s.Pierce-- <= 0) { End(ref s, false); return false; }
            }
            if (s.Pull > 0) World.Swarm.Pull(next, 3.2f, s.Pull * dt / steps);
        }
        if (s.Life <= 0) { End(ref s, false); return false; }
        return true;
    }

    private void End(ref Shot s, bool wall)
    {
        if (s.Explode > 0) World.Zones.Explode(s.Position, s.Explode, s.Blow, s.Color, s.ExplodeEffect);
        else if (wall) World.Fx.Play("Sparks", s.Position, -Aim.Unit(s.Velocity), 4);
        else if (s.Hostile) World.Fx.Play("Smoke", s.Position, Vector2.UnitY, 2);
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null) return;
        var b = new Brush(queue, 8);
        for (int i = 0; i < Count; i++)
        {
            ref var s = ref _all[i];
            if (s.Life <= 0 || b.Hidden(s.Position, 2)) continue;
            var way = Aim.Unit(s.Velocity, Vector2.UnitX);
            float angle = Aim.Angle(way), r = s.Radius;
            switch (s.Look)
            {
                case ShotLook.Tracer: // a light line that fades out behind the shot
                    b.Tracer(s.Position - way * MathF.Min(2.2f, s.Velocity.Length() * MathF.Min(s.Age, 0.09f)), s.Position, r * 0.75f, Ink.Mix(s.Color, Ink.White, 0.55f));
                    b.Draw(Shape.Dot, s.Position, r * 1.6f, 0, s.Color);
                    break;
                case ShotLook.Bolt:
                    b.Tracer(s.Position - way * MathF.Min(2.6f, s.Velocity.Length() * MathF.Min(s.Age, 0.1f)), s.Position, r * 0.9f, s.Color);
                    b.Draw(Shape.Diamond, s.Position, r * 4, r * 2, angle, Ink.White);
                    break;
                case ShotLook.Dart:
                    b.Draw(Shape.Drop, s.Position, r * 4.4f, r * 3.4f, angle, Ink.Black);
                    b.Draw(Shape.Drop, s.Position, r * 3.4f, r * 2.5f, angle, s.Color);
                    break;
                case ShotLook.Crescent:
                    b.Draw(Shape.Crescent, s.Position, r * 2.6f, r * 2.6f, angle, Ink.Black);
                    b.Draw(Shape.Crescent, s.Position, r * 2.35f, r * 2.35f, angle, s.Color);
                    break;
                default:
                    if (!s.Hostile) b.Draw(Shape.SmallGlow, s.Position, r * 5, 0, s.Color.Fade(0.45f));
                    b.Body(s.Position, r, s.Color, MathF.Min(0.06f, r * 0.35f));
                    b.Draw(Shape.Dot, s.Position + new Vector2(-r, r) * 0.25f, r * 0.7f, 0, Ink.White.Fade(0.75f));
                    break;
            }
        }
    }
}
