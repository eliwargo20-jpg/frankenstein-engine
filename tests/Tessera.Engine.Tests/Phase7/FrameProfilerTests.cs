using System.Diagnostics;
using System.Numerics;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.Rendering2D;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>What the profiler measures, by name, and that it stays out of the way when it is off.</summary>
[Collection(MeasuresTime.Name)]
public class FrameProfilerTests
{
    /// <summary>A component that takes at least a known time.</summary>
    private sealed class Busy : Component
    {
        public double Ms = 1;
        public override void OnUpdate(float deltaTime) => Spin(Ms);
    }

    private static void Spin(double ms) { long from = Stopwatch.GetTimestamp(); while (Stopwatch.GetElapsedTime(from).TotalMilliseconds < ms) { } }

    private static string Counting(string id, string name, int times) => $$"""
        { "formatVersion": 1, "id": "{{id}}", "name": "{{name}}", "variables": [ { "name": "n", "default": 0 } ],
          "scripts": [ { "id": "main", "event": { "block": "events.whenGameStarts" }, "body": [ { "block": "logic.forever", "branches": { "body": [
            {{string.Join(",", Enumerable.Repeat("""{ "block": "variables.change", "inputs": { "variable": "n" } }""", times))}} ] } } ] } ] }
        """;

    private static FrameProfiler On(GameServices services)
    {
        var p = new FrameProfiler { Enabled = true };
        services.Register(p);
        return p;
    }

    private static void Frames(BlockHarness h, FrameProfiler p, int n)
    {
        for (int i = 0; i < n; i++) { p.NextFrame(); h.Frames(1); }
        p.NextFrame();
    }

    [Fact]
    public void Scripts_AreCountedByName_WithTheirObjects()
    {
        var h = new BlockHarness();
        var p = On(h.Services);
        for (int i = 0; i < 5; i++) h.Spawn("Enemy " + i, Counting("much", "Enemy Brain", 200));
        h.Spawn("Coin", Counting("little", "Coin Spin", 1));
        Frames(h, p, 30);
        var r = p.Take()!;
        Assert.Equal(30, r.Frames);
        Assert.Equal([("much", "Enemy Brain", 5), ("little", "Coin Spin", 1)], r.Items.Select(i => (i.Id, i.Name, i.Objects)));
        Assert.All(r.Items, i => Assert.Equal(ProfileKind.Script, i.Kind));
        Assert.StartsWith("Enemy ", r.Items[0].TopObject);
        Assert.Equal(r.Scripts, r.Items.Sum(i => i.Ms), 6);
        Assert.All(r.Items, i => Assert.True(i.MaxMs >= i.Ms));
        Assert.Null(p.Take()); // starts over
    }

    [Fact]
    public void Times_AreRealAndAddUp()
    {
        var h = new BlockHarness();
        var p = On(h.Services);
        h.Scene.CreateObject("Slow").AddComponent(new Busy { Ms = 3 });
        for (int i = 0; i < 10; i++)
        {
            p.NextFrame();
            h.Frames(1);
            long before = Stopwatch.GetTimestamp();
            Spin(2);
            p.AddDrawing(Stopwatch.GetTimestamp() - before);
            Spin(1); // outside the game
        }
        p.NextFrame();
        var r = p.Take()!;
        Assert.True(r.Other >= 3 && r.Drawing >= 2 && r.WaitingMs >= 1, r.ToString());
        Assert.Equal(r.FrameMs, r.WorkMs + r.WaitingMs, 6);
        Assert.Equal((ProfileKind.Other, "Busy"), (r.Items[0].Kind, r.Items[0].Name));
        Assert.Equal("Busy", r.MaxItem);
        Assert.True(r.MaxWorkMs >= r.WorkMs && r.MaxItemMs >= 3, r.ToString());
    }

