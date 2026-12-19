using System.Numerics;
using System.Text;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase6;

/// <summary>That every setting of an effect does something, and that the finer ones do what they say.</summary>
public class ParticleSettingsTests
{
    private static readonly EmitterPose Home = new(Matrix3x2.Identity);

    /// <summary>White squares of one unit that stand still for ten seconds.</summary>
    private static ParticleEffect Plain(Action<ParticleEffect>? set = null, int burst = 0)
    {
        var e = new ParticleEffect { Name = "Test" };
        e.Color.Enabled = false;
        (e.Shape.Kind, e.Look.Shape) = (EmitterShape.Point, ParticleShape.Square);
        (e.Main.Lifetime, e.Main.Speed, e.Main.Size, e.Main.Duration, e.Main.Loop, e.Emission.Rate) = (10, 0, 1, 10, false, 0);
        if (burst > 0) e.Emission.Bursts.Add(new ParticleBurst { Count = burst });
        set?.Invoke(e);
        return e;
    }

    private static ParticleSimulation Play(ParticleEffect e, float seconds, ParticleEffectLibrary? lib = null)
    {
        var s = new ParticleSimulation(ParticleProgram.Compile(e, lib), 5);
        s.Play();
        for (int i = 0; i < (int)MathF.Round(seconds * 60); i++) s.Step(Home);
        return s;
    }

    private static List<SpriteDraw> Drawn(ParticleSimulation s)
    {
        var q = new RenderQueue2D();
        s.Draw(q);
        q.Sort();
        return q.Sprites.ToList();
    }

    private static Vector2 Middle(SpriteDraw d) => (d.C0 + d.C1 + d.C2 + d.C3) / 4;
    private static float Width(SpriteDraw d) => Vector2.Distance(d.C0, d.C1);
    private static Vector2[] Places(ParticleSimulation s) => s.Particles.Position.Take(s.Particles.Count).ToArray();

    // ------------------------------------------------------------------------------------------------ every setting

    public static TheoryData<string, string> EverySetting()
    {
        var data = new TheoryData<string, string>();
        foreach (var m in new ParticleEffect().Modules) foreach (var s in EffectSetting.Of(m.GetType())) if (!s.Type.IsGenericType) data.Add(m.Key, s.Key);
        foreach (var s in EffectSetting.Of(typeof(ParticleBurst))) data.Add("burst", s.Key);
        foreach (var s in EffectSetting.Of(typeof(SubEffect))) data.Add("layer", s.Key);
        return data;
    }

    /// <summary>Changes one setting at a time in a busy effect. If what is drawn stays the same, the setting does nothing.</summary>
    [Theory]
    [MemberData(nameof(EverySetting))]
    public void EverySetting_ChangesWhatIsDrawn(string part, string key)
    {
        string Result(bool change)
        {
            var lib = new ParticleEffectLibrary();
            var (added, other) = (Plain(e => { e.Id = "added"; e.Main.Speed = 1; e.Main.Lifetime = 0.5f; e.Main.Color = Color.Parse("#C06030"); e.Shape.Kind = EmitterShape.Circle; }, 2), Plain(e => { e.Id = "other"; e.Look.Shape = ParticleShape.Star; }, 3));
            lib.Put(added);
            lib.Put(other);
            var e = Busy();
            EffectPart of = part switch { "burst" => e.Emission.Bursts[0], "layer" => e.SubEffects.Effects[0], _ => e.Modules.First(m => m.Key == part) };
            var setting = EffectSetting.Of(of.GetType()).First(s => s.Key == key);
            Prepare(e, part, key);
            if (setting.Info.ShowWhen is { } rule) Allow(of, rule);
            Assert.True(setting.IsShown(of));
            if (change) setting.Set(of, Changed(setting, setting.Get(of)));
            lib.Put(e);
            var issues = new IssueList();
            Assert.NotNull(ParticleEffect.Deserialize(e.Serialize(), issues));
            Assert.DoesNotContain(issues.Items, i => i.Severity == IssueSeverity.Error);
            return Film(ParticleProgram.Compile(e, lib), e.Main.Seed);
        }
        Assert.Equal(Result(false), Result(false));
        Assert.NotEqual(Result(false), Result(true));
    }

