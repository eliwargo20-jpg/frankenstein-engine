using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

[Collection(MeasuresTime.Name)]
public class ParticleEffectTests
{
    private static readonly EmitterPose Home = new(Matrix3x2.Identity);

    private static ParticleEffect Plain(Action<ParticleEffect>? set = null)
    {
        var e = new ParticleEffect { Name = "Test" };
        e.Shape.Kind = EmitterShape.Point;
        e.Color.Enabled = false;
        (e.Main.Lifetime, e.Main.Speed, e.Main.Size, e.Emission.Rate) = (1, 0, 1, 0);
        set?.Invoke(e);
        return e;
    }

    private static ParticleSimulation Play(ParticleEffect e, float seconds, int seed = 5, ParticleEffectLibrary? lib = null, EmitterPose? pose = null)
    {
        var s = new ParticleSimulation(ParticleProgram.Compile(e, lib), seed);
        s.Play();
        Run(s, seconds, pose ?? Home);
        return s;
    }

    private static void Run(ParticleSimulation s, float seconds, EmitterPose? pose = null)
    {
        for (int i = 0; i < (int)MathF.Round(seconds * 60); i++) s.Step(pose ?? Home);
    }

    private static void Burst(ParticleEffect e, ParticleValue count, float at = 0) => e.Emission.Bursts.Add(new ParticleBurst { Count = count, Time = at });

    // ------------------------------------------------------------------------------------------------ emission

    [Fact]
    public void Rate_MakesThatManyPerSecond_AndTheyDie()
    {
        var s = Play(Plain(e => { e.Emission.Rate = 30; e.Main.Lifetime = 100; }), 2);
        Assert.InRange(s.AliveCount, 59, 61);
        var dying = Play(Plain(e => { e.Emission.Rate = 60; e.Main.Lifetime = 0.5f; }), 3);
        Assert.InRange(dying.AliveCount, 28, 32);
    }

    [Fact]
    public void RateCurve_FollowsTheRound()
    {
        var s = Play(Plain(e => { e.Emission.Rate = ParticleCurve.Line(0, 100); e.Main.Duration = 2; e.Main.Loop = false; e.Main.Lifetime = 50; }), 1);
        int half = s.AliveCount;
        Run(s, 2);
        Assert.InRange(half, 22, 28); // a quarter of the triangle
        Assert.InRange(s.AliveCount, 95, 103);
        Assert.False(s.IsEmitting);
    }

    [Fact]
    public void Bursts_HappenAtTheirTime_AndRepeatEveryRound()
    {
        var e = Plain(e => { e.Main.Duration = 1; e.Main.Lifetime = 100; });
        Burst(e, 10);
        e.Emission.Bursts.Add(new ParticleBurst { Time = 0.5f, Count = 3, Repeat = 3, Interval = 0.1f });
        var s = Play(e, 0.4f);
        Assert.Equal(10, s.AliveCount);
        Run(s, 0.5f);
        Assert.Equal(19, s.AliveCount);
        Run(s, 0.3f);
        Assert.Equal(29, s.AliveCount);
        var never = Plain(x => x.Emission.Bursts.Add(new ParticleBurst { Chance = 0 }));
        Assert.Equal(0, Play(never, 1).AliveCount);
    }

    [Fact]
    public void DistanceRate_CountsMovement()
    {
        var s = new ParticleSimulation(ParticleProgram.Compile(Plain(e => { e.Emission.RateOverDistance = 10; e.Main.Lifetime = 100; })));
        s.Play();
        for (int i = 0; i <= 60; i++) s.Step(new EmitterPose(Matrix3x2.CreateTranslation(i / 60f * 4, 0)));
        Assert.InRange(s.AliveCount, 39, 41);
        // Spread along the way, not in clumps.
        Assert.True(s.Particles.Position.Take(s.Particles.Count).Max(p => p.X) > 3.5f);
    }

    [Fact]
    public void Limit_OneRound_Delay_AndPrewarm()
    {
        Assert.Equal(7, Play(Plain(e => { e.Emission.Rate = 1000; e.Main.MaxParticles = 7; }), 2).AliveCount);
        var once = Plain(e => { e.Main.Loop = false; e.Main.Duration = 0.5f; });
        Burst(once, 5);
        var s = Play(once, 2);
        Assert.False(s.IsPlaying);
        var late = Plain(e => { e.Main.StartDelay = 1; e.Emission.Rate = 60; });
        Assert.Equal(0, Play(late, 0.9f).AliveCount);
        Assert.True(Play(late, 1.5f).AliveCount > 10);
        Assert.True(Play(Plain(e => { e.Emission.Rate = 60; e.Main.Prewarm = true; }), 0.02f).AliveCount > 50);
    }

    [Fact]
    public void StopPauseRestart()
    {
        var s = Play(Plain(e => { e.Emission.Rate = 60; }), 0.5f);
        int n = s.AliveCount;
        s.IsPaused = true;
        s.Advance(1, Home);
        Assert.Equal(n, s.AliveCount);
        s.IsPaused = false;
        s.Stop();
        Assert.Equal(n, s.AliveCount);
        Run(s, 1.1f);
        Assert.False(s.IsPlaying);
        s.Restart();
        Run(s, 0.5f);
        Assert.InRange(s.AliveCount, n - 1, n + 1);
        s.Stop(clear: true);
        Assert.Equal(0, s.AliveCount);
    }

