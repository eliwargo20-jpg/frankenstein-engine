using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>Blast: warns, then hits once. Pool: hurts over time. Nova: a ring that grows. Rift: pulls in and hurts. Beam: a line that shows for a moment.</summary>
public enum ZoneKind { Blast, Pool, Nova, Rift, Beam }

public struct Zone
{
    public ZoneKind Kind;
    public Vector2 Position, End;
    public float Radius, Delay, Life, Age, Damage, Every, Tick, Pull;
    public bool Hostile, Falls, Follow, Done;
    public DamageType Type;
    public Blow Blow;
    public Color Color;
    public string? Effect;
}

/// <summary>Everything that hurts in an area instead of by touching: explosions, rings, pools, rifts, beams and lightning.</summary>
[ComponentInfo("Zones", Category = "Crimson Circle", Description = "Explosions, rings, pools, rifts, beams and lightning of the player and the enemies.")]
public sealed class Zones : GamePart, ISpriteSource2D
{
    private struct Arc { public Vector2 A, B; public float Age, Life, Seed, Width; public Color Color; }

    private readonly Zone[] _all = new Zone[160];
    private readonly Arc[] _arcs = new Arc[160];
    private int _nextArc;
    private Dice _dice = new(7);

    public int Count { get; private set; }

    public override void Clear() { Count = 0; Array.Clear(_arcs); }

    public void Add(Zone zone)
    {
        if (Count == _all.Length) return;
        if (zone.Every <= 0) zone.Every = 0.35f;
        _all[Count++] = zone;
    }

    /// <summary>An explosion right now.</summary>
    public void Explode(Vector2 at, float radius, Blow blow, Color color, string? effect = null)
    {
        Span<int> found = stackalloc int[200];
        int n = World.Swarm.Find(at, radius, found);
        for (int i = 0; i < n; i++) World.Swarm.Strike(found[i], blow, Aim.Unit(World.Swarm[found[i]].Position - at));
        Show(at, radius, color, effect ?? "Explosion");
    }

    private void Show(Vector2 at, float radius, Color color, string effect)
    {
        World.Fx.Play(effect, at, Vector2.UnitY, (int)(8 + radius * 8), radius);
        World.Fx.Play("Smoke", at, Vector2.UnitY, (int)(2 + radius * 2), radius);
        World.Decals.Ring(at, radius * 2.1f, color, 0.3f);
        World.Decals.Flash(at, radius * 2.4f, color);
        World.Camera.Shake(MathF.Min(0.45f, radius * 0.07f));
        World.Sounds.Play("explode", MathF.Min(0.8f, 0.25f + radius * 0.12f), 0.07f);
    }

    /// <summary>Lightning that jumps from enemy to enemy. Returns how many were hit.</summary>
    public int Chain(Vector2 from, int skipId, int jumps, float range, Blow blow)
    {
        Span<int> hit = stackalloc int[24];
        int known = 1, done = 0;
        hit[0] = skipId;
        for (int i = 0; i < Math.Min(jumps, 22); i++)
        {
            int target = World.Swarm.Nearest(from, range, hit[..known]);
            if (target < 0) break;
            var at = World.Swarm[target].Position;
            hit[known++] = World.Swarm[target].Id;
            AddArc(from, at, Ink.Of(blow.Type));
            World.Swarm.Strike(target, blow, Aim.Unit(at - from));
            blow = blow with { Damage = blow.Damage * 0.9f };
            from = at;
            done++;
        }
        return done;
    }

    public void AddArc(Vector2 a, Vector2 b, Color color, float width = 0.1f, float life = 0.16f)
    {
        _arcs[_nextArc] = new Arc { A = a, B = b, Color = color, Life = life, Seed = _dice.Float() * 100, Width = width };
        _nextArc = (_nextArc + 1) % _arcs.Length;
    }