    private static ParticleEffect Busy()
    {
        var e = new ParticleEffect { Name = "Busy", Id = "busy" };
        (e.Main.Lifetime, e.Main.Speed, e.Main.Size, e.Main.Duration, e.Main.Color, e.Main.Seed) = ((0.6f, 1.2f), (1, 3), 0.3f, 1, Color.Parse("#C08040"), 3);
        e.Emission.Rate = 30;
        e.Emission.Bursts.Add(new ParticleBurst { Time = 0.2f, Count = 4 });
        e.Shape.Kind = EmitterShape.Circle;
        (e.Color.Enabled, e.Size.Enabled, e.Rotation.Enabled, e.Velocity.Enabled, e.Force.Enabled, e.Collision.Enabled, e.Trail.Enabled, e.SubEffects.Enabled) = (true, true, true, true, true, true, true, true);
        (e.Velocity.Radial, e.Velocity.Orbital) = (0.5f, 40);
        (e.Force.Magnet, e.Force.Noise) = (2, 2);
        (e.Collision.With, e.Collision.GroundHeight) = (CollideWith.Ground, -0.8f);
        e.SubEffects.Effects.Add(new SubEffect { Effect = new AssetRef("added"), Count = 2 });
        return e;
    }

    /// <summary>Settings that only matter together with another one that has no rule for showing them.</summary>
    private static void Prepare(ParticleEffect e, string part, string key)
    {
        switch (part, key)
        {
            case ("burst", "interval"): e.Emission.Bursts[0].Repeat = 3; break;
            case ("look", "firstFrame" or "frameCount" or "framesPerSecond" or "frameCycles" or "randomStart" or "frames"): e.Look.Texture = new AssetRef("sheet"); e.Look.FrameCount = 8; break;
            case ("trail", "ownBlend"): e.Trail.Blend = SpriteBlend.Additive; break;
            case ("trail", "imageFit"): e.Trail.Texture = new AssetRef("ribbon"); break;
            case ("look", "sort"): e.Main.Lifetime = (0.2f, 2); break;
            case ("layer", "inheritVelocity" or "inheritColor" or "count" or "chance"): e.SubEffects.Effects[0].When = SubEffectWhen.Birth; break;
            case ("main", "inheritSpeed"): e.Main.Space = ParticleSpace.World; break;
            case ("main", "maxParticles"): e.Main.MaxParticles = 5; break;
            case ("emission", "rateOverDistance"): e.Emission.RateOverDistance = 5; break;
            case ("velocity", "limit" or "maxSpeed"): e.Velocity.MaxSpeed = 1; break;
            case ("collision", "layers"): (e.Collision.With, e.Collision.Layers) = (CollideWith.SceneObjects, 1); break;
        }
    }

    /// <summary>Sets what a rule such as "Kind=Cone,Line" or "!Glow=0" asks for.</summary>
    private static void Allow(EffectPart part, string rule)
    {
        var (name, values) = (rule.TrimStart('!').Split('=')[0], rule.Split('=')[1].Split(','));
        var gate = EffectSetting.Of(part.GetType()).First(s => s.Property.Name == name);
        if (gate.Info.ShowWhen is { } before) Allow(part, before);
        if (rule.StartsWith('!')) { if (values.Contains(Convert.ToString(gate.Get(part), System.Globalization.CultureInfo.InvariantCulture))) gate.Set(part, Changed(gate, gate.Get(part))); }
        else if (!values.Contains(gate.Get(part)!.ToString())) gate.Set(part, gate.Type.IsEnum ? Enum.Parse(gate.Type, values[0]) : bool.Parse(values[0]));
    }

    private static object? Changed(EffectSetting s, object? value)
    {
        float Other(float v)
        {
            float to = v * 1.7f + 0.4f;
            return to <= (double.IsNaN(s.Info.Max) ? 1e6 : s.Info.Max) ? to : v * 0.4f;
        }
        return value switch
        {
            bool b => !b,
            int i when s.Key == "layers" => i << 1,
            int i => (int)MathF.Round(Other(i) + (Other(i) > i ? 1 : 0)),
            float f => Other(f),
            string t => t + "other",
            Enum x => Enum.GetValues(s.Type).Cast<object>().First(v => !v.Equals(x)),
            Vector2 v => v + new Vector2(0.4f, 0.3f),
            Color => Color.Parse("#30A0F080"),
            AssetRef => new AssetRef("other"),
            ParticleValue v => (ParticleValue)Other(v.Max),
            ParticleGradient => ParticleGradient.Of("#20FF40", "#4020FF"),
            _ => throw new NotSupportedException(s.Type.Name),
        };
    }