    [Fact]
    public void SameSeed_SameResult_AlsoWithOtherFrameRate()
    {
        var e = ParticlePresets.Default.Build()[0];
        Vector2[] At(int seed, float dt)
        {
            var s = new ParticleSimulation(ParticleProgram.Compile(e), seed);
            s.Play();
            for (int i = 0; i < MathF.Round(2 / dt); i++) s.Advance(dt, Home);
            return s.Particles.Position.Take(s.Particles.Count).ToArray();
        }
        Assert.Equal(At(3, 1 / 60f), At(3, 1 / 60f));
        Assert.Equal(At(3, 1 / 60f), At(3, 1 / 30f));
        Assert.NotEqual(At(3, 1 / 60f), At(4, 1 / 60f));
    }

    // ------------------------------------------------------------------------------------------------ shape and movement

    [Theory]
    [InlineData(EmitterShape.Point)] [InlineData(EmitterShape.Circle)] [InlineData(EmitterShape.CircleEdge)] [InlineData(EmitterShape.Rectangle)]
    [InlineData(EmitterShape.RectangleEdge)] [InlineData(EmitterShape.Ellipse)] [InlineData(EmitterShape.EllipseEdge)] [InlineData(EmitterShape.Line)]
    [InlineData(EmitterShape.Cone)] [InlineData(EmitterShape.Donut)]
    public void Shapes_StayInside_AndHaveADirection(EmitterShape kind)
    {
        var e = Plain(e => { e.Shape.Kind = kind; e.Shape.Radius = 2; e.Shape.Size = new Vector2(4, 2); e.Shape.Length = 3; e.Main.Speed = 1; e.Shape.RingWidth = 0.5f; });
        var s = new ParticleSimulation(ParticleProgram.Compile(e));
        s.Burst(400, Home);
        Assert.Equal(400, s.AliveCount);
        foreach (var p in s.Particles.Position.Take(400))
        {
            float r = p.Length();
            Assert.True(kind switch
            {
                EmitterShape.Point => r == 0,
                EmitterShape.Circle => r <= 2.001f,
                EmitterShape.CircleEdge => MathF.Abs(r - 2) < 0.001f,
                EmitterShape.Rectangle => MathF.Abs(p.X) <= 2 && MathF.Abs(p.Y) <= 1,
                EmitterShape.RectangleEdge => MathF.Abs(MathF.Abs(p.X) - 2) < 0.001f || MathF.Abs(MathF.Abs(p.Y) - 1) < 0.001f,
                EmitterShape.Ellipse => p.X * p.X / 4 + p.Y * p.Y <= 1.001f,
                EmitterShape.EllipseEdge => MathF.Abs(p.X * p.X / 4 + p.Y * p.Y - 1) < 0.001f,
                EmitterShape.Line => p.Y == 0 && MathF.Abs(p.X) <= 1.5f,
                EmitterShape.Cone => p.Y == 0 && MathF.Abs(p.X) <= 2,
                _ => r is > 1.749f and < 2.251f,
            }, $"{kind}: {p}");
        }
        Assert.All(s.Particles.Velocity.Take(400), v => Assert.Equal(1, v.Length(), 3));
    }

    [Fact]
    public void GravityWindDragAndMagnet_ChangeTheSpeed()
    {
        Vector2 Speed(Action<ParticleEffect> set)
        {
            var e = Plain(e => { e.Main.Lifetime = 100; e.Shape.Position = new Vector2(1, 0); set(e); });
            Burst(e, 1);
            return Play(e, 1.0167f).Particles.Velocity[0];
        }
        Assert.Equal(-10, Speed(e => e.Main.Gravity = 1).Y, 1);
        Assert.True(Vector2.Distance(new Vector2(3, 2), Speed(e => { e.Force.Enabled = true; e.Force.X = 3; e.Force.Y = 2; })) < 0.1f);
        Assert.True(Speed(e => { e.Force.Enabled = true; e.Force.Magnet = 1; }).X < -0.5f);
        Assert.True(Speed(e => { e.Force.Enabled = true; e.Force.Magnet = -1; }).X > 0.5f);
        Assert.Equal(0, Speed(e => { e.Force.Enabled = true; e.Force.Magnet = 5; e.Force.MagnetRadius = 0.5f; }).X); // out of reach
        Assert.NotEqual(Vector2.Zero, Speed(e => { e.Force.Enabled = true; e.Force.Noise = 5; }));
        Assert.InRange(Speed(e => { e.Main.Speed = 10; e.Force.Enabled = true; e.Force.Drag = 1; }).Length(), 3.3f, 4.1f);
    }

    [Fact]
    public void VelocityOverLifetime_MovesOrbitsAndSlows()
    {
        Vector2 At(Action<ParticleEffect> set)
        {
            var e = Plain(e => { e.Main.Lifetime = 1.2f; e.Shape.Position = new Vector2(1, 0); e.Velocity.Enabled = true; set(e); });
            Burst(e, 1);
            return Play(e, 1.0167f).Particles.Position[0];
        }
        Assert.InRange(At(e => e.Velocity.Y = 2).Y, 1.95f, 2.05f);
        Assert.InRange(At(e => e.Velocity.Radial = 1).X, 1.95f, 2.05f);
        var turned = At(e => e.Velocity.Orbital = 90);
        Assert.InRange(MathF.Atan2(turned.Y, turned.X), 1.5f, 1.65f);
        Assert.Equal(new Vector2(1, 0), At(e => { e.Velocity.Y = 5; e.Velocity.SpeedFactor = 0; }));
    }

    [Fact]
    public void WorldParticlesStay_LocalParticlesFollow_AndScaleWithTheObject()
    {
        Vector2 Center(ParticleSpace space, out float size)
        {
            var e = Plain(e => { e.Main.Space = space; e.Main.Lifetime = 100; });
            Burst(e, 1);
            var s = Play(e, 0.1f);
            s.Step(new EmitterPose(Matrix3x2.CreateScale(2) * Matrix3x2.CreateTranslation(5, 0)));
            var q = new RenderQueue2D();
            s.Draw(q);
            size = q.Sprites[0].C1.X - q.Sprites[0].C0.X;
            return (q.Sprites[0].C0 + q.Sprites[0].C2) / 2;
        }
        Assert.Equal(Vector2.Zero, Center(ParticleSpace.World, out var w));
        Assert.Equal(1, w, 3);
        Assert.Equal(new Vector2(5, 0), Center(ParticleSpace.Local, out var l));
        Assert.Equal(2, l, 3);
    }

