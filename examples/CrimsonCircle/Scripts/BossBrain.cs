namespace CrimsonCircle;

/// <summary>
/// The two bosses. Both have three phases: at 2/3 and 1/3 of their health they call help and attack faster. Every strong
/// attack is announced by a wind-up, so it can be avoided.
/// </summary>
public static class BossBrain
{
    private const int Burst = 0, Charge = 1, Summon = 2, Hazard = 3, Spiral = 4, Blasts = 5, Jump = 6, Wave = 7;

    private static ReadOnlySpan<int> Plan(BossStyle style, int phase) => (style, phase) switch
    {
        (BossStyle.Sovereign, 0) => [Burst, Charge],
        (BossStyle.Sovereign, 1) => [Burst, Charge, Summon, Hazard],
        (BossStyle.Sovereign, _) => [Charge, Burst, Wave, Charge, Summon, Hazard],
        (_, 0) => [Spiral, Jump],
        (_, 1) => [Spiral, Jump, Blasts, Summon],
        _ => [Jump, Spiral, Blasts, Wave, Jump, Summon],
    };

    /// <summary>Returns where the boss wants to go.</summary>
    public static Vector2 Think(World w, Swarm swarm, int i, float dt, Vector2 straight, float far, ref float pace)
    {
        ref var e = ref swarm[i];
        var kind = e.Kind;
        int phase = e.HealthPart > 0.66f ? 0 : e.HealthPart > 0.33f ? 1 : 2;
        if (phase > e.Phase)
        {
            e.Phase = phase;
            e.Step = 0;
            e.Attack = 1.4f;
            w.Decals.Ring(e.Position, 12, kind.Color, 0.8f);
            w.Fx.Play("Blood Burst", e.Position, Vector2.UnitY, 50, 2.5f);
            w.Camera.Shake(0.8f);
            w.Sounds.Play("boss", 0.9f);
            w.Shots.ClearHostile(e.Position, 60);
            swarm.Summon(kind, e.Position, 3 + phase * 2);
        }
        var plan = Plan(kind.Boss, e.Phase);
        int now = plan[e.Step % plan.Length];

        if (e.Charge > 0)
        {
            e.Charge -= dt;
            if (now == Charge)
            {
                pace = kind.AttackSpeed * 1.7f;
                e.Velocity = e.Goal * pace;
                w.Fx.Play("Smoke", e.Position - e.Goal * e.Radius, -e.Goal, 1);
                if (e.Charge <= 0) { w.Camera.Shake(0.4f); e.Step++; }
                return e.Goal;
            }
            // Spiral: turns slowly while it shoots in all directions.
            pace = 0.4f;
            e.Spin += dt * 1.6f;
            e.Think -= dt * 4;
            if (e.Think <= 0)
            {
                e.Think = 0.5f;
                int arms = 2 + e.Phase;
                for (int k = 0; k < arms; k++) Shoot(w, ref e, Aim.Of(e.Spin * 1.7f + k * MathF.Tau / arms), 0.8f);
            }
            if (e.Charge <= 0) e.Step++;
            return straight;
        }
        if (e.Windup > 0)
        {
            e.Windup -= dt;
            pace *= 0.1f;
            if (e.Windup <= 0) Strike(w, swarm, i, now, straight);
            return straight;
        }
        e.Attack -= dt;
        if (e.Attack <= 0)
        {
            e.Attack = kind.AttackEvery * (1 - 0.22f * e.Phase);
            e.Windup = MathF.Max(0.2f, kind.Windup);
            e.Goal = straight;
        }
        if (e.Sees) return kind.Boss == BossStyle.HollowStar && far < kind.AttackRange ? Aim.Side(straight) * e.Side : straight;
        var way = w.Map.Data.WayFrom(e.Position);
        return way == Vector2.Zero ? straight : way;
    }

    private static void Shoot(World w, ref Enemy e, Vector2 way, float speed = 1) =>
        w.Shots.Hostile(e.Position + way * e.Radius, way * (e.Kind.AttackSpeed * speed), e.Kind.AttackDamage, e.Kind.Color, 0.26f, 6);