    /// <summary>Everything that is drawn and sent while an object with the effect flies past a wall.</summary>
    private static string Film(ParticleProgram program, int seed)
    {
        var scene = new Scene("s");
        var wall = scene.CreateObject("Wall");
        wall.Transform!.Position = new Vector3(2.5f, 0, 0);
        wall.AddComponent(new BoxCollider2D { Size = new Vector2(1, 10) });
        var world = new PhysicsWorld2D(scene, Vector2.Zero);
        var text = new StringBuilder();
        var s = new ParticleSimulation(program, seed);
        s.Play();
        for (int i = 0; i < 100; i++)
        {
            s.Step(new EmitterPose(Matrix3x2.CreateScale(1.5f) * Matrix3x2.CreateTranslation(i * 0.01f, 0), world));
            s.TakeMessages(m => text.Append(m));
            if (i % 9 != 8) continue;
            foreach (var d in Drawn(s)) text.Append($"{d.TextureId}{d.Source}{d.Frame}{d.Part}{d.C0:F4}{d.C2:F4}{d.Color}{d.Blend}{d.FlipX}{d.FlipY}\n");
        }
        return text.ToString();
    }

    // ------------------------------------------------------------------------------------------------ whole effect and layers

    private static (ParticleEffect Effect, ParticleEffectLibrary Library) Layered(Action<ParticleEffect> effect, Action<SubEffect> layer, Action<ParticleEffect>? inner = null)
    {
        var lib = new ParticleEffectLibrary();
        var below = Plain(e => { e.Main.Color = Color.Parse("#FF0000"); e.Look.Shape = ParticleShape.Star; inner?.Invoke(e); }, 1);
        lib.Put(below);
        var top = Plain(e => e.Main.Color = Color.Parse("#FF0000"), 1);
        var sub = new SubEffect { When = SubEffectWhen.Together, Effect = new AssetRef(below.Id) };
        layer(sub);
        top.SubEffects.Enabled = true;
        top.SubEffects.Effects.Add(sub);
        effect(top);
        lib.Put(top);
        return (top, lib);
    }

    private static SpriteDraw Star(IEnumerable<SpriteDraw> all) => all.Single(d => d.Source == ParticleShapes.RectOf(ParticleShape.Star));

    [Fact]
    public void WholeEffect_ChangesItsLayersToo_AndMultipliesWithThem()
    {
        var (e, lib) = Layered(e => (e.Whole.Size, e.Whole.Hue, e.Whole.Opacity) = (2, 120, 0.5f), s => (s.Size, s.Offset, s.Hue) = (3, new Vector2(1, 0), 120));
        var all = Drawn(Play(e, 0.1f, lib));
        Assert.Equal(2, all.Count);
        var (star, square) = (Star(all), all.Single(d => d.Source != ParticleShapes.RectOf(ParticleShape.Star)));
        Assert.Equal((2, 6), (MathF.Round(Width(square), 3), MathF.Round(Width(star), 3)));
        Assert.Equal(2, Middle(star).X, 3); // one unit, twice as big
        Assert.True(square.Color.G > 0.99f && square.Color.R < 0.01f); // red turned to green
        Assert.True(star.Color.B > 0.99f && star.Color.R < 0.01f); // and the layer to blue
        Assert.All(all, d => Assert.Equal(0.5f, d.Color.A, 3));
    }

    [Fact]
    public void Layer_CanBeTurnedDelayedAndHidden()
    {
        var (e, lib) = Layered(_ => { }, s => (s.Turn, s.Delay) = (90, 0.5f));
        Assert.Single(Drawn(Play(e, 0.4f, lib)));
        var star = Star(Drawn(Play(e, 0.7f, lib)));
        Assert.Equal(90, MathF.Atan2(star.C1.Y - star.C0.Y, star.C1.X - star.C0.X) * 180 / MathF.PI, 2);
        e.SubEffects.Effects[0].Shown = false;
        lib.Put(e);
        Assert.Single(Drawn(Play(e, 0.7f, lib)));
        Assert.Contains(lib.Get(e.Id)!.UsedEffects, id => id == e.SubEffects.Effects[0].Effect.Id); // still a part of the project
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(0.5f)]
    public void Speed_PlaysTheSameMovementFasterOrSlower(float speed)
    {
        ParticleEffect Make(float by) => Plain(e => { (e.Main.Speed, e.Main.Gravity, e.Main.Lifetime) = (4, 1, 5); e.Shape.Kind = EmitterShape.Circle; e.Whole.Speed = by; }, 10);
        // The first particles appear at the first step, so compare after some time.
        var (normal, changed) = (Places(Play(Make(1), 1)), Places(Play(Make(speed), 1 / speed)));
        Assert.Equal(normal.Length, changed.Length);
        for (int i = 0; i < normal.Length; i++) Assert.InRange(Vector2.Distance(normal[i], changed[i]), 0, 0.2f);
    }