    // ------------------------------------------------------------------------------------------------ look

    [Fact]
    public void ColorSizeRotationAndBlend_ReachTheDrawList()
    {
        var e = Plain(e =>
        {
            (e.Color.Enabled, e.Color.Colors) = (true, ParticleGradient.Of("#FF0000", "#0000FF00"));
            (e.Size.Enabled, e.Size.Size, e.Look.Blend) = (true, ParticleCurve.Line(1, 3), SpriteBlend.Additive);
            (e.Rotation.Enabled, e.Rotation.Spin) = (true, 180);
        });
        Burst(e, 1);
        var q = new RenderQueue2D();
        Play(e, 0.5167f).Draw(q, layer: 2, order: 7);
        var d = Assert.Single(q.Sprites);
        Assert.Equal((2, 7, SpriteBlend.Additive, ParticleShapes.TextureId), (d.Layer, d.Order, d.Blend, d.TextureId));
        Assert.InRange(d.Color.R, 0.45f, 0.55f);
        Assert.InRange(d.Color.A, 0.45f, 0.55f);
        Assert.InRange(Vector2.Distance(d.C0, d.C1), 1.95f, 2.05f);
        Assert.InRange(MathF.Atan2(d.C1.Y - d.C0.Y, d.C1.X - d.C0.X), 1.5f, 1.65f); // a quarter turn
    }

    [Fact]
    public void SpriteSheetFrames_PlayOverTheLifetime()
    {
        var e = Plain(e => (e.Look.Texture, e.Look.Frames, e.Look.FirstFrame, e.Look.FrameCount) = (new AssetRef("sheet"), FrameMode.OverLifetime, 4, 8));
        Burst(e, 1);
        var s = Play(e, 0.0167f);
        var seen = new List<int>();
        for (int i = 0; i < 59; i++)
        {
            var q = new RenderQueue2D();
            s.Draw(q);
            seen.Add(q.Sprites[0].Frame);
            s.Step(Home);
        }
        Assert.Equal(Enumerable.Range(4, 8), seen.Distinct());
    }

    public static TheoryData<int, int> MakerCases()
    {
        var cases = new TheoryData<int, int>();
        for (int maker = 0; maker < 3; maker++) for (int kind = 0; kind < 12; kind++) cases.Add(maker, kind);
        return cases;
    }

    /// <summary>Lowest, highest and random settings: every maker makes valid files that show something and stop when they should.</summary>
    [Theory, MemberData(nameof(MakerCases))]
    public void Makers_MakeValidEffects(int which, int kind)
    {
        var maker = EffectMaker.All()[which];
        if (kind < 2)
            foreach (var s in EffectSetting.Of(maker.GetType()))
            {
                double edge = kind == 0 ? s.Info.Min : s.Info.Max;
                if (s.Type == typeof(float)) s.Set(maker, (float)edge);
                if (s.Type == typeof(int)) s.Set(maker, (int)edge);
                if (s.Type == typeof(bool)) s.Set(maker, kind == 1);
            }
        else maker.Surprise(new Random(kind));
        var effects = maker.Build("Mine");
        var issues = new IssueList();
        var library = new ParticleEffectLibrary();
        foreach (var e in effects)
        {
            var read = ParticleEffect.Deserialize(e.Serialize(), issues)!;
            library.Put(read);
        }
        foreach (var e in library.All) library.Validate(e, null, issues);
        Assert.DoesNotContain(issues.Items, i => i.Severity == IssueSeverity.Error);
        if (kind == 0 && which > 0) return; // everything switched off
        var sim = new ParticleSimulation(library.ProgramOf(effects[0].Id)!, 1);
        sim.Play();
        int most = 0;
        for (int i = 0; i < 60 * 8; i++) { sim.Step(Home); most = Math.Max(most, sim.AliveCount); }
        Assert.InRange(most, 1, 2000);
        Assert.Equal(which == 2, sim.IsPlaying);
    }

    [Theory, InlineData(200, false), InlineData(90, true), InlineData(330, false)]
    public void Slash_SwingsAsFarAsAsked(float sweep, bool up)
    {
        var blade = new SlashMaker { Sweep = sweep, Up = up }.Build("Slash")[0];
        blade.SubEffects.Enabled = false;
        var s = Play(blade, 0.05f);
        float Angle() => MathF.Atan2(s.Particles.Position[0].Y, s.Particles.Position[0].X) * 180 / MathF.PI;
        float at = Angle(), turned = at - (up ? -1 : 1) * sweep * 0.575f;
        turned -= 360 * MathF.Round(turned / 360);
        while (s.Particles.Age[0] + 2 * ParticleSimulation.StepTime < s.Particles.Lifetime[0])
        {
            s.Step(Home);
            float now = Angle(), by = now - at;
            turned += by - 360 * MathF.Round(by / 360);
            at = now;
        }
        Assert.InRange(turned * (up ? 1 : -1), sweep * 0.93f, sweep * 1.07f);
    }

    private static ParticleEffect Orbiting() => Plain(e =>
    {
        Burst(e, 1);
        (e.Main.Loop, e.Main.Space, e.Main.Speed, e.Main.Lifetime) = (false, ParticleSpace.Local, 0, 10);
        (e.Shape.Kind, e.Shape.Position) = (EmitterShape.Point, new Vector2(2, 0));
        (e.Velocity.Enabled, e.Velocity.Orbital) = (true, 1200);
        (e.Trail.Enabled, e.Trail.HideParticles, e.Trail.Time, e.Trail.Width) = (true, true, 0.2f, 0.1f);
    });