    private static void Strike(World w, Swarm swarm, int i, int what, Vector2 straight)
    {
        ref var e = ref swarm[i];
        var kind = e.Kind;
        switch (what)
        {
            case Burst:
                int n = kind.AttackCount + e.Phase * 4;
                for (int k = 0; k < n; k++) Shoot(w, ref e, Aim.Turn(straight, k * MathF.Tau / n));
                w.Sounds.Play("magic", 0.8f);
                break;
            case Charge:
                (e.Goal, e.Facing, e.Charge) = (straight, straight, 0.75f);
                w.Sounds.Play("dash", 1);
                return; // the step ends with the charge
            case Spiral: e.Charge = 2.6f; return;
            case Summon: swarm.Summon(kind, e.Position, 3 + e.Phase * 2); break;
            case Hazard:
                for (int k = 0; k < 3; k++)
                    w.Zones.Add(new Zone { Kind = ZoneKind.Pool, Position = e.Position + Aim.Turn(straight, (k - 1) * 0.9f) * 3.2f, Radius = 1.8f, Life = 7, Damage = kind.AttackDamage * 1.2f, Hostile = true, Type = DamageType.Poison, Color = Ink.Blood });
                break;
            case Blasts:
                for (int k = 0; k < 4 + e.Phase; k++)
                    w.Zones.Add(new Zone { Kind = ZoneKind.Blast, Position = w.Hero.Position + (k == 0 ? Vector2.Zero : Aim.Of(k * 1.3f + e.Spin) * 2.6f), Radius = 1.5f, Delay = 0.95f, Life = 2, Damage = kind.AttackDamage * 1.6f, Hostile = true, Color = kind.Color });
                break;
            case Jump:
                w.Fx.Play("Shadow Wisps", e.Position, Vector2.UnitY, 24, 2);
                swarm.Blink(i, 4.5f, 7);
                w.Fx.Play("Shadow Wisps", swarm[i].Position, Vector2.UnitY, 24, 2);
                w.Decals.Ring(swarm[i].Position, 4, kind.Color, 0.4f);
                for (int k = -1; k <= 1; k++) Shoot(w, ref e, Aim.Turn(Aim.Unit(w.Hero.Position - e.Position), k * 0.25f), 1.2f);
                break;
            case Wave:
                w.Zones.Add(new Zone { Kind = ZoneKind.Nova, Position = e.Position, Radius = 7, Life = 0.9f, Damage = kind.AttackDamage * 1.5f, Hostile = true, Color = kind.Color });
                w.Sounds.Play("void", 0.8f);
                break;
        }
        e.Step++;
    }

    /// <summary>The layers behind the body: turning rings and orbiting shapes, more of them in every phase.</summary>
    public static void PaintBehind(Brush b, ref Enemy e, float r)
    {
        var color = e.Kind.Color;
        b.Draw(Shape.RuneWheel, e.Position, r * 3.6f, e.Spin * 0.5f, color.Fade(0.5f));
        b.Draw(Shape.Spikes, e.Position, r * (2.9f + 0.1f * MathF.Sin(e.Age * 3)), -e.Spin * 0.6f, Ink.Black);
        b.Draw(Shape.Spikes, e.Position, r * 2.65f, -e.Spin * 0.6f, Ink.Mix(color, Ink.Black, 0.45f));
        int orbs = 3 + e.Phase * 2;
        for (int k = 0; k < orbs; k++)
        {
            var at = e.Position + Aim.Of(e.Spin * 1.2f + k * MathF.Tau / orbs) * r * 1.95f;
            if (e.Kind.Boss == BossStyle.HollowStar) b.Outlined(Shape.Diamond, at, r * 0.55f, e.Spin * 2, color, 0.07f);
            else b.Body(at, r * 0.22f, color, 0.07f);
        }
    }

    /// <summary>The face on top of the body.</summary>
    public static void PaintFace(Brush b, ref Enemy e, float r)
    {
        var (way, side) = (e.Facing, Aim.Side(e.Facing));
        if (e.Kind.Boss == BossStyle.HollowStar)
        {
            b.Draw(Shape.Disc, e.Position, r * 1.25f, 0, Ink.Black);
            b.Draw(Shape.RuneStar, e.Position, r * 1.2f, e.Spin, e.Kind.Color);
            b.Body(e.Position + way * r * 0.2f, r * 0.22f, Ink.Bone, 0.05f);
            return;
        }
        b.Body(e.Position + way * r * 0.45f + side * r * 0.32f, r * 0.2f, Ink.Gold, 0.05f);
        b.Body(e.Position + way * r * 0.45f - side * r * 0.32f, r * 0.2f, Ink.Gold, 0.05f);
        for (int k = -1; k <= 1; k++) b.Outlined(Shape.Triangle, e.Position - way * r * 0.35f + side * r * 0.45f * k, r * 0.42f, Aim.Angle(-way), Ink.Bone, 0.05f);
    }
}