    [Fact]
    public void Amount_MultipliesRatesAndBursts_OnceForAddedEffects()
    {
        Assert.Equal(30, Play(Plain(e => e.Whole.Amount = 3, 10), 0.1f).AliveCount);
        Assert.InRange(Play(Plain(e => { e.Whole.Amount = 3; e.Emission.Rate = 20; }), 1).AliveCount, 58, 62);
        // 3 particles start 2 each, not 3 times 2 times 3.
        var (e, lib) = Layered(e => e.Whole.Amount = 3, s => (s.When, s.Count) = (SubEffectWhen.Birth, 2), inner => inner.Emission.Bursts.Clear());
        Assert.Equal(3 + 6, Play(e, 0.2f, lib).AliveCount);
    }

    [Fact]
    public void WholeEffect_KeepsWithinTheLimitOfParticles()
    {
        var e = Plain(e => { e.Main.MaxParticles = ParticleEffect.MaxParticles; e.Whole.Amount = 100; e.Emission.Rate = 10000; });
        Assert.True(Play(e, 0.2f).AliveCount <= ParticleEffect.MaxParticles);
    }

    [Fact]
    public void WhileAlive_EveryParticleLeavesOthersBehind()
    {
        var (e, lib) = Layered(e => { e.Main.Speed = 2; e.Shape.Kind = EmitterShape.Cone; (e.Shape.Angle, e.Shape.Radius) = (0, 0); }, s => (s.When, s.Count) = (SubEffectWhen.WhileAlive, 30), inner => inner.Emission.Bursts.Clear());
        var stars = Drawn(Play(e, 2, lib)).Where(d => d.Source == ParticleShapes.RectOf(ParticleShape.Star)).Select(Middle).ToList();
        Assert.InRange(stars.Count, 40, 80);
        Assert.True(stars.Max(s => s.Y) - stars.Min(s => s.Y) > 3); // along the way
    }

    // ------------------------------------------------------------------------------------------------ places

    [Fact]
    public void PlacesInOrder_AreSpreadEvenly()
    {
        var at = Places(Play(Plain(e => (e.Shape.Kind, e.Shape.Radius, e.Shape.Order, e.Shape.Places) = (EmitterShape.CircleEdge, 2, PlaceOrder.InOrder, 8), 8), 0.02f));
        var angles = at.Select(p => MathF.Atan2(p.Y, p.X) * 180 / MathF.PI).Order().ToList();
        for (int i = 1; i < 8; i++) Assert.Equal(45, angles[i] - angles[i - 1], 1);
    }

    [Fact]
    public void Star_HasItsCornersOutside_AndTheDepthInside()
    {
        var at = Places(Play(Plain(e => (e.Shape.Kind, e.Shape.Radius, e.Shape.Corners, e.Shape.StarDepth, e.Shape.Order, e.Shape.Places) = (EmitterShape.Polygon, 2, 5, 0.5f, PlaceOrder.InOrder, 500), 500), 0.02f));
        Assert.InRange(at.Max(p => p.Length()), 1.95f, 2.0001f);
        Assert.InRange(at.Min(p => p.Length()), 2 * MathF.Cos(MathF.PI / 5) * 0.5f - 0.001f, 2 * MathF.Cos(MathF.PI / 5) * 0.5f + 0.05f);
        Assert.InRange(at.MaxBy(p => p.Y).X, -0.05f, 0.05f); // one corner is on top
    }

    [Fact]
    public void TurnedFlight_GoesInwards()
    {
        ParticleEffect Ring(float turn) => Plain(e => { (e.Shape.Kind, e.Shape.Radius, e.Shape.DirectionTurn, e.Main.Speed) = (EmitterShape.CircleEdge, 3, turn, 1); }, 20);
        Assert.All(Places(Play(Ring(0), 1)), p => Assert.True(p.Length() > 3.9f));
        Assert.All(Places(Play(Ring(180), 1)), p => Assert.True(p.Length() < 2.1f));
    }

    // ------------------------------------------------------------------------------------------------ movement