    [Fact]
    public void FastOrbit_StaysOnItsCircle()
    {
        var s = Play(Orbiting(), 2);
        Assert.Equal(2, s.Particles.Position[0].Length(), 2);
    }

    [Fact]
    public void CurvedRibbons_AreRound_AndGrowWithTheirObject()
    {
        var q = new RenderQueue2D();
        Play(Orbiting(), 1).Draw(q);
        Assert.True(q.Sprites.Count > ParticleStore.TrailPoints * 2);
        // The middle of every piece is near the circle too, not only its ends.
        Assert.All(q.Sprites, d => Assert.InRange(((d.C0 + d.C1 + d.C2 + d.C3) / 4).Length(), 1.97f, 2.03f));
        for (int i = 1; i < q.Sprites.Count; i++) Assert.Equal(q.Sprites[i - 1].C1, q.Sprites[i].C0);
        q.Clear();
        Play(Orbiting(), 1, pose: new EmitterPose(Matrix3x2.CreateScale(3))).Draw(q);
        Assert.Equal(0.3f, Vector2.Distance(q.Sprites[5].C0, q.Sprites[5].C3), 2);
    }

    [Fact]
    public void Trails_AreOneRibbonWithoutGaps()
    {
        var e = Plain(e => { (e.Trail.Enabled, e.Trail.Time, e.Trail.HideParticles) = (true, 0.5f, true); (e.Main.Speed, e.Main.Lifetime) = (4, 5); });
        Burst(e, 1);
        var q = new RenderQueue2D();
        Play(e, 2).Draw(q);
        Assert.Equal(ParticleStore.TrailPoints - 1, q.Sprites.Count);
        for (int i = 1; i < q.Sprites.Count; i++)
            Assert.Equal((q.Sprites[i - 1].C1, q.Sprites[i - 1].C2), (q.Sprites[i].C0, q.Sprites[i].C3));
        float length = Vector2.Distance(q.Sprites[0].C0, q.Sprites[^1].C1);
        Assert.InRange(length, 1.7f, 2.2f); // half a second at speed 4
        Assert.True(q.Sprites[^1].Color.A < 0.1f);
    }

    [Fact]
    public void ParticlesOutsideTheView_AreNotDrawn()
    {
        var e = Plain();
        Burst(e, 5);
        var s = Play(e, 0.1f);
        var q = new RenderQueue2D { View = new Vector4(10, 10, 20, 20) };
        s.Draw(q);
        Assert.Empty(q.Sprites);
        q.View = new Vector4(-1, -1, 1, 1);
        s.Draw(q);
        Assert.Equal(5, q.Sprites.Count);
    }

    // ------------------------------------------------------------------------------------------------ collisions and added effects

    [Fact]
    public void Ground_BouncesKillsAndStartsAnotherEffect()
    {
        var lib = new ParticleEffectLibrary();
        var splash = Plain(e => e.Main.Lifetime = 100);
        lib.Put(splash);
        var drop = Plain(e => { e.Main.Gravity = 1; (e.Collision.Enabled, e.Collision.With, e.Collision.GroundHeight, e.Collision.Kill, e.Collision.Message) = (true, CollideWith.Ground, -2, true, "splash"); e.Main.Lifetime = 50; });
        Burst(drop, 10);
        drop.SubEffects.Enabled = true;
        drop.SubEffects.Effects.Add(new SubEffect { When = SubEffectWhen.Hit, Effect = new AssetRef(splash.Id), Count = 3 });
        drop.Main.Loop = false;
        var s = Play(drop, 2, lib: lib);
        Assert.Equal(0, s.Particles.Count);
        Assert.Equal(30, s.AliveCount);
        var messages = new List<string>();
        s.TakeMessages(messages.Add);
        s.TakeMessages(messages.Add);
        Assert.Equal(["splash"], messages);

        drop.Collision.Kill = false;
        drop.Collision.Bounce = 0.5f;
        var bounce = Play(drop, 4, lib: lib);
        Assert.All(bounce.Particles.Position.Take(bounce.Particles.Count), p => Assert.True(p.Y >= -2));
    }

    [Fact]
    public void AddedEffects_AreDrawnBehindOrInFront()
    {
        var lib = new ParticleEffectLibrary();
        ParticleEffect Layer(ParticleShape shape) { var e = Plain(e => { e.Main.Lifetime = 100; e.Look.Shape = shape; }); Burst(e, 1); e.Main.Loop = false; lib.Put(e); return e; }
        var (smoke, sparks, fire) = (Layer(ParticleShape.Ring), Layer(ParticleShape.Star), Layer(ParticleShape.Square));
        fire.SubEffects.Enabled = true;
        fire.SubEffects.Effects.Add(new SubEffect { When = SubEffectWhen.Together, Effect = new AssetRef(sparks.Id) });
        fire.SubEffects.Effects.Add(new SubEffect { When = SubEffectWhen.Together, Effect = new AssetRef(smoke.Id), Behind = true });
        fire = ParticleEffect.Deserialize(fire.Serialize(), new IssueList())!; // Behind is kept in the file
        lib.Put(fire);
        var q = new RenderQueue2D();
        Play(fire, 0.1f, lib: lib).Draw(q);
        q.Sort();
        Assert.Equal(new[] { ParticleShape.Ring, ParticleShape.Square, ParticleShape.Star }.Select(s => ParticleShapes.RectOf(s)), q.Sprites.Select(s => s.Source!.Value));
    }