    protected override void Tick(float dt)
    {
        for (int i = 0; i < _arcs.Length; i++) _arcs[i].Age += dt;
        Span<int> found = stackalloc int[200];
        int count = Count;
        for (int i = 0; i < count; i++) Advance(ref _all[i], dt, found);
        int kept = 0;
        for (int i = 0; i < Count; i++) if (!_all[i].Done) { if (kept != i) _all[kept] = _all[i]; kept++; }
        Count = kept;
    }

    private void Advance(ref Zone z, float dt, Span<int> found)
    {
        var (swarm, hero) = (World.Swarm, World.Hero);
        float before = z.Age;
        z.Age += dt;
        if (z.Follow) z.Position = hero.Position;
        switch (z.Kind)
        {
            case ZoneKind.Blast:
                if (z.Age < z.Delay) return;
                z.Done = true;
                if (!z.Hostile) { Explode(z.Position, z.Radius, z.Blow, z.Color, z.Effect); return; }
                Show(z.Position, z.Radius, z.Color, z.Effect ?? "Explosion");
                if (Vector2.Distance(hero.Position, z.Position) < z.Radius + hero.Radius * 0.5f) hero.Hurt(z.Damage, Aim.Unit(hero.Position - z.Position));
                return;
            case ZoneKind.Nova:
            {
                float outer = z.Radius * Math.Clamp(z.Age / z.Life, 0, 1), inner = z.Radius * Math.Clamp(before / z.Life, 0, 1);
                z.Done = z.Age >= z.Life;
                if (z.Hostile)
                {
                    float far = Vector2.Distance(hero.Position, z.Position);
                    if (far >= inner - hero.Radius && far < outer + hero.Radius * 0.3f) hero.Hurt(z.Damage, Aim.Unit(hero.Position - z.Position));
                    return;
                }
                int n = swarm.Find(z.Position, outer, found);
                for (int k = 0; k < n; k++)
                {
                    float far = Vector2.Distance(swarm[found[k]].Position, z.Position) - swarm[found[k]].Radius;
                    if (far > inner || before == 0) swarm.Strike(found[k], z.Blow, Aim.Unit(swarm[found[k]].Position - z.Position));
                }
                return;
            }
            case ZoneKind.Beam:
                z.Done = z.Age >= z.Life;
                return;
            default:
                z.Done = z.Age >= z.Life;
                if (z.Pull > 0) swarm.Pull(z.Position, z.Radius * 1.6f, z.Pull * dt);
                z.Tick -= dt;
                if (z.Tick <= 0)
                {
                    z.Tick += z.Every;
                    World.Fx.Play(z.Effect ?? (z.Type == DamageType.Poison ? "Poison Bubbles" : "Shadow Wisps"), z.Position, Vector2.UnitY, 3, z.Radius);
                    if (z.Hostile) { if (Vector2.Distance(hero.Position, z.Position) < z.Radius) hero.Hurt(z.Damage * z.Every, Vector2.Zero); }
                    else
                    {
                        int n = swarm.Find(z.Position, z.Radius, found);
                        for (int k = 0; k < n; k++) swarm.Strike(found[k], z.Blow, Vector2.Zero, true);
                    }
                }
                if (z.Done && z.Kind == ZoneKind.Rift && !z.Hostile) Explode(z.Position, z.Radius, z.Blow with { Damage = z.Blow.Damage * 2.5f }, z.Color, "Arcane Sparks");
                return;
        }
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null) return;
        var ground = new Brush(queue, 2);
        for (int i = 0; i < Count; i++)
        {
            ref var z = ref _all[i];
            if (z.Kind is ZoneKind.Nova or ZoneKind.Beam || ground.Hidden(z.Position, z.Radius * 2 + 1)) continue;
            float fade = Math.Clamp(MathF.Min(z.Age * 5, (z.Life - z.Age) * 3), 0, 1);
            switch (z.Kind)
            {
                case ZoneKind.Blast:
                    float ready = Math.Clamp(z.Age / MathF.Max(0.01f, z.Delay), 0, 1);
                    var warn = z.Hostile ? Ink.Crimson : z.Color;
                    ground.Draw(Shape.Disc, z.Position, z.Radius * 2, 0, warn.Fade(z.Hostile ? 0.25f : 0.12f));
                    ground.Draw(Shape.Disc, z.Position, z.Radius * 2 * ready, 0, warn.Fade(z.Hostile ? 0.4f : 0.2f));
                    ground.Draw(Shape.Ring, z.Position, z.Radius * 2.06f, 0, Ink.Black.Fade(z.Hostile ? 0.8f : 0.4f));
                    break;
                case ZoneKind.Pool:
                    ground.Draw(Shape.BigSplat, z.Position, z.Radius * 2.7f, z.Position.X, Ink.Black.Fade(0.75f * fade));
                    ground.Draw(Shape.BigSplat, z.Position, z.Radius * 2.45f, z.Position.X, z.Color.Fade(0.8f * fade));
                    break;
                case ZoneKind.Rift:
                    ground.Draw(Shape.Disc, z.Position, z.Radius * 2 * fade, 0, Ink.Black.Fade(0.8f));
                    ground.Draw(Shape.RuneWheel, z.Position, z.Radius * 2.4f * fade, z.Age * 2.5f, z.Color);
                    ground.Draw(Shape.RuneStar, z.Position, z.Radius * 1.5f * fade, -z.Age * 4, z.Color.Fade(0.8f));
                    break;
            }
        }
        var top = new Brush(queue, 9);
        for (int i = 0; i < Count; i++)
        {
            ref var z = ref _all[i];
            if (z.Kind == ZoneKind.Nova)
            {
                float part = Math.Clamp(z.Age / z.Life, 0, 1);
                top.Draw(Shape.ThickRing, z.Position, z.Radius * 2.1f * part + 0.2f, 0, Ink.Black.Fade(0.6f * (1 - part * part)));
                top.Draw(Shape.Ring, z.Position, z.Radius * 2.1f * part + 0.12f, 0, z.Color.Fade(1.3f * (1 - part * part)));
                top.Draw(Shape.Halo, z.Position, z.Radius * 2.2f * part, 0, z.Color.Fade(0.5f * (1 - part)));
            }
            else if (z.Kind == ZoneKind.Beam)
            {
                float left = 1 - Math.Clamp(z.Age / z.Life, 0, 1);
                top.Line(z.Position, z.End, z.Radius * 2 * left + 0.1f, Ink.Black.Fade(0.75f * left));
                top.Line(z.Position, z.End, z.Radius * 1.5f * left, z.Color);
                top.Line(z.Position, z.End, z.Radius * 0.6f * left, Ink.White);
            }
            else if (z is { Kind: ZoneKind.Blast, Falls: true })
            {
                float left = 1 - Math.Clamp(z.Age / z.Delay, 0, 1);
                var at = z.Position + new Vector2(left * 4, left * 11);
                float size = z.Blow.Type == DamageType.Blood ? 0.22f : 0.5f;
                top.Tracer(at + new Vector2(0.7f, 2), at, size, z.Color);
                top.Body(at, size, z.Color);
            }
        }
        for (int i = 0; i < _arcs.Length; i++)
        {
            ref var a = ref _arcs[i];
            if (a.Life <= 0 || a.Age > a.Life) continue;
            var d = a.B - a.A;
            var side = Aim.Side(Aim.Unit(d));
            int parts = Math.Clamp((int)(d.Length() * 1.6f), 2, 12);
            var last = a.A;
            for (int k = 1; k <= parts; k++)
            {
                var p = a.A + d * k / parts;
                if (k < parts) p += side * MathF.Sin(a.Seed * 7.7f + k * 12.9f + MathF.Floor(a.Age * 40) * 3) * 0.28f;
                top.Line(last, p, a.Width * 2.4f, Ink.Black.Fade(0.5f));
                top.Line(last, p, a.Width, Ink.Mix(a.Color, Ink.White, 0.4f).Fade(1 - a.Age / a.Life * 0.5f));
                last = p;
            }
        }
    }
}