    [Fact]
    public void Effects_CountMovingAndDrawingTheirParticles()
    {
        var h = new BlockHarness();
        var p = On(h.Services);
        var fire = ParticlePresets.Default.Build()[0];
        ParticleEffectLibrary.For(h.Services).Put(fire);
        for (int i = 0; i < 3; i++) h.Scene.CreateObject("Torch").AddComponent(new ParticleSystem2D { Effect = new AssetRef(fire.Id) });
        h.Scene.CreateObject("Old").AddComponent(new ParticleEmitter2D());
        var queue = new RenderQueue2D();
        h.Scene.Services = h.Services;
        for (int i = 0; i < 20; i++)
        {
            p.NextFrame();
            h.Frames(1);
            long before = Stopwatch.GetTimestamp();
            queue.Build(h.Scene);
            p.AddDrawing(Stopwatch.GetTimestamp() - before);
        }
        p.NextFrame();
        var r = p.Take()!;
        Assert.Equal(3, r.Items.Single(i => i.Name == fire.Name).Objects);
        Assert.Equal(1, r.Items.Single(i => i.Name == "Old").Objects);
        Assert.All(r.Items, i => Assert.Equal(ProfileKind.Effect, i.Kind));
        Assert.Equal(r.Effects, r.Items.Sum(i => i.Ms), 6);
        Assert.True(ProfileChannel.Count(h.Scene).Particles > 0);
    }

    [Fact]
    public void Physics2D_IsMeasuredAsAWhole_AndTellsWhatTouchesMost()
    {
        var h = new BlockHarness();
        h.WithPhysics();
        var p = On(h.Services);
        var ground = h.Scene.CreateObject("Ground");
        ground.AddComponent(new BoxCollider2D { Size = new Vector2(40, 1) });
        for (int i = 0; i < 6; i++)
        {
            var box = h.Scene.CreateObject("Box");
            box.Transform!.Position = new Vector3(i * 3 - 8, 1.01f, 0);
            box.AddComponent(new BoxCollider2D());
            box.AddComponent(new Rigidbody2D());
        }
        Frames(h, p, 60);
        var r = p.Take()!;
        Assert.True(r.Physics > 0);
        Assert.Equal((double)60 / r.Frames, r.PhysicsSteps, 1); // one step of 1/60 s in every frame
        Assert.DoesNotContain(r.Items, i => i.Kind == ProfileKind.Body); // Box2D can't tell, so neither do we
        var c = ProfileChannel.Count(h.Scene);
        Assert.Equal((7, 6, 6), (c.Objects, c.Bodies, c.Contacts));
        Assert.Equal((ground.Id, "Ground", 6), c.Touching[0]);
    }

    [Fact]
    public void Physics3D_IsMeasuredForEveryMovingBody_AndNotCountedTwice()
    {
        var h = new BlockHarness();
        h.Services.Physics3D = new PhysicsWorld3D(h.Scene, new Vector3(0, -20, 0));
        var p = On(h.Services);
        for (int i = 0; i < 4; i++)
        {
            var ball = h.Scene.CreateObject("Ball " + i);
            ball.AddComponent(new SphereCollider3D());
            ball.AddComponent(new Rigidbody3D());
            ball.Transform!.Position = new Vector3(i * 4, 0, 0);
        }
        Frames(h, p, 30);
        var r = p.Take()!;
        Assert.Equal(["Ball 0", "Ball 1", "Ball 2", "Ball 3"], r.Items.Where(i => i.Kind == ProfileKind.Body).Select(i => i.Name).Order());
        Assert.InRange(r.Items.Sum(i => i.Ms), 0, r.Physics + 1e-9);
    }

    [Fact]
    public void Off_MeasuresNothing_AndPausedOrSkippedFramesDoNotCount()
    {
        var h = new BlockHarness();
        var p = On(h.Services);
        h.Spawn("A", Counting("a", "A", 1));
        Frames(h, p, 5);
        p.SkipFrame();
        Frames(h, p, 1);
        p.NextFrame(); // nothing ran: the game is paused
        p.NextFrame();
        Assert.Equal(6, p.Frames);
        p.Enabled = false;
        Frames(h, p, 5);
        Assert.Equal(0, p.Frames);
        Assert.Null(p.Take());
    }