    [Fact]
    public void SceneColliders_StopParticles()
    {
        var scene = new Scene("s");
        var wall = scene.CreateObject("Wall");
        wall.Transform!.Position = new Vector3(3, 0, 0);
        wall.AddComponent(new BoxCollider2D { Size = new Vector2(1, 10) });
        var world = new PhysicsWorld2D(scene, Vector2.Zero);
        var e = Plain(e => { e.Main.Speed = 8; e.Main.Lifetime = 100; e.Shape.Kind = EmitterShape.Cone; (e.Shape.Angle, e.Shape.Rotation, e.Shape.Radius) = (0, -90, 0); e.Collision.Enabled = true; });
        Burst(e, 4);
        e.Main.Loop = false;
        var s = Play(e, 1, pose: new EmitterPose(Matrix3x2.Identity, world));
        Assert.All(s.Particles.Position.Take(4), p => Assert.True(p.X < 2.5f));
        e.Collision.Layers = 2; // the wall is on layer 0
        Assert.All(Play(e, 1, pose: new EmitterPose(Matrix3x2.Identity, world)).Particles.Position.Take(4), p => Assert.True(p.X > 7));
    }

    [Fact]
    public void EffectsThatAddThemselves_StopAtTheLimit()
    {
        var lib = new ParticleEffectLibrary();
        var e = Plain(e => e.Main.Lifetime = 0.1f);
        Burst(e, 2);
        e.SubEffects.Enabled = true;
        e.SubEffects.Effects.Add(new SubEffect { When = SubEffectWhen.Death, Effect = new AssetRef(e.Id), Count = 2 });
        lib.Put(e);
        var program = lib.ProgramOf(e.Id)!;
        int depth = 0;
        for (var p = program; p.Added.Count > 0; p = p.Added[0].Program) depth++;
        Assert.Equal(ParticleProgram.MaxDepth, depth);
        Play(e, 2, lib: lib);
        var issues = new IssueList();
        lib.Validate(e, null, issues);
        Assert.Contains(issues.Items, i => i.Code == ParticleIssueCodes.EffectDepth);
    }

    // ------------------------------------------------------------------------------------------------ files

    [Fact]
    public void EveryPreset_RunsShowsSomething_AndSurvivesSaving()
    {
        Assert.Equal(30, ParticlePresets.All.Count);
        Assert.Equal(ParticlePresets.All.Count, ParticlePresets.All.Select(p => p.Id).Distinct().Count());
        foreach (var preset in ParticlePresets.All)
        {
            Assert.Contains(preset.Category, ParticlePresets.Categories);
            var effects = preset.Build();
            var lib = new ParticleEffectLibrary();
            foreach (var e in effects)
            {
                var issues = new IssueList();
                var copy = ParticleEffect.Deserialize(e.Serialize(), issues);
                Assert.True(copy is not null && issues.Items.Count == 0, $"{preset.Id}: {string.Join("; ", issues.Items)}");
                Assert.Equal(e.Serialize(), copy!.Serialize());
                lib.Put(copy);
            }
            foreach (var e in lib.All)
            {
                var issues = new IssueList();
                lib.Validate(e, null, issues);
                Assert.True(issues.Items.Count == 0, $"{preset.Id}: {string.Join("; ", issues.Items)}");
            }
            var s = new ParticleSimulation(lib.ProgramOf(effects[0].Id)!, 1);
            s.Play();
            int most = 0;
            var pose = Home;
            for (int i = 0; i < 180; i++)
            {
                s.Step(pose);
                var q = new RenderQueue2D();
                s.Draw(q);
                most = Math.Max(most, q.Sprites.Count);
                Assert.All(q.Sprites, d => Assert.True(float.IsFinite(d.C0.X + d.C2.Y) && d.Color.A <= 1));
            }
            Assert.True(most > 0, preset.Id);
            Assert.True(s.IsPlaying == effects[0].Main.Loop || s.AliveCount > 0, preset.Id);
        }
    }

    [Fact]
    public void Loading_KeepsWhatItDoesNotKnow_AndRefusesWhatIsWrong()
    {
        var root = JsonNode.Parse(Plain().Serialize())!.AsObject();
        root["graph"] = new JsonObject { ["nodes"] = new JsonArray("future") };
        root["modules"]!["hologram"] = new JsonObject { ["power"] = 3 };
        root["modules"]!["main"]!["wobble"] = 9;
        var issues = new IssueList();
        var e = ParticleEffect.Deserialize(root.ToJsonString(), issues);
        Assert.NotNull(e);
        Assert.Equal(3, issues.Items.Count(i => i.Code == ParticleIssueCodes.UnknownSetting));
        var saved = JsonNode.Parse(e.Serialize())!;
        Assert.Equal("future", (string?)saved["graph"]!["nodes"]![0]);
        Assert.Equal(3, (int)saved["modules"]!["hologram"]!["power"]!);
        Assert.Equal(9, (int)saved["modules"]!["main"]!["wobble"]!);

        foreach (var (key, bad) in new (string, JsonNode)[] { ("size", "big"), ("maxParticles", 999999), ("lifetime", new JsonObject { ["random"] = new JsonArray(1) }), ("lifetime", -3), ("space", "Mars"), ("color", "red"), ("loop", 1) })
        {
            var broken = JsonNode.Parse(Plain().Serialize())!;
            broken["modules"]!["main"]![key] = bad.DeepClone();
            var list = new IssueList();
            Assert.Null(ParticleEffect.Deserialize(broken.ToJsonString(), list));
            Assert.Contains(list.Items, i => i.Code == ParticleIssueCodes.InvalidSetting && i.JsonPath == "modules.main." + key);
        }
    }

