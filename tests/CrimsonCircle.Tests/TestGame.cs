using CrimsonCircle;
using Tessera.Rendering2D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.Validation;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CrimsonCircleTests;

/// <summary>Plays the real project (scene, settings, effects, blocks) without a window, through keys and mouse like a player.</summary>
public sealed class TestGame : IDisposable
{
    public const float Dt = 1f / 60;
    private static readonly Lazy<bool> Registered = new(() =>
    {
        foreach (var t in typeof(Hero).Assembly.GetTypes().Where(t => typeof(Component).IsAssignableFrom(t) && !t.IsAbstract)) ComponentRegistry.Default.Register(t);
        foreach (var b in CodeBlocks.FromTypes(typeof(Hero).Assembly.GetTypes(), new IssueList())) BlockLibrary.Default.Register(b);
        return true;
    });

    public static string ProjectPath
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "Tessera.sln"))) return Path.Combine(d.FullName, "examples", "CrimsonCircle");
            throw new DirectoryNotFoundException();
        }
    }

    private readonly bool _ownsSaves;

    public TestGame(string? saves = null)
    {
        _ = Registered.Value;
        _ownsSaves = saves is null;
        Saves = saves ?? Path.Combine(Path.GetTempPath(), "crimson-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(SaveFiles.FolderVariable, Saves);
        var issues = new IssueList();
        // The scripts are part of this test assembly already, so the game must not compile and load them a second time.
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = ProjectPath, PrecompiledScripts = "already-loaded" }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        Project = game!;
        Services = GameLauncher.CreateServices(game.Project, game.Scene, State);
        Runner = new SceneRunner(game.Scene, Services);
        Step(2);
        W = World.Of(game.Scene.Find("run")!.GetComponent<RunDirector>()!);
    }

    public string Saves { get; }
    public PreparedGame Project { get; }
    public Scene Scene => Project.Scene;
    public InputState State { get; } = new();
    public GameServices Services { get; }
    public SceneRunner Runner { get; }
    public World W { get; }
    public RenderQueue2D Queue { get; } = new();

    public void Step(int frames = 1, Action? each = null)
    {
        for (int i = 0; i < frames; i++)
        {
            each?.Invoke();
            Runner.Update(Dt);
            State.NextFrame();
        }
    }

    public void Tap(Key key) { State.SetKey(key, true); Step(); State.SetKey(key, false); Step(); }

    public TestGame Play(int seed = 7, string weapon = "Blood Bolt", Biome? biome = null, bool waves = false)
    {
        W.Run.StartRun(seed, weapon, biome);
        W.Waves.SendEnemies = waves;
        return this;
    }

    public Vector2 PixelOf(Vector2 world)
    {
        var d = world - W.Camera.Center;
        var h = W.Camera.HalfView;
        return new Vector2((d.X / h.X + 1) / 2 * Services.ScreenSize.X, (1 - d.Y / h.Y) / 2 * Services.ScreenSize.Y);
    }

    public void AimAt(Vector2 world) => State.SetMousePosition(PixelOf(world));
    public void Fire(bool held) => State.SetMouseButton(MouseButton.Left, held);

    public void Click(string button)
    {
        Step(20);
        State.SetMousePosition(W.Scene.Objects.Select(o => o.GetComponent<Hud>()).First(h => h is not null)!.PixelOf(button));
        Step();
        Fire(true); Step(); Fire(false); Step();
    }

    /// <summary>A free floor spot with a clear line to the player.</summary>
    public Vector2 Open(float distance)
    {
        for (int i = 0; i < 360; i += 5)
        {
            var d = new Vector2(MathF.Cos(i * MathF.PI / 180), MathF.Sin(i * MathF.PI / 180));
            if (W.Map.Data.IsClear(W.Hero.Position, W.Hero.Position + d * (distance + 1), 0.6f)) return W.Hero.Position + d * distance;
        }
        throw new InvalidOperationException("No open spot.");
    }

    public int Spawn(string kind, Vector2 at)
    {
        int i = W.Swarm.Spawn(W.Swarm.Kind(kind) ?? throw new ArgumentException(kind), at);
        W.Swarm[i].Age = 5;
        return i;
    }

    public void Dispose()
    {
        Runner.Shutdown();
        Environment.SetEnvironmentVariable(SaveFiles.FolderVariable, null);
        if (_ownsSaves && Directory.Exists(Saves)) Directory.Delete(Saves, true);
    }
}