    [Fact]
    public void SpeedLimit_IsKept_AndSwallowEndsParticles()
    {
        var falling = Play(Plain(e => { e.Main.Gravity = 2; (e.Velocity.Enabled, e.Velocity.Limit, e.Velocity.MaxSpeed) = (true, true, 3); }, 5), 2);
        Assert.All(falling.Particles.Motion.Take(5), m => Assert.InRange(m.Length(), 2.9f, 3.01f));
        var gone = Play(Plain(e => { (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.CircleEdge, 2); (e.Force.Enabled, e.Force.Magnet, e.Force.Swallow) = (true, 5, 0.5f); }, 10), 3);
        Assert.Equal(0, gone.AliveCount);
    }

    [Fact]
    public void Whirl_PushesAround()
    {
        var s = Play(Plain(e => { (e.Shape.Kind, e.Shape.Radius) = (EmitterShape.CircleEdge, 2); (e.Force.Enabled, e.Force.Whirl) = (true, 5); }, 10), 0.1f);
        for (int i = 0; i < 10; i++)
        {
            var (p, m) = (s.Particles.Position[i], s.Particles.Motion[i]);
            Assert.True(p.X * m.Y - p.Y * m.X > 0.5f); // counter-clockwise
        }
    }

    [Fact]
    public void RoughGround_ScattersButNeverLetsThrough()
    {
        ParticleEffect Drop(float rough) => Plain(e => { e.Main.Gravity = 1; (e.Collision.Enabled, e.Collision.With, e.Collision.GroundHeight, e.Collision.Bounce, e.Collision.Roughness) = (true, CollideWith.Ground, -1, 0.8f, rough); }, 20);
        Assert.All(Places(Play(Drop(0), 2)), p => Assert.Equal(0, p.X, 3));
        var rough = Places(Play(Drop(1), 2));
        Assert.True(rough.Max(p => p.X) > 0.5f && rough.Min(p => p.X) < -0.5f);
        Assert.All(rough, p => Assert.True(p.Y >= -1.001f));
    }

    // ------------------------------------------------------------------------------------------------ look

    [Fact]
    public void GlowAndShadow_AreDrawnBehindTheParticles()
    {
        var all = Drawn(Play(Plain(e => (e.Look.Glow, e.Look.GlowSize, e.Look.Shadow, e.Look.ShadowOffset) = (0.5f, 4, 1, new Vector2(0.3f, -0.2f)), 1), 0.1f));
        Assert.Equal([SpriteBlend.Alpha, SpriteBlend.Additive, SpriteBlend.Alpha], all.Select(d => d.Blend));
        Assert.True(all[0].Color.R < 0.01f);
        Assert.InRange(Vector2.Distance(Middle(all[0]), new Vector2(0.3f, -0.2f)), 0, 1e-3f);
        Assert.Equal(ParticleShapes.RectOf(ParticleShape.SoftCircle), all[1].Source);
        Assert.Equal((4, 1), (MathF.Round(Width(all[1]), 3), MathF.Round(Width(all[2]), 3)));
    }

    [Fact]
    public void Screen_IsAMixingMode_ThatIsKeptInTheFile()
    {
        var e = ParticleEffect.Deserialize(Plain(e => e.Look.Blend = SpriteBlend.Screen, 1).Serialize(), new IssueList())!;
        Assert.Equal(SpriteBlend.Screen, Drawn(Play(e, 0.1f)).Single().Blend);
    }

    // ------------------------------------------------------------------------------------------------ ribbons

    private static ParticleEffect Comet(Action<TrailModule> set) => Plain(e =>
    {
        (e.Main.Speed, e.Shape.Kind, e.Shape.Angle, e.Shape.Radius) = (4, EmitterShape.Cone, 0, 0);
        (e.Trail.Enabled, e.Trail.Time, e.Trail.Width, e.Trail.HideParticles) = (true, 0.5f, 0.2f, true);
        e.Trail.Colors = ParticleGradient.Of("#FFFFFF", "#FFFFFF");
        set(e.Trail);
    }, 1);

    [Fact]
    public void WholeRibbonImage_ContinuesFromPieceToPiece()
    {
        var all = Drawn(Play(Comet(t => (t.Texture, t.ImageFit) = (new AssetRef("ribbon"), RibbonImage.WholeRibbon)), 1));
        Assert.Equal(0, all[0].Part!.Value.Left);
        Assert.Equal(1, all[^1].Part!.Value.Right, 3);
        for (int i = 1; i < all.Count; i++) Assert.Equal(all[i - 1].Part!.Value.Right, all[i].Part!.Value.Left);
    }