    /// <summary>docs/schemas/effect.schema.json is made from the module classes. Set UPDATE_SCHEMAS=1 to write it again.</summary>
    [Fact]
    public void Schema_DocumentsEverySetting()
    {
        var file = Path.Combine(Assertions.RepoRoot(), "docs", "schemas", "effect.schema.json");
        var made = Schema();
        if (Environment.GetEnvironmentVariable("UPDATE_SCHEMAS") == "1") File.WriteAllText(file, made);
        Assert.Equal(made, File.ReadAllText(file).Replace("\r\n", "\n"));
    }

    private static string Schema()
    {
        static JsonObject Part(Type type, bool enabled)
        {
            var p = new JsonObject();
            if (enabled) p["enabled"] = new JsonObject { ["type"] = "boolean" };
            foreach (var s in EffectSetting.Of(type))
            {
                var o = new JsonObject();
                if (s.Type == typeof(ParticleValue)) o["$ref"] = "#/$defs/value";
                else if (s.Type == typeof(ParticleGradient)) o["$ref"] = "#/$defs/gradient";
                else if (s.Type == typeof(Color)) o["$ref"] = "#/$defs/color";
                else if (s.Type == typeof(Vector2)) o["$ref"] = "#/$defs/vector2";
                else if (s.Type == typeof(AssetRef)) o["$ref"] = "#/$defs/idOrNull";
                else if (s.Type.IsEnum) o["enum"] = new JsonArray(Enum.GetNames(s.Type).Select(n => (JsonNode)n).ToArray());
                else if (s.Type.IsGenericType) (o["type"], o["maxItems"], o["items"]) = ("array", ParticleEffect.MaxListItems, Part(s.Type.GetGenericArguments()[0], false));
                else o["type"] = s.Type == typeof(bool) ? "boolean" : s.Type == typeof(string) ? "string" : s.Type == typeof(int) ? "integer" : "number";
                if (!double.IsNaN(s.Info.Min) && !o.ContainsKey("$ref")) o["minimum"] = s.Info.Min;
                if (!double.IsNaN(s.Info.Max) && !o.ContainsKey("$ref")) o["maximum"] = s.Info.Max;
                o["description"] = s.Info.Help + (o.ContainsKey("$ref") && !double.IsNaN(s.Info.Min) ? $" From {s.Info.Min} to {s.Info.Max}." : "");
                p[s.Key] = o;
            }
            if (type != typeof(EffectControl)) p["links"] = new JsonObject { ["$ref"] = "#/$defs/links" };
            if (type == typeof(SubEffect)) p["controls"] = new JsonObject { ["$ref"] = "#/$defs/layerControls" };
            return new JsonObject { ["type"] = "object", ["properties"] = p };
        }
        var modules = new JsonObject();
        foreach (var m in new ParticleEffect().Modules)
        {
            modules[m.Key] = Part(m.GetType(), !m.Always);
            modules[m.Key]!["description"] = m.Help;
        }
        var root = JsonNode.Parse("""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "title": "Particle effect (Effects/<Name>.effect.json)",
          "description": "Played by ParticleSystem2D. Left-out settings have their default value. Settings and modules this version does not know are kept in the file (warning TS1683). See docs/ai/PARTICLE_EFFECTS.md.",
          "type": "object",
          "required": ["formatVersion", "id"],
          "properties": {
            "$schema": { "type": "string" },
            "formatVersion": { "const": 1 },
            "id": { "type": "string", "pattern": "^[A-Za-z0-9_.-]{1,64}$" },
            "name": { "type": "string" },
            "controls": { "type": "array", "maxItems": 32, "description": "Named values that objects, layers and blocks can change. Connect settings to them with \"links\".", "items": {} },
            "calculations": { "type": "array", "maxItems": 64, "description": "Values worked out from controls or other calculations. Use their id in \"links\" like the id of a control.", "items": {} },
            "modules": { "type": "object" },
            "places": { "type": "object", "description": "Where pieces are in the Connect view of the editor.", "additionalProperties": { "$ref": "#/$defs/vector2" } }
          },
          "$defs": {
            "id": { "type": "string", "pattern": "^[A-Za-z0-9_.-]{1,64}$" },
            "controlValue": { "description": "A number, a color, or true or false. It decides the type of the control.", "anyOf": [ { "type": "number" }, { "$ref": "#/$defs/color" }, { "type": "boolean" } ] },
            "links": { "type": "object", "description": "Setting (key) that follows a control or calculation: its id, or { \"from\": id, \"how\": … }. Set replaces the setting, Multiply keeps its form, Recolor (colors only) keeps white and light.", "additionalProperties": { "oneOf": [
              { "$ref": "#/$defs/id" },
              { "type": "object", "required": ["from"], "properties": { "from": { "$ref": "#/$defs/id" }, "how": { "enum": ["Set", "Multiply", "Recolor"] } } } ] } },
            "layerControls": { "type": "object", "description": "Values for the controls of the added effect, or { \"from\": id } to follow a control of this effect.", "additionalProperties": { "anyOf": [
              { "$ref": "#/$defs/controlValue" },
              { "type": "object", "required": ["from"], "properties": { "from": { "$ref": "#/$defs/id" }, "value": { "$ref": "#/$defs/controlValue" } } } ] } },
            "idOrNull": { "type": ["string", "null"], "pattern": "^[A-Za-z0-9_.-]{1,64}$" },
            "vector2": { "type": "array", "items": { "type": "number" }, "minItems": 2, "maxItems": 2 },
            "color": { "type": "string", "pattern": "^#?([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$" },
            "curve": { "type": "array", "minItems": 1, "maxItems": 32, "items": { "type": "object", "required": ["time", "value"], "properties": {
              "time": { "type": "number", "minimum": 0, "maximum": 1 }, "value": { "type": "number" }, "shape": { "enum": ["Smooth", "Straight", "Step"] },
              "in": { "type": "number", "description": "Own slope before the key." }, "out": { "type": "number", "description": "Own slope after the key." } } } },
            "value": { "description": "A number, a random range, a curve, or a random mix of two curves.", "oneOf": [
              { "type": "number" },
              { "type": "object", "required": ["random"], "properties": { "random": { "type": "array", "items": { "type": "number" }, "minItems": 2, "maxItems": 2 } } },
              { "type": "object", "required": ["curve"], "properties": { "curve": { "$ref": "#/$defs/curve" } } },
              { "type": "object", "required": ["curves"], "properties": { "curves": { "type": "array", "items": { "$ref": "#/$defs/curve" }, "minItems": 2, "maxItems": 2 } } } ] },
            "gradient": { "type": "object", "properties": {
              "colors": { "type": "array", "minItems": 1, "maxItems": 16, "items": { "type": "object", "required": ["time", "color"], "properties": { "time": { "type": "number", "minimum": 0, "maximum": 1 }, "color": { "$ref": "#/$defs/color" } } } },
              "opacity": { "type": "array", "minItems": 1, "maxItems": 16, "items": { "type": "object", "required": ["time", "value"], "properties": { "time": { "type": "number", "minimum": 0, "maximum": 1 }, "value": { "type": "number", "minimum": 0, "maximum": 1 } } } } } }
          }
        }
        """)!;
        root["properties"]!["modules"]!["properties"] = modules;
        foreach (var (key, type) in new[] { ("controls", typeof(EffectControl)), ("calculations", typeof(EffectCalculation)) })
        {
            var part = Part(type, false);
            part["properties"]!["id"] = new JsonObject { ["$ref"] = "#/$defs/id" };
            if (type == typeof(EffectControl)) part["properties"]!["value"] = new JsonObject { ["$ref"] = "#/$defs/controlValue" };
            part["required"] = new JsonArray("id");
            root["properties"]![key]!["items"] = part;
        }
        return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n") + "\n";
    }

