using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.Saving;
using Tessera.SceneManagement;
using Tessera.Scripting;
using Tessera.UI;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Games;

/// <summary>Plays <c>examples/CrimsonCircleBlocks</c>, the version made only with blocks, without a window: through keys, the mouse and its buttons.</summary>
public sealed class BlocksGame : IDisposable
{
    public const float Dt = 1f / 60;
    private readonly bool _ownsSaves;

    public static string ProjectPath => Path.Combine(Assertions.RepoRoot(), "examples", "CrimsonCircleBlocks");

    public BlocksGame(int seed = 7, string? saves = null)
    {
        _ownsSaves = saves is null;
        Saves = saves ?? Path.Combine(Path.GetTempPath(), "crimson-blocks-" + Guid.NewGuid().ToString("N"));
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = ProjectPath }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        Services = GameLauncher.CreateServices(game!.Project, game.Scene, State);
        Services.Register(new SaveStore(Saves)); // never the player's own saved games
        Scene = game.Scene;
        Runner = new SceneRunner(Scene, Services);
        Set("game", "fixedSeed", BlockValue.Number(seed));
        Step(2);
        StepUntil(() => Text("state") == "title" && Value("mapReady").AsBool(), 200);
    }

    public string Saves { get; }
    public Scene Scene { get; }
    public InputState State { get; } = new();
    public GameServices Services { get; }
    public SceneRunner Runner { get; }

    public VisualScript Script(GameObject o) => o.GetComponent<VisualScript>()!;
    public GameObject Obj(string name) => Scene.Objects.First(o => o.Name == name);
    public IEnumerable<GameObject> Tagged(string tag) => Scene.FindByTag(tag).Where(Scene.IsActiveInHierarchy);
    public static Vector2 At(GameObject o) => new(o.Transform!.Position.X, o.Transform.Position.Y);
    public GameObject Hero => Scene.Find("player")!;
    public Vector2 HeroAt => At(Hero);

    /// <summary>A variable that all objects share.</summary>
    public BlockValue Value(string name) => Script(Scene.Find("game")!).GetVariable(name);
    public double Number(string name) => Value(name).AsNumber();
    public string Text(string name) => Value(name).AsText();
    public void Set(string id, string name, BlockValue value) => Assert.True(Script(Scene.Find(id)!).SetVariable(name, value), $"{id} has no variable '{name}'.");
    public void Set(string name, double value) => Set("game", name, BlockValue.Number(value));
    public double NumberOf(string obj, string name) => Script(Obj(obj)).GetVariable(name).AsNumber();

    public void Step(int frames = 1, Action? each = null)
    {
        for (int i = 0; i < frames; i++)
        {
            each?.Invoke();
            Runner.Update(Dt);
            State.NextFrame();
        }
    }

    public void StepUntil(Func<bool> done, int most, Action? each = null)
    {
        for (int i = 0; i < most && !done(); i++) Step(1, each);
        Assert.True(done(), $"Did not happen within {most} frames. The game is in \"{Text("state")}\".");
    }

    public void Tap(Key key) { State.SetKey(key, true); Step(); State.SetKey(key, false); Step(); }

    private void Point(Vector2 fraction) => State.SetMousePosition(new Vector2(fraction.X, 1 - fraction.Y) * Services.ScreenSize);

    /// <summary>Points the mouse at a place in the world.</summary>
    public void AimAt(Vector2 world)
    {
        var camera = Scene.Find("main-camera")!;
        float half = camera.GetComponent<Camera>()!.OrthographicSize;
        var d = (world - At(camera)) / new Vector2(half * Services.ScreenSize.X / Services.ScreenSize.Y, half);
        Point((d + Vector2.One) / 2);
    }

    public void Fire(bool held) => State.SetMouseButton(MouseButton.Left, held);

    /// <summary>Clicks a button like a player: it must be on the screen, in reach and switched on.</summary>
    public void Click(string button)
    {
        var layout = UiLayout.Compute(Scene, Services.ScreenSize.X / Services.ScreenSize.Y);
        var placed = layout.Find(Obj(button));
        Assert.True(placed is { Visible: true, Enabled: true }, $"\"{button}\" can't be clicked in \"{Text("state")}\".");
        var middle = (placed!.Rect.Min + placed.Rect.Max) / 2;
        Point((middle - layout.Screen.Min) / layout.Screen.Size);
        Step();
        Fire(true); Step(); Fire(false); Step(4); // a message, and the screen that it changes
    }

    public bool Shows(string element) => UiLayout.Compute(Scene, 16f / 9).Find(Obj(element))!.Visible;

    /// <summary>Starts a run. Without waves, only enemies that the test makes are there.</summary>
    public BlocksGame Play(bool waves = false)
    {
        Click("New Button");
        StepUntil(() => Text("state") == "playing", 200);
        if (!waves) Set("waves", "maxCrowd", BlockValue.Number(0));
        if (!waves) foreach (var e in Tagged("Enemy").ToList()) Scene.Remove(e.Id);
        return this;
    }

    public GameObject Spawn(string kind, Vector2 at, double power = 1)
    {
        var o = SpawnCopy(kind, at);
        Script(o).SetVariable("power", BlockValue.Number(power));
        return o;
    }

    public GameObject SpawnCopy(string name, Vector2 at)
    {
        var before = Scene.Objects.ToHashSet();
        Script(Scene.Find("game")!).SpawnCopy(Obj(name), at);
        return Scene.Objects.First(o => !before.Contains(o));
    }

    public void Send(string message, double value = 0) => BlockMessageBus.For(Services).Broadcast(message, BlockValue.Number(value), null);

    /// <summary>Gives the player a weapon or upgrade on a level.</summary>
    public void Give(string name, int level = 1)
    {
        var thing = Obj(name);
        var list = Value(thing.Tag == "Weapon" ? "owned" : "passives").AsList()!;
        if (!list.Items.Any(v => v.AsText() == BlockValue.Object(thing).AsText())) list.Add(BlockValue.Object(thing));
        Script(thing).SetVariable("level", BlockValue.Number(level));
        Send("recalculate");
        Step(3);
    }

    public void Dispose()
    {
        Runner.Shutdown();
        if (_ownsSaves && Directory.Exists(Saves)) Directory.Delete(Saves, true);
    }
}