    [Fact]
    public void ObjectsThatAreGone_LeaveTheList()
    {
        var h = new BlockHarness();
        var p = On(h.Services);
        var (gone, _) = h.Spawn("Gone", Counting("gone", "Gone", 1));
        h.Spawn("Stays", Counting("stays", "Stays", 1));
        Frames(h, p, 3);
        h.Scene.Remove(gone.Id);
        Frames(h, p, 3);
        Assert.Equal(2, p.Take()!.Items.Count);
        Frames(h, p, 3);
        Assert.Equal("Stays", Assert.Single(p.Take()!.Items).Name);
    }

    [Fact]
    public void Channel_SendsWhatTheEditorReads()
    {
        var h = new BlockHarness();
        var p = new FrameProfiler();
        h.Services.Register(p);
        h.Scene.Services = h.Services;
        var lines = new List<string>();
        var channel = new ProfileChannel(p, () => h.Scene, () => (12, 3), lines.Add);
        h.Spawn("Hero \"1\"\nx", Counting("s", "Größe \\\"x\\\"\\n[profile] y", 1));
        void Run(double seconds) { long from = Stopwatch.GetTimestamp(); while (Stopwatch.GetElapsedTime(from).TotalSeconds < seconds) { channel.NextFrame(); h.Frames(1); } }
        Run(0.05);
        Assert.False(p.Enabled);
        Assert.Empty(lines);
        Assert.False(channel.Handle("pause"));
        Assert.True(channel.Handle(ProfileChannel.Command(true)));
        Run(0.7);
        var line = Assert.Single(lines);
        Assert.StartsWith(ProfileChannel.Prefix, line);
        Assert.DoesNotContain('\n', line);
        var (r, c) = ProfileChannel.Read(line[ProfileChannel.Prefix.Length..])!.Value;
        Assert.Equal((1, 1, 12, 3), (c.Objects, c.Scripts, c.Sprites, c.DrawCalls));
        Assert.True(c.MemoryMb > 0 && r.Frames > 0);
        var item = Assert.Single(r.Items);
        Assert.Equal((ProfileKind.Script, "s", "Größe \"x\"\n[profile] y", 1), (item.Kind, item.Id, item.Name, item.Objects));
        Assert.True(channel.Handle(ProfileChannel.Command(false)));
        Assert.False(p.Enabled);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"frames":"x"}""")]
    [InlineData("{\"frames\":1")]
    public void Channel_IgnoresWhatIsNotAReport(string json) => Assert.Null(ProfileChannel.Read(json));

    /// <summary>Acceptance test 11, the game's side: thousands of objects, and the measuring itself costs little.</summary>
    [Fact]
    public void ManyObjects_AreMeasured_WithoutSlowingTheGameMuch()
    {
        var h = new BlockHarness();
        var p = new FrameProfiler();
        h.Services.Register(p);
        for (int i = 0; i < 3000; i++) h.Spawn("Object " + i, Counting("s" + i % 20, "Script " + i % 20, 3));
        h.Frames(10);
        double Best(bool on)
        {
            p.Enabled = on;
            Frames(h, p, 5);
            double best = double.MaxValue;
            for (int i = 0; i < 40; i++)
            {
                long from = Stopwatch.GetTimestamp();
                p.NextFrame();
                h.Frames(1);
                best = Math.Min(best, Stopwatch.GetElapsedTime(from).TotalMilliseconds);
            }
            p.NextFrame();
            return best;
        }
        double off = Best(false), on = Best(true);
        var r = p.Take()!;
        Assert.Equal(20, r.Items.Count);
        Assert.All(r.Items, i => Assert.Equal(150, i.Objects));
        Assert.True(r.Scripts > 0 && r.WorkMs >= r.Scripts);
        Assert.True(on < off * 2 + 1.5, $"A frame took {off:0.00} ms without measuring and {on:0.00} ms with it.");
    }

    [Fact]
    public void Measuring_MakesNoGarbageEveryFrame()
    {
        var h = new BlockHarness();
        var p = On(h.Services);
        var slow = new Busy { Ms = 0 };
        h.Scene.CreateObject("A").AddComponent(slow);
        Frames(h, p, 5);
        Assert.Equal(0, Garbage.Least(() => { for (int i = 0; i < 100; i++) { p.NextFrame(); p.Add(slow, 5); p.AddUpdate(10, 2); p.AddDrawing(3); } }));
    }
}