    [Fact]
    public void Curves_GoThroughTheirKeys_AndStayBetweenThem()
    {
        var c = ParticleCurve.Through(0, 1, 1, 0.2f);
        Assert.Equal(1, c.Evaluate(1 / 3f), 3);
        for (int i = 0; i <= 100; i++) Assert.InRange(c.Evaluate(i / 100f), -0.001f, 1.001f);
        var step = new ParticleCurve(new CurveKey(0, 5, CurveShape.Step), new CurveKey(0.5f, 8));
        Assert.Equal((5f, 8f), (step.Evaluate(0.49f), step.Evaluate(0.5f)));
        var bent = new ParticleCurve(new CurveKey(0, 0, Out: 5), new CurveKey(1, 0, In: -5));
        Assert.True(bent.Evaluate(0.5f) > 1);
        var value = new ParticleValue(ParticleCurve.Line(0, 1), ParticleCurve.Line(2, 3));
        Assert.Equal(1.5f, new Sampler(value).At(0.5f, 0.5f), 2);
    }

    [Fact]
    public void Project_FindsChecksAndBuildsEffects()
    {
        using var dir = new TempDir();
        var project = ProjectCreator.Create(dir.Path, "Fx");
        var fire = ParticlePresets.Default.Build()[0];
        File.WriteAllText(Path.Combine(project.RootPath, "Effects", "Fire.effect.json"), fire.Serialize());
        var (opened, _) = ProjectLoader.Open(project.RootPath);
        Assert.Equal(AssetType.ParticleEffect, opened!.Assets.Get(fire.Id)!.Type);
        Assert.True(ProjectValidator.Validate(project.RootPath).IsValid);
        fire.Look.Texture = new AssetRef("missing");
        File.WriteAllText(Path.Combine(project.RootPath, "Effects", "Fire.effect.json"), fire.Serialize());
        Assert.Contains(ProjectValidator.Validate(project.RootPath).Issues, i => i.Code == ParticleIssueCodes.EffectReference);
    }

    [Fact]
    public void OldEmitter_BecomesAnEffectThatLooksTheSame()
    {
        var old = new ParticleEmitter2D { Burst = 12, EmissionRate = 0, LifetimeMin = 2, LifetimeMax = 2, SpeedMin = 3, SpeedMax = 3, Direction = 0, Spread = 0, StartSize = 0.2f, EndSize = 0.4f, Loop = false, Gravity = new Vector2(0, -2) };
        var e = ParticleEffect.FromEmitter(old, "Old");
        var issues = new IssueList();
        Assert.NotNull(ParticleEffect.Deserialize(e.Serialize(), issues));
        var s = Play(e, 1.0167f);
        Assert.Equal(12, s.AliveCount);
        Assert.InRange(s.Particles.Position[0].X, 2.9f, 3.1f);
        Assert.InRange(s.Particles.Position[0].Y, -1.1f, -0.9f);
        var q = new RenderQueue2D();
        s.Draw(q);
        Assert.InRange(Vector2.Distance(q.Sprites[0].C0, q.Sprites[0].C1), 0.29f, 0.31f);
    }

    // ------------------------------------------------------------------------------------------------ in a game

    private static (SceneRunner Runner, Scene Scene, ParticleSystem2D System) Game(ParticleEffect effect, BlockScriptDocument? script = null)
    {
        var lib = new ParticleEffectLibrary();
        lib.Put(effect);
        var scene = new Scene("s");
        var o = scene.CreateObject("Torch");
        var system = new ParticleSystem2D { Effect = new AssetRef(effect.Id), PlayOnStart = script is null };
        o.AddComponent(system);
        var services = new GameServices();
        services.Register(lib);
        services.Physics2D = new PhysicsWorld2D(scene, Vector2.Zero);
        if (script is not null)
        {
            var scripts = new VisualScriptLibrary();
            scripts.Add(script);
            services.Register(scripts);
            o.AddComponent(new VisualScript { Script = new AssetRef(script.Id) });
        }
        return (new SceneRunner(scene, services), scene, system);
    }

