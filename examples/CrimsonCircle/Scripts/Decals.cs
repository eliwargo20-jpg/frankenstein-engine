using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>Short-lived drawings: blood on the ground, damage numbers, rings and flashes. Fixed arrays; the oldest one makes room.</summary>
[ComponentInfo("Decals", Category = "Crimson Circle", Description = "Blood on the ground, damage numbers, rings and flashes.")]
public sealed class Decals : GamePart, ISpriteSource2D
{
    private struct Mark { public Vector2 At; public float Size, Angle, Age, Life; public Color Color; public Shape Shape; }
    private struct Floating { public Vector2 At; public float Age; public string Text; public Color Color; public bool Big; }

    [Property("Blood stains that stay on the ground.", Min = 0, Max = 1000)] public int MaxStains { get; set; } = 220;
    [Property("Seconds until a stain is gone.", Min = 1, Max = 600)] public float StainSeconds { get; set; } = 40;
    [Property("Show how much damage every hit does.")] public bool ShowNumbers { get; set; } = true;

    private static readonly string[] Digits = Enumerable.Range(0, 1000).Select(i => i.ToString()).ToArray();
    private Mark[] _stains = [];
    private readonly Mark[] _rings = new Mark[64];
    private readonly Floating[] _numbers = new Floating[90];
    private int _nextStain, _nextRing, _nextNumber;

    public int StainCount => _stains.Count(s => s.Life > 0 && s.Age < s.Life);

    public override void Clear()
    {
        _stains = new Mark[Math.Max(1, MaxStains)];
        _nextStain = 0;
        Array.Clear(_rings);
        Array.Clear(_numbers);
    }

    public void Splat(Vector2 at, float size, Color color, float angle)
    {
        if (MaxStains <= 0 || _stains.Length == 0) return;
        var shape = size > 3 ? Shape.BigSplat : (Shape)((int)Shape.Splat1 + (int)(MathF.Abs(angle) * 10) % 3);
        _stains[_nextStain] = new Mark { At = at, Size = size, Angle = angle, Color = color, Life = StainSeconds, Shape = shape };
        _nextStain = (_nextStain + 1) % _stains.Length;
    }

    public void Ring(Vector2 at, float size, Color color, float life) => AddRing(new Mark { At = at, Size = size, Color = color, Life = life, Shape = Shape.Ring });
    public void Flash(Vector2 at, float size, Color color) => AddRing(new Mark { At = at, Size = size, Color = Ink.Mix(color, Ink.White, 0.5f), Life = 0.12f, Shape = Shape.Glow });

    private void AddRing(Mark mark)
    {
        _rings[_nextRing] = mark;
        _nextRing = (_nextRing + 1) % _rings.Length;
    }

    public void Number(Vector2 at, float amount, Color color, bool big)
    {
        int whole = Math.Max(1, (int)MathF.Round(amount));
        if (ShowNumbers) Say(at, whole < Digits.Length ? Digits[whole] : whole.ToString(), color, big);
    }

    public void Say(Vector2 at, string text, Color color, bool big)
    {
        _numbers[_nextNumber] = new Floating { At = at + new Vector2((_nextNumber * 7 % 5 - 2) * 0.12f, 0), Text = text, Color = color, Big = big };
        _nextNumber = (_nextNumber + 1) % _numbers.Length;
    }

    protected override void Tick(float dt)
    {
        for (int i = 0; i < _stains.Length; i++) _stains[i].Age += dt;
        for (int i = 0; i < _rings.Length; i++) _rings[i].Age += dt;
        for (int i = 0; i < _numbers.Length; i++) _numbers[i].Age += dt;
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null) return;
        var b = new Brush(queue, -10);
        foreach (ref var s in _stains.AsSpan())
            if (s.Age < s.Life && !b.Hidden(s.At, s.Size)) b.Draw(s.Shape, s.At, s.Size * MathF.Min(1, 0.5f + s.Age * 5), s.Angle, s.Color.Fade(0.72f * MathF.Min(1, (s.Life - s.Age) / 6)));
        b.Layer = 10;
        foreach (ref var r in _rings.AsSpan())
        {
            if (r.Age >= r.Life || b.Hidden(r.At, r.Size)) continue;
            float part = r.Age / r.Life;
            if (r.Shape == Shape.Glow) b.Draw(Shape.Glow, r.At, r.Size, 0, r.Color.Fade(0.7f * (1 - part)));
            else b.Draw(Shape.Ring, r.At, r.Size * (0.3f + 0.7f * MathF.Sqrt(part)), 0, r.Color.Fade(1 - part));
        }
        b.Layer = 20;
        foreach (ref var n in _numbers.AsSpan())
        {
            if (n.Text is null || n.Age > 0.7f || b.Hidden(n.At, 1)) continue;
            var text = Words.Of(n.Text, n.Big ? 0.62f : 0.4f);
            var at = n.At + new Vector2(0, 0.25f + n.Age * 1.5f);
            float fade = MathF.Min(1, (0.7f - n.Age) * 4);
            b.Text(text, at + new Vector2(0.03f, -0.035f), new Vector2(0.5f), Ink.Black.Fade(fade));
            b.Text(text, at, new Vector2(0.5f), Ink.Mix(n.Color, Ink.White, 0.25f).Fade(fade));
        }
    }
}
