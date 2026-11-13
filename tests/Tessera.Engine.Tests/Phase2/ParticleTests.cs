using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Rendering2D;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Tilemaps;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

public class ParticleTests
{
    private const float Frame = 1f / 60f;

    private static (Scene Scene, GameObject Obj, ParticleEmitter2D Emitter) MakeEmitter(ParticleEmitter2D emitter, bool playing = true, Vector3? position = null)
    {
        var scene = new Scene("Fx", "fx-scene") { Services = playing ? new GameServices() : null };
        var obj = scene.CreateObject("Emitter");
        if (position is { } p) obj.Transform!.Position = p;
        obj.AddComponent(emitter);
        return (scene, obj, emitter);
    }

    private static void Run(ParticleEmitter2D e, float seconds, float dt = Frame)
    {
        int steps = (int)MathF.Round(seconds / dt);
        for (int i = 0; i < steps; i++) e.OnUpdate(dt);
    }

    private static void AssertNear(Vector2 expected, Vector2 actual, float eps = 1e-3f) =>
        Assert.True(Vector2.Distance(expected, actual) <= eps, $"Expected {expected}, got {actual}");

    // ------------------------------------------------------------------------------------------------ emission

    [Fact]
    public void Emitter_PoolCap_IsNeverExceeded()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { MaxParticles = 10, EmissionRate = 1000, LifetimeMin = 10, LifetimeMax = 10, Seed = 1 });
        e.Play();
        Run(e, 1);
        Assert.Equal(10, e.AliveCount);
        Assert.Equal(10, e.Capacity);
        Assert.Equal(10, e.TotalEmitted);
        Assert.Equal(0, e.Emit(5));
    }

    [Fact]
    public void Emitter_MaxParticles_IsClampedToLimits()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { MaxParticles = 50_000, Seed = 1 });
        e.Play();
        Assert.Equal(ParticleEmitter2D.MaxPoolSize, e.Capacity);
        e.MaxParticles = 0;
        e.Play();
        Assert.Equal(1, e.Capacity);
    }

    [Fact]
    public void Emitter_ShrinkingPool_KeepsParticlesThatFit()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { MaxParticles = 20, Burst = 20, EmissionRate = 0, LifetimeMin = 5, LifetimeMax = 5, Seed = 3 });
        e.Play();
        Assert.Equal(20, e.AliveCount);
        e.MaxParticles = 8;
        e.Simulate(Frame);
        Assert.Equal(8, e.Capacity);
        Assert.Equal(8, e.AliveCount);
    }

    [Fact]
    public void Emitter_Burst_EmitsImmediately_AndAtEveryCycle()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { Burst = 25, EmissionRate = 0, Duration = 0.5f, LifetimeMin = 10, LifetimeMax = 10, Seed = 7 });
        e.Play();
        Assert.Equal(25, e.AliveCount);
        Run(e, 0.25f);
        Assert.Equal(25, e.AliveCount);
        Run(e, 0.3f); // crosses the 0.5 s cycle boundary
        Assert.Equal(50, e.AliveCount);
    }

    [Fact]
    public void Emitter_EmissionRate_OverOneSecond_WithinTolerance()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { EmissionRate = 50, Duration = 10, LifetimeMin = 10, LifetimeMax = 10, MaxParticles = 1000, Seed = 11 });
        e.Play();
        Run(e, 1);
        Assert.InRange(e.AliveCount, 48, 52);
    }

    [Fact]
    public void Emitter_EmissionRate_IsFrameRateIndependent()
    {
        var (_, _, a) = MakeEmitter(new ParticleEmitter2D { EmissionRate = 30, Duration = 10, LifetimeMin = 10, LifetimeMax = 10, Seed = 1 });
        var (_, _, b) = MakeEmitter(new ParticleEmitter2D { EmissionRate = 30, Duration = 10, LifetimeMin = 10, LifetimeMax = 10, Seed = 1 });
        a.Play(); b.Play();
        Run(a, 2, 1f / 144f);
        Run(b, 2, 1f / 20f);
        Assert.InRange(a.AliveCount, 58, 62);
        Assert.InRange(b.AliveCount, 58, 62);
    }

    [Fact]
    public void Emitter_SameSeed_IsDeterministic_DifferentSeedsDiffer()
    {
        ParticleEmitter2D Make(int seed) => new() { EmissionRate = 40, Burst = 5, Spread = 120, SpeedMin = 1, SpeedMax = 4, LifetimeMin = 0.5f, LifetimeMax = 2, Gravity = new Vector2(0, -3), Seed = seed };
        var (_, _, a) = MakeEmitter(Make(42));
        var (_, _, b) = MakeEmitter(Make(42));
        var (_, _, c) = MakeEmitter(Make(43));
        foreach (var e in new[] { a, b, c }) { e.Play(); Run(e, 1.5f); }

        Assert.Equal(a.AliveCount, b.AliveCount);
        Assert.Equal(a.Particles.ToArray(), b.Particles.ToArray());
        Assert.NotEqual(a.Particles.ToArray(), c.Particles.ToArray());

        // Play() re-seeds: replaying gives the same burst again.
        a.Stop(clear: true); b.Stop(clear: true);
        a.Play(); b.Play();
        Assert.Equal(5, a.AliveCount);
        Assert.Equal(a.Particles.ToArray(), b.Particles.ToArray());
    }

    [Fact]
    public void Emitter_Lifetime_Expires()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { Burst = 10, EmissionRate = 0, LifetimeMin = 0.5f, LifetimeMax = 0.5f, Seed = 2 });
        e.Play();
        Run(e, 0.4f);
        Assert.Equal(10, e.AliveCount);
        Run(e, 0.2f);
        Assert.Equal(0, e.AliveCount);
    }

    [Fact]
    public void Emitter_Gravity_AcceleratesParticles()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { Burst = 1, EmissionRate = 0, SpeedMin = 0, SpeedMax = 0, Gravity = new Vector2(0, -10), LifetimeMin = 5, LifetimeMax = 5, Seed = 5 });
        e.Play();
        Run(e, 1, 0.01f);
        var p = e.Particles[0];
        Assert.InRange(p.Velocity.Y, -10.01f, -9.99f);
        Assert.InRange(p.Position.Y, -5.2f, -4.8f);
        Assert.Equal(0, p.Position.X, 4);
    }

    [Fact]
    public void Emitter_DirectionAndSpread_ControlVelocity()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { Burst = 20, EmissionRate = 0, SpeedMin = 2, SpeedMax = 2, Direction = 0, Spread = 0, Seed = 9 });
        e.Play();
        foreach (var p in e.Particles.ToArray()) AssertNear(new Vector2(2, 0), p.Velocity);

        var (_, _, up) = MakeEmitter(new ParticleEmitter2D { Burst = 200, EmissionRate = 0, MaxParticles = 200, SpeedMin = 1, SpeedMax = 1, Direction = 90, Spread = 60, Seed = 9 });
        up.Play();
        foreach (var p in up.Particles.ToArray())
        {
            float angle = MathF.Atan2(p.Velocity.Y, p.Velocity.X) * 180f / MathF.PI;
            Assert.InRange(angle, 59.9f, 120.1f);
        }
    }

    [Fact]
    public void Emitter_Direction_FollowsObjectRotation_InWorldSpace()
    {
        var (_, obj, e) = MakeEmitter(new ParticleEmitter2D { Burst = 1, EmissionRate = 0, SpeedMin = 1, SpeedMax = 1, Direction = 0, Spread = 0, Seed = 1 });
        obj.Transform!.Rotation = new Vector3(0, 0, 90);
        e.Play();
        AssertNear(new Vector2(0, 1), e.Particles[0].Velocity);
    }

    [Fact]
    public void Emitter_WorldSpace_ParticlesStayWhereEmitted()
    {
        var (scene, obj, e) = MakeEmitter(new ParticleEmitter2D { Burst = 1, EmissionRate = 0, SpeedMin = 0, SpeedMax = 0, LifetimeMin = 5, LifetimeMax = 5, WorldSpace = true, Seed = 1 }, position: new Vector3(5, 0, 0));
        e.Play();
        AssertNear(new Vector2(5, 0), e.Particles[0].Position);
        obj.Transform!.Position = new Vector3(10, 0, 0);
        e.Simulate(Frame);
        var queue = new RenderQueue2D();
        queue.Build(scene);
        var s = Assert.Single(queue.Sprites);
        AssertNear(new Vector2(5, 0), (s.C0 + s.C2) / 2);
    }

    [Fact]
    public void Emitter_LocalSpace_ParticlesMoveWithObject()
    {
        var (scene, obj, e) = MakeEmitter(new ParticleEmitter2D { Burst = 1, EmissionRate = 0, SpeedMin = 0, SpeedMax = 0, LifetimeMin = 5, LifetimeMax = 5, WorldSpace = false, StartSize = 1, EndSize = 1, Seed = 1 }, position: new Vector3(5, 0, 0));
        e.Play();
        AssertNear(Vector2.Zero, e.Particles[0].Position);
        obj.Transform!.Position = new Vector3(10, 0, 0);
        obj.Transform.Scale = new Vector3(2, 2, 1);
        var queue = new RenderQueue2D();
        queue.Build(scene);
        var s = Assert.Single(queue.Sprites);
        AssertNear(new Vector2(10, 0), (s.C0 + s.C2) / 2);
        AssertNear(new Vector2(2, 2), s.C2 - s.C0); // size scales with the object
    }

    [Fact]
    public void Emitter_StopAndPlay()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { EmissionRate = 20, LifetimeMin = 10, LifetimeMax = 10, Seed = 4 });
        Assert.False(e.IsEmitting);
        e.Play();
        Assert.True(e.IsEmitting);
        Run(e, 0.5f);
        int alive = e.AliveCount;
        Assert.True(alive > 0);

        e.Stop();
        Assert.False(e.IsEmitting);
        Run(e, 0.5f);
        Assert.Equal(alive, e.AliveCount); // no new particles, existing ones live on

        e.Stop(clear: true);
        Assert.Equal(0, e.AliveCount);

        Assert.Equal(3, e.Emit(3)); // manual emission works while stopped
        Assert.Equal(3, e.AliveCount);
        Assert.Equal(0, e.Emit(-1));
    }

    [Fact]
    public void Emitter_NonLooping_StopsAfterDuration()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { Loop = false, Duration = 0.5f, EmissionRate = 10, Burst = 2, LifetimeMin = 0.2f, LifetimeMax = 0.2f, Seed = 8 });
        e.Play();
        Run(e, 0.6f);
        Assert.False(e.IsEmitting);
        Assert.InRange(e.TotalEmitted, 6, 8); // burst 2 + ~5 from rate
        Run(e, 0.5f);
        Assert.Equal(0, e.AliveCount);
    }

    [Fact]
    public void Emitter_IgnoresInvalidDeltaTime()
    {
        var (_, _, e) = MakeEmitter(new ParticleEmitter2D { Burst = 3, EmissionRate = 100, Seed = 1 });
        e.Play();
        e.Simulate(0);
        e.Simulate(-1);
        e.Simulate(float.NaN);
        e.Simulate(float.PositiveInfinity);
        Assert.Equal(3, e.AliveCount);
        Assert.All(e.Particles.ToArray(), p => Assert.Equal(0, p.Age));
    }

    [Fact]
    public void Emitter_EditMode_DoesNotSimulateOrDraw()
    {
        var (scene, _, e) = MakeEmitter(new ParticleEmitter2D { Burst = 5, Seed = 1 }, playing: false);
        e.Play();
        e.OnUpdate(1);
        Assert.All(e.Particles.ToArray(), p => Assert.Equal(0, p.Age));
        var queue = new RenderQueue2D();
        queue.Build(scene);
        Assert.Empty(queue.Sprites);
    }

    [Fact]
    public void Emitter_WithSceneRunner_PlaysOnStart_AndHonoursTimeScaleAndPause()
    {
        var scene = new Scene("Fx", "fx");
        var obj = scene.CreateObject("Emitter");
        var e = obj.AddComponent(new ParticleEmitter2D { EmissionRate = 60, Duration = 100, LifetimeMin = 100, LifetimeMax = 100, MaxParticles = 1000, Seed = 3 });
        var runner = new SceneRunner(scene);
        runner.Services.Time.TimeScale = 0.5f;
        for (int i = 0; i < 60; i++) runner.Update(Frame);
        Assert.True(e.IsEmitting);
        Assert.InRange(e.AliveCount, 28, 32); // 1 real second at half speed = 0.5 s × 60/s

        runner.Paused = true;
        int before = e.AliveCount;
        for (int i = 0; i < 30; i++) runner.Update(Frame);
        Assert.Equal(before, e.AliveCount);
        runner.Shutdown();
    }

    // -------------------------------------------------------------------------------------------------- rendering

    [Fact]
    public void Render_InterpolatesSizeAndColor_AndUsesTextureFrame()
    {
        var (scene, obj, e) = MakeEmitter(new ParticleEmitter2D
        {
            Burst = 1, EmissionRate = 0, SpeedMin = 0, SpeedMax = 0, LifetimeMin = 1, LifetimeMax = 1, StartSize = 1, EndSize = 0,
            StartColor = new Color(1, 0, 0, 1), EndColor = new Color(0, 0, 1, 0), Texture = new AssetRef("spark"), Frame = 3, Layer = 4, Order = 2, Seed = 1,
        });
        e.Play();
        e.Simulate(0.5f);
        var queue = new RenderQueue2D();
        queue.Build(scene);
        var s = Assert.Single(queue.Sprites);
        Assert.Equal("spark", s.TextureId);
        Assert.Equal(3, s.Frame);
        Assert.Equal(4, s.Layer);
        Assert.Equal(2, s.Order);
        Assert.Same(obj, s.Owner);
        AssertNear(new Vector2(0.5f, 0.5f), s.C2 - s.C0);
        Assert.Equal(0.5f, s.Color.R, 3);
        Assert.Equal(0.5f, s.Color.B, 3);
        Assert.Equal(0.5f, s.Color.A, 3);
    }

    [Fact]
    public void Render_NoTexture_DrawsSolidQuads()
    {
        var (scene, _, e) = MakeEmitter(new ParticleEmitter2D { Burst = 4, EmissionRate = 0, Seed = 1 });
        e.Play();
        var queue = new RenderQueue2D();
        queue.Build(scene);
        Assert.Equal(4, queue.Sprites.Count);
        Assert.All(queue.Sprites, s => Assert.Null(s.TextureId));
    }

    [Fact]
    public void Simulation_AndRendering_DoNotAllocateAfterWarmup()
    {
        var (scene, obj, e) = MakeEmitter(new ParticleEmitter2D { EmissionRate = 500, MaxParticles = 300, LifetimeMin = 0.2f, LifetimeMax = 0.6f, Gravity = new Vector2(0, -9.8f), Seed = 1 });
        e.Play();
        var queue = new RenderQueue2D();
        for (int i = 0; i < 120; i++) { e.Simulate(Frame); queue.Clear(); e.CollectSprites(scene, obj, queue); }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 300; i++)
        {
            e.Simulate(Frame);
            queue.Clear();
            e.CollectSprites(scene, obj, queue);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1024, $"Particle update/render allocated {allocated} bytes after warmup");
        Assert.True(e.AliveCount > 50);
    }

    // -------------------------------------------------------------------------------------------------- serialization

    [Fact]
    public void Serialization_RoundTripsEmitter()
    {
        ComponentRegistry.Default.Register<ParticleEmitter2D>();
        var (scene, _, e) = MakeEmitter(new ParticleEmitter2D
        {
            Texture = new AssetRef("spark"), Frame = 2, PlayOnStart = false, Loop = false, Duration = 2.5f, EmissionRate = 33, Burst = 4,
            MaxParticles = 250, LifetimeMin = 0.25f, LifetimeMax = 0.75f, SpeedMin = 0.5f, SpeedMax = 3, Direction = 45, Spread = 90,
            Gravity = new Vector2(0, -9.8f), StartSize = 0.3f, EndSize = 0.1f, StartColor = Color.Parse("#FF8000"), EndColor = Color.Parse("#FF000000"),
            WorldSpace = false, Seed = 1234, Layer = 3, Order = -2,
        });
        var serializer = new SceneSerializer();
        var issues = new IssueList();
        var loaded = serializer.Deserialize(serializer.Serialize(scene), issues);
        Assertions.NoErrors(issues.Items);
        var l = loaded!.FindByName("Emitter")!.GetComponent<ParticleEmitter2D>()!;
        Assert.Equal("spark", l.Texture.Id);
        Assert.Equal(2, l.Frame);
        Assert.False(l.PlayOnStart);
        Assert.False(l.Loop);
        Assert.Equal(2.5f, l.Duration);
        Assert.Equal(33, l.EmissionRate);
        Assert.Equal(4, l.Burst);
        Assert.Equal(250, l.MaxParticles);
        Assert.Equal(0.25f, l.LifetimeMin);
        Assert.Equal(0.75f, l.LifetimeMax);
        Assert.Equal(0.5f, l.SpeedMin);
        Assert.Equal(3, l.SpeedMax);
        Assert.Equal(45, l.Direction);
        Assert.Equal(90, l.Spread);
        Assert.Equal(new Vector2(0, -9.8f), l.Gravity);
        Assert.Equal(0.3f, l.StartSize);
        Assert.Equal(0.1f, l.EndSize);
        Assert.Equal("#FF8000", l.StartColor.ToHex());
        Assert.Equal("#FF000000", l.EndColor.ToHex());
        Assert.False(l.WorldSpace);
        Assert.Equal(1234, l.Seed);
        Assert.Equal(3, l.Layer);
        Assert.Equal(-2, l.Order);
        Assert.Equal(0, l.AliveCount);
    }

    [Fact]
    public void Serialization_OutOfRangeMaxParticles_IsReported()
    {
        ComponentRegistry.Default.Register<ParticleEmitter2D>();
        var json = """
        { "formatVersion": 1, "id": "s", "name": "S", "objects": [
          { "id": "fx", "components": [ { "type": "Transform" }, { "type": "ParticleEmitter2D", "maxParticles": 20000, "spread": 400 } ] } ] }
        """;
        var issues = new IssueList();
        new SceneSerializer().Deserialize(json, issues);
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.ValueOutOfRange && i.JsonPath == "objects[0].components[1].maxParticles");
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.ValueOutOfRange && i.JsonPath == "objects[0].components[1].spread");
    }

    // -------------------------------------------------------------------------------------------------- validation

    private static IssueList Validate(Scene scene, AssetDatabase? assets = null, ImageSizeProvider? sizes = null)
    {
        var issues = new IssueList { CurrentFile = "Scenes/Main.scene.json" };
        ParticleEmitter2DValidation.Validate(scene, issues, assets, sizes);
        return issues;
    }

    [Fact]
    public void Validation_DefaultEmitter_HasNoIssues()
    {
        var (scene, _, _) = MakeEmitter(new ParticleEmitter2D());
        Assert.Empty(Validate(scene).Items);
    }

    [Fact]
    public void Validation_InvertedRanges()
    {
        var (scene, _, _) = MakeEmitter(new ParticleEmitter2D { LifetimeMin = 3, LifetimeMax = 1, SpeedMin = 5, SpeedMax = 1 });
        var items = Validate(scene).Items.Where(i => i.Code == TilemapIssueCodes.ParticleRangeInverted).ToList();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.JsonPath == "objects[0].components[1].lifetimeMin");
        Assert.Contains(items, i => i.JsonPath == "objects[0].components[1].speedMin");
        Assert.All(items, i => Assert.Equal(IssueSeverity.Warning, i.Severity));
    }

    [Fact]
    public void Validation_EmitsNothing()
    {
        var (scene, _, _) = MakeEmitter(new ParticleEmitter2D { EmissionRate = 0, Burst = 0 });
        Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.ParticleEmitsNothing);
    }

    [Fact]
    public void Validation_BurstExceedsPool_AndPoolTooSmall()
    {
        var (scene, _, _) = MakeEmitter(new ParticleEmitter2D { Burst = 50, MaxParticles = 20 });
        Assert.Contains("at least 50", Assertions.HasIssue(Validate(scene).Items, TilemapIssueCodes.ParticleBurstExceedsPool).Hint);

        var (scene2, _, _) = MakeEmitter(new ParticleEmitter2D { EmissionRate = 100, LifetimeMax = 2, MaxParticles = 50 });
        var issue = Assertions.HasIssue(Validate(scene2).Items, TilemapIssueCodes.ParticlePoolTooSmall);
        Assert.Equal("objects[0].components[1].maxParticles", issue.JsonPath);
    }

    [Fact]
    public void Validation_TextureFrameChecks()
    {
        using var dir = new TempDir();
        dir.File("Assets/fx.png", "x");
        dir.File("Assets/fx.png.meta", """{ "formatVersion": 1, "id": "fx", "type": "Texture", "slice": { "width": 8, "height": 8 } }""");
        dir.File("Assets/plain.png", "x");
        dir.File("Assets/plain.png.meta", """{ "formatVersion": 1, "id": "plain", "type": "Texture" }""");
        var db = new AssetDatabase(dir.Path);
        db.Refresh(new IssueList(), createMissingMeta: false);
        static bool Size(string path, out int w, out int h) { w = 32; h = 8; return true; } // 4 frames

        var (scene, _, e) = MakeEmitter(new ParticleEmitter2D { Texture = new AssetRef("fx"), Frame = 4 });
        var issue = Assertions.HasIssue(Validate(scene, db, Size).Items, TilemapIssueCodes.ParticleFrameOutOfRange);
        Assert.Equal("objects[0].components[1].frame", issue.JsonPath);
        e.Frame = 3;
        Assert.Empty(Validate(scene, db, Size).Items);
        Assert.Empty(Validate(scene, db).Items); // no size provider: frame bounds not checked

        e.Texture = new AssetRef("plain");
        Assertions.HasIssue(Validate(scene, db, Size).Items, TilemapIssueCodes.ParticleTextureNotSpriteSheet);
        e.Frame = -1;
        Assert.Empty(Validate(scene, db, Size).Items);
    }
}