    private static void Frames(SceneRunner r, int n) { for (int i = 0; i < n; i++) r.Update(1 / 60f); }

    [Fact]
    public void Component_PlaysChangesAndRemovesItself()
    {
        var (runner, scene, system) = Game(Plain(e => { e.Emission.Rate = 60; e.Main.Speed = 1; }));
        system.SizeFactor = 2;
        Frames(runner, 30);
        Assert.InRange(system.AliveCount, 27, 31);
        Assert.Equal(2, system.Simulation!.Particles.Size[0]);
        system.Emitting = false;
        Frames(runner, 70);
        Assert.Equal(0, system.AliveCount);
        system.Emitting = true;
        Frames(runner, 10);
        Assert.True(system.AliveCount > 5);

        var shown = ParticleSystem2D.Spawn(scene, "test", 4, 5)!;
        shown.Simulation!.Stop();
        Assert.Equal(2, scene.Objects.Count);
        Frames(runner, 2);
        Assert.Single(scene.Objects);
        Assert.Null(ParticleSystem2D.Spawn(scene, "nothing", 0, 0));
    }

    [Fact]
    public void Budget_LimitsAllEffectsTogether_AndComesBack()
    {
        var (runner, scene, system) = Game(Plain(e => { e.Emission.Rate = 6000; e.Main.Lifetime = 100; e.Main.MaxParticles = 5000; }));
        var budget = ParticleBudget.For(scene.Services!);
        budget.Limit = 1000;
        var second = scene.CreateObject("Two");
        second.AddComponent(new ParticleSystem2D { Effect = system.Effect });
        Frames(runner, 60);
        Assert.InRange(budget.Alive, 900, 1000);
        scene.Remove(system.GameObject!.Id);
        Frames(runner, 60);
        Assert.InRange(second.GetComponent<ParticleSystem2D>()!.AliveCount, 900, 1000);
    }

    [Fact]
    public void Blocks_PlayChangeAndWaitForAnEffect()
    {
        var script = BlockHarness.Script("""
          [
            { "block": "vfx.rate", "inputs": { "object": "Torch", "percent": 200 } },
            { "block": "vfx.color", "inputs": { "object": "", "color": "#FF0000" } },
            { "block": "vfx.play", "inputs": { "object": "" } },
            { "block": "vfx.waitDone", "inputs": { "object": "" } },
            { "block": "variables.set", "inputs": { "variable": "state", "value": 1 } },
            { "block": "vfx.burst", "inputs": { "count": 7, "object": "" } },
            { "block": "vfx.position", "inputs": { "object": "Torch", "x": 3, "y": 4 } },
            { "block": "vfx.spawn", "inputs": { "effect": "Test", "x": 1, "y": 2 } }
          ]
        """, """[ { "name": "state", "default": 0 } ]""");
        var doc = BlockHarness.Parse(script);
        var (runner, scene, system) = Game(Plain(e => { e.Emission.Rate = 60; e.Main.Loop = false; e.Main.Duration = 0.5f; e.Main.Lifetime = 0.5f; }), doc);
        Frames(runner, 20);
        Assert.Equal(new Color(1, 0, 0), system.Tint);
        Assert.InRange(system.AliveCount, 30, 45); // twice the rate
        Assert.Single(scene.Objects);
        Frames(runner, 45);
        Assert.Equal(2, scene.Objects.Count); // the effect shown at 1, 2
        Assert.Equal(new Vector3(3, 4, 0), system.GameObject!.Transform!.Position);
        Assert.True(system.AliveCount >= 7);
        Assert.All(BlockLibrary.Default.All.Where(b => b.Category == BlockCategories.Vfx), b => Assert.NotEmpty(b.Code));
    }

    [Fact]
    public void CurveKeptWithinLimits_StaysThere_AndKeepsItsPoints()
    {
        var steep = ParticleCurve.Through(0, 1, 0);
        steep = new ParticleCurve(steep.Keys.Select(k => k with { In = 500, Out = 500 }).ToArray());
        Assert.Contains(steep.Bake(), v => v is < -0.1f or > 1.1f);
        var tamed = steep.Within(0, 1);
        Assert.All(tamed.Bake(), v => Assert.InRange(v, -0.001f, 1.001f));
        Assert.Equal(steep.Keys.Select(k => (k.Time, k.Value)), tamed.Keys.Select(k => (k.Time, k.Value)));
    }

    // ------------------------------------------------------------------------------------------------ speed

    [Fact]
    public void TenThousandParticles_RunWithoutAllocating_AndFastEnough()
    {
        var e = Plain(e =>
        {
            e.Emission.Rate = 10000; e.Main.Lifetime = (0.9f, 1.1f); e.Main.MaxParticles = 10000; e.Main.Gravity = 1; e.Main.Speed = 3;
            e.Force.Enabled = true; e.Force.Noise = 2; e.Color.Enabled = true; e.Size.Enabled = true;
        });
        var s = Play(e, 2);
        Assert.InRange(s.AliveCount, 9000, 10000);
        var q = new RenderQueue2D();
        for (int i = 0; i < 5; i++) { s.Step(Home); q.Clear(); s.Draw(q); q.Sort(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) { s.Step(Home); q.Clear(); s.Draw(q); q.Sort(); }
        double ms = watch.Elapsed.TotalMilliseconds / 60;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(bytes < 20_000, $"{bytes} bytes in 60 frames");
        Assert.True(ms < 60, $"{ms:F1} ms per frame"); // generous: test machines are slow and this is a debug build
        Console.WriteLine($"10000 particles: {ms:F2} ms per frame");
    }
}