    [Fact]
    public void WavesAndZigzag_BendTheRibbon_WithinTheirLimit()
    {
        float Off(Action<TrailModule> set) => Drawn(Play(Comet(set), 1)).Max(d => MathF.Abs(Middle(d).X));
        Assert.InRange(Off(_ => { }), 0, 1e-3f);
        Assert.InRange(Off(t => t.Wave = 0.5f), 0.3f, 0.51f);
        Assert.InRange(Off(t => t.Zigzag = 0.5f), 0.1f, 0.51f);
        // It starts at its particle and has no gaps.
        var all = Drawn(Play(Comet(t => (t.Wave, t.Zigzag) = (0.5f, 0.3f)), 1));
        Assert.Equal(0, ((all[0].C0 + all[0].C3) / 2).X, 3);
        for (int i = 1; i < all.Count; i++) Assert.Equal(all[i - 1].C1, all[i].C0);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(ParticleStore.MaxTrailPoints)]
    public void RibbonDetail_KeepsTheLength(int detail)
    {
        var all = Drawn(Play(Comet(t => t.Detail = detail), 2));
        Assert.InRange(all.Count, detail - 1, detail); // one more while the end glides
        Assert.InRange(Vector2.Distance(all[0].C0, all[^1].C1), 1.6f, 2.3f);
    }

    [Fact]
    public void SoftEdges_AddUpToTheSameColorInTheMiddle()
    {
        var all = Drawn(Play(Comet(t => (t.Softness, t.Colors) = (1, ParticleGradient.Of("#FFFFFF80", "#FFFFFF80"))), 1));
        var widths = all.GroupBy(d => MathF.Round(Vector2.Distance(d.C0, d.C3), 3)).Count();
        Assert.True(widths >= 6);
        float left = 1;
        foreach (var d in all.Where((_, i) => i % (all.Count / 6) == 0)) left *= 1 - d.Color.A;
        Assert.Equal(128 / 255f, 1 - left, 2);
    }

    [Fact]
    public void ConnectedParticles_AreOneRibbon()
    {
        var e = Plain(e =>
        {
            (e.Shape.Kind, e.Shape.Length, e.Shape.Order, e.Shape.Places) = (EmitterShape.Line, 9, PlaceOrder.InOrder, 10);
            (e.Trail.Enabled, e.Trail.Connect, e.Trail.HideParticles) = (true, true, true);
            e.Trail.Colors = ParticleGradient.Of("#FFFFFF", "#FFFFFF");
        }, 10);
        var all = Drawn(Play(e, 0.1f));
        Assert.Equal(9, all.Count);
        for (int i = 1; i < all.Count; i++) Assert.Equal((all[i - 1].C1, all[i - 1].C2), (all[i].C0, all[i].C3));
        Assert.Equal(8.1f, MathF.Abs(all[0].C0.X - all[^1].C1.X), 2);
    }

    // ------------------------------------------------------------------------------------------------ copying and speed

    [Fact]
    public void CopyFrom_TakesOverEverySetting()
    {
        var (from, to) = (Busy(), new ParticleEffect());
        foreach (var (a, b) in from.Modules.Zip(to.Modules)) b.CopyFrom(a);
        foreach (var (a, b) in from.Modules.Zip(to.Modules)) Assert.Equal((a.Enabled, a.ToJson().ToJsonString()), (b.Enabled, b.ToJson().ToJsonString()));
        Assert.NotSame(from.SubEffects.Effects[0], to.SubEffects.Effects[0]);
        Assert.Throws<ArgumentException>(() => to.Look.CopyFrom(from.Main));
    }

    [Fact]
    public void AllExtras_RunWithoutAllocating()
    {
        var e = Busy();
        e.SubEffects.Enabled = false;
        (e.Look.Glow, e.Look.Shadow, e.Size.Pulse, e.Color.Flicker, e.Trail.Wave, e.Trail.Zigzag, e.Trail.Softness, e.Whole.Speed, e.Whole.Hue) = (1, 1, 0.5f, 0.5f, 0.2f, 0.1f, 0.5f, 1.5f, 40);
        var s = Play(e, 3);
        var q = new RenderQueue2D();
        for (int i = 0; i < 120; i++) { s.Step(Home); q.Clear(); s.Draw(q); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 60; i++) { s.Step(Home); q.Clear(); s.Draw(q); }
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20_000);
    }
}
