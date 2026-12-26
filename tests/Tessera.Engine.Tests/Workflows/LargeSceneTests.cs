using System.Diagnostics;
using System.Numerics;
using Tessera.Benchmarks;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;
using Xunit.Abstractions;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>
/// Large scenes stay fast. The limits are far above what a normal computer needs (TESTING.md, "Performance") and far below what these
/// scenes cost before, so they only fail when something becomes many times slower again.
/// </summary>
[Collection(MeasuresTime.Name)]
public sealed class LargeSceneTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fe-large-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static string Example()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(d!.FullName, "examples"))) d = d.Parent;
        return Path.Combine(d.FullName, "examples", "PlatformerDemo");
    }

    [Theory]
    [InlineData(SceneDimension.TwoD, 1000, 100, 25)] // before: 248 KB
    [InlineData(SceneDimension.ThreeD, 1000, 200, 30)] // before: 4,241 KB
    [InlineData(SceneDimension.ThreeD, 5000, 900, 60)] // before: 96,185 KB and 63 ms in a release build
    public void AMixedScene_IsPlayed_WithLittleGarbageAndTime(SceneDimension dimension, int objects, int mostKilobytes, double mostMs)
    {
        var project = LargeScenes.Make(_dir, dimension, objects, LargeScenes.Mixed, Example());
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues)!;
        Assert.False(issues.HasErrors, string.Join("\n", issues.Items));
        var keys = new InputState();
        using var run = new GameSession(game, GameLauncher.CreateServices(game.Project, game.Scene, keys));
        var flat = new RenderQueue2D();
        var deep = new RenderQueue3D();
        void Frame()
        {
            run.Update(1f / 60);
            keys.NextFrame();
            if (dimension == SceneDimension.TwoD) flat.Build(run.Scene);
            else deep.Build(run.Scene, game.Project.Assets, MeshLibrary.For(run.Services), MaterialLibrary.For(run.Services));
        }
        var falling = run.Scene.Objects.First(o => o.Name == "Object 9");
        var scripted = run.Scene.Objects.First(o => o.Name == "Object 6");
        var (height, place) = (falling.Transform!.Position.Y, scripted.Transform!.Position.X);
        for (int i = 0; i < 30; i++) Frame();
        // It is a real game: things fall, scripts move things, and everything is drawn.
        Assert.True(falling.Transform.Position.Y < height - 0.1f);
        Assert.True(MathF.Abs(scripted.Transform.Position.X - place) > 0.1f);
        Assert.InRange(dimension == SceneDimension.TwoD ? flat.Sprites.Count : deep.Draws.Count, objects, objects + 5);

        var times = new List<double>();
        long garbage = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++)
        {
            var clock = Stopwatch.StartNew();
            Frame();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        garbage = (GC.GetAllocatedBytesForCurrentThread() - garbage) / 40 / 1024;
        times.Sort();
        output.WriteLine($"{dimension} {objects}: {times[20]:F1} ms (middle), {garbage} KB");
        Assert.InRange(garbage, 0, mostKilobytes);
        Assert.InRange(times[20], 0, mostMs);
    }

    [Fact]
    public void ALargeScene_KeepsEverything_WhenSavedAndLoaded()
    {
        var project = LargeScenes.Make(_dir, SceneDimension.TwoD, 5000, LargeScenes.Mixed, Example());
        var issues = new IssueList();
        var clock = Stopwatch.StartNew();
        var scene = project.LoadScene("large", issues)!;
        output.WriteLine($"load {clock.ElapsedMilliseconds} ms");
        Assert.False(issues.HasErrors);
        Assert.Equal(5001, scene.Objects.Count);
        var text = new SceneSerializer().Serialize(scene);
        Assert.Equal(text, new SceneSerializer().Serialize(new SceneSerializer().Deserialize(text, issues)!));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 15);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ManyCopies_ComeAndGo_AndNothingStaysBehind(bool turning)
    {
        var scene = new Scene();
        using var world = new Tessera.Physics2D.PhysicsWorld2D(scene, new(0, -9.81f));
        using var rigid = new RigidWorld3D(scene, new(0, -9.81f, 0));
        var services = new GameServices { Physics2D = world, Physics3D = turning ? rigid : new PhysicsWorld3D(scene, new(0, -9.81f, 0)) };
        var run = new SceneRunner(scene, services);
        var kept = new List<WeakReference>();
        for (int round = 0; round < 60; round++) Round(scene, run, kept);
        for (int i = 0; i < 3; i++) run.Update(1f / 60);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Empty(scene.Objects);
        Assert.Equal(6000, kept.Count);
        // The 2D world's buffers are used again and may still know the last round (100), however many rounds there were.
        Assert.InRange(kept.Count(k => k.IsAlive), 0, 100);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Round(Scene scene, SceneRunner run, List<WeakReference> kept)
    {
        var made = new List<GameObject>();
        for (int i = 0; i < 100; i++)
        {
            var o = new GameObject($"Copy {i}");
            o.AddComponent(new Transform { Position = new(i * 2, 0, 0) });
            if (i % 2 == 0) { o.AddComponent(new BoxCollider3D()); o.AddComponent(new Rigidbody3D()); }
            else { o.AddComponent(new Tessera.Physics2D.BoxCollider2D()); o.AddComponent(new Tessera.Physics2D.Rigidbody2D()); }
            scene.Add(o);
            made.Add(o);
            kept.Add(new WeakReference(o));
        }
        run.Update(1f / 60);
        run.Update(1f / 60);
        foreach (var o in made) scene.Remove(o.Id);
    }

    [Fact]
    public void TheGrid_FindsEveryShapeThatACheckOfAllShapesFinds_InTheSameOrder()
    {
        var random = new Random(3);
        float F(float from, float to) => from + (float)random.NextDouble() * (to - from);
        for (int round = 0; round < 30; round++)
        {
            int count = random.Next(1, 200);
            var boxes = new (Vector3 Min, Vector3 Max)[count];
            (Vector3, Vector3) Box()
            {
                var at = random.Next(20) == 0 ? new Vector3(F(-1e8f, 1e8f), 0, 0) : new Vector3(F(-10, 10), F(-10, 10), F(-10, 10));
                var half = random.Next(15) == 0 ? new Vector3(60, 0.5f, 60) : new Vector3(F(0.05f, 1.5f), F(0.05f, 1.5f), F(0.05f, 1.5f));
                return (at - half, at + half);
            }
            var grid = new ShapeGrid3D();
            grid.Clear(count, F(0.1f, 3));
            for (int i = 0; i < count; i++) { boxes[i] = Box(); grid.Add(i, boxes[i].Min, boxes[i].Max); }
            var found = new List<int>();
            for (int step = 0; step < 200; step++)
            {
                int moved = random.Next(count);
                boxes[moved] = Box();
                grid.Move(moved, boxes[moved].Min, boxes[moved].Max);
                var (min, max) = Box();
                int after = random.Next(-1, count);
                grid.Find(min, max, after, found);
                Assert.Equal(found.Order().Distinct(), found);
                Assert.True(found.TrueForAll(i => i > after));
                for (int i = after + 1; i < count; i++)
                    if (min.X < boxes[i].Max.X && max.X > boxes[i].Min.X && min.Y < boxes[i].Max.Y && max.Y > boxes[i].Min.Y && min.Z < boxes[i].Max.Z && max.Z > boxes[i].Min.Z)
                        Assert.Contains(i, found);
            }
        }
    }

    [Fact]
    public void OnlyWhatIsCertainlyOutsideThePicture_IsNotDrawn()
    {
        var random = new Random(5);
        float F(float from, float to) => from + (float)random.NextDouble() * (to - from);
        int hidden = 0;
        for (int round = 0; round < 3000; round++)
        {
            var view = Matrix4x4.CreateLookAt(new(F(-5, 5), F(-5, 5), F(-5, 5)), new(F(-5, 5), F(-5, 5), F(-50, 50)), Vector3.UnitY);
            var projection = round % 2 == 0 ? Matrix4x4.CreatePerspectiveFieldOfView(F(0.3f, 2), F(0.5f, 2), 0.1f, 60) : Matrix4x4.CreateOrthographic(F(2, 20), F(2, 20), 0.1f, 60);
            var all = view * projection;
            var at = new Vector3(F(-40, 40), F(-40, 40), F(-40, 40));
            var half = new Vector3(F(0.1f, 9), F(0.1f, 9), F(0.1f, 9));
            var box = new BoundingBox(at - half, at + half);
            if (box.CanBeSeen(all)) continue;
            hidden++;
            for (int i = 0; i < 200; i++) // no point in a hidden box may be in the picture
            {
                var p = Vector4.Transform(new Vector3(F(box.Min.X, box.Max.X), F(box.Min.Y, box.Max.Y), F(box.Min.Z, box.Max.Z)), all);
                Assert.False(p.W > 0 && MathF.Abs(p.X) < p.W && MathF.Abs(p.Y) < p.W && MathF.Abs(p.Z) < p.W);
            }
        }
        Assert.InRange(hidden, 500, 2900);
    }

    private sealed class Counts : Component
    {
        public int Starts, Updates, Fixed, Late;
        public override void OnStart() => Starts++;
        public override void OnUpdate(float deltaTime) => Updates++;
        public override void OnFixedUpdate(float fixedDeltaTime) => Fixed++;
        public override void OnLateUpdate(float deltaTime) => Late++;
    }

    [Fact]
    public void WhatIsAddedSwitchedMovedOrRemoved_IsNoticedInTheNextFrame()
    {
        var scene = new Scene();
        var run = new SceneRunner(scene, new GameServices());
        var parent = scene.CreateObject("Parent");
        var o = scene.CreateObject("Child");
        var c = o.AddComponent(new Counts());
        (int, int) Frame()
        {
            var before = (c.Updates, c.Late);
            run.Update(1f / 60);
            return (c.Updates - before.Updates, c.Late - before.Late);
        }
        Assert.Equal((1, 1), Frame());
        o.Active = false;
        Assert.Equal((0, 0), Frame());
        o.Active = true;
        Assert.Equal((1, 1), Frame());
        parent.Active = false;
        Assert.Equal((1, 1), Frame());
        scene.SetParent(o.Id, parent.Id);
        Assert.Equal((0, 0), Frame());
        parent.Active = true;
        Assert.Equal((1, 1), Frame());
        var second = o.AddComponent(new Tessera.Gameplay.MovingPlatform2D { Travel = new(5, 0), Speed = 1, PauseTime = 0 });
        Frame();
        Frame();
        Assert.True(o.Transform!.Position.X > 0);
        o.RemoveComponent(second);
        var x = o.Transform.Position.X;
        Frame();
        Assert.Equal(x, o.Transform.Position.X);
        scene.Remove(parent.Id);
        Assert.Equal((0, 0), Frame());
        Assert.Equal(1, c.Starts);
        Assert.True(c.Fixed > 0);
    }
}
