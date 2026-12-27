using System.Numerics;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>The first-person template, played with the mouse and the keys only.</summary>
[Collection("CSharpScripts")]
public sealed class GhostHouseTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly InputState _keys = new();
    private readonly List<string> _problems = [];
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly GameSession _run;
    private int _perSecond = 60;

    public GhostHouseTests()
    {
        Log.Logged += Hear;
        var project = ProjectCreator.Create(_tmp.Path, "Game", "first-person");
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues);
        Assert.True(game is not null && issues.Items.Count == 0, string.Join("\n", issues.Items));
        _run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, _keys));
    }

    public void Dispose() { Log.Logged -= Hear; _run.Runner.Shutdown(); _run.Dispose(); _tmp.Dispose(); }
    private void Hear(LogEntry e) { if (e.Level is LogLevel.Error or LogLevel.Warning && Environment.CurrentManagedThreadId == _thread) _problems.Add(e.Message); }

    private GameObject? Find(string name) => _run.Scene.FindByName(name);
    private Vector3 At(string name) => _run.Scene.GetWorldMatrix(Find(name)!).Translation;
    private string Text(string name) => Find(name)!.GetComponent<TextRenderer>()!.DisplayText;
    private float Look => Find("Main Camera")!.Transform!.Rotation.Y;

    private void Seconds(double seconds, Func<bool>? until = null)
    {
        for (int i = 0; i < seconds * _perSecond && until?.Invoke() != true; i++) { _run.Update(1f / _perSecond); _keys.NextFrame(); }
    }

    /// <summary>Turns the view there with the mouse and holds W, like a player does.</summary>
    private void Walk(float x, float z, float near = 0.3f, double most = 12)
    {
        bool There() => Vector2.Distance(new(x, z), new(At("Player").X, At("Player").Z)) < near;
        for (int i = 0; i < most * _perSecond && !There(); i++)
        {
            var at = At("Player");
            float wanted = MathF.Atan2(-(x - at.X), -(z - at.Z)) * 180 / MathF.PI, off = MathF.IEEERemainder(wanted - Look, 360);
            _keys.AddMouseMove(new(Math.Clamp(-off / 0.12f, -60, 60), 0));
            _keys.SetKey(Key.W, MathF.Abs(off) < 20);
            Seconds(1.0 / _perSecond);
        }
        _keys.SetKey(Key.W, false);
        Assert.True(There(), $"Wanted to walk to ({x}, {z}) but the player is at {At("Player")} looking {Look}, {Text("Crystal Counter")}, {Text("Message")}");
    }

    [Theory, InlineData(30), InlineData(60), InlineData(144)]
    public void EveryCrystal_ThroughTheHouseAndOverTheHills(int picturesPerSecond)
    {
        _perSecond = picturesPerSecond;
        _run.Update(1f / 60);
        // The ghost is tested below. Here it would make the way a matter of luck.
        _run.Scene.Remove(Find("Ghost")!.Id);
        Seconds(0.5);
        Assert.True(_keys.IsMouseLocked);
        Assert.Equal("", Text("Mouse Hint"));
        Walk(0, 2);
        Walk(0, -2.5f);
        Walk(-3.5f, -4);
        Walk(-3.5f, -6.5f);
        Walk(-4.5f, -8.2f);
        Seconds(0.3);
        Assert.Equal("Crystals: 1 / 4", Text("Crystal Counter"));
        Walk(-3.5f, -6.5f);
        Walk(-3.5f, -4);
        Walk(3.5f, -4);
        Walk(3.5f, -6.5f);
        Walk(4.5f, -8.2f);
        Seconds(0.3);
        Assert.Equal("Crystals: 2 / 4", Text("Crystal Counter"));
        Walk(3.5f, -6.5f);
        Walk(3.5f, -4);
        Walk(0, -2.5f);
        Walk(0, 3);
        Walk(-13.5f, 4);
        Seconds(0.3);
        Assert.Equal("Crystals: 3 / 4", Text("Crystal Counter"));
        Assert.InRange(At("Player").Y, 2.1f, 2.3f);
        // One doesn't slide down the hill.
        var places = new List<Vector3> { At("Player") };
        for (int i = 0; i < 4; i++) { Seconds(1); places.Add(At("Player")); }
        Assert.True(Vector3.Distance(places[0], places[^1]) < 0.02f, string.Join(' ', places));
        Walk(0, 3);
        Walk(9, 2);
        Walk(14, -12);
        Seconds(0.3);
        Assert.Equal("Crystals: 4 / 4", Text("Crystal Counter"));
        Assert.Equal("You found every crystal! Press R to play again.", Text("Message"));
        _keys.SetKey(Key.R, true);
        Seconds(0.1);
        _keys.SetKey(Key.R, false);
        Seconds(0.3);
        Assert.Equal("Crystals: 0 / 4", Text("Crystal Counter"));
        Assert.True(_keys.IsMouseLocked);
        Assert.Empty(_problems);
    }

    [Fact]
    public void TheGhost_ComesThroughTheDoors_CatchesThePlayer_FadesOut_AndGoesHome()
    {
        Seconds(0.5);
        var (start, home) = (At("Player"), At("Ghost"));
        var throughDoor = false;
        bool Caught() => Text("Message") != "";
        Seconds(20, () =>
        {
            var g = At("Ghost");
            Assert.False(g.Z is > -5 and < -0.3f && MathF.Abs(g.X) > 5.7f, $"in the wall at {g}");
            throughDoor |= MathF.Abs(g.Z + 0.15f) < 0.1f && MathF.Abs(g.X) < 0.8f;
            return Caught();
        });
        Assert.True(Caught() && throughDoor, $"ghost at {At("Ghost")}, door {throughDoor}");
        Assert.Equal("The ghost found you!", Text("Message"));
        Seconds(0.75);
        Assert.InRange(Find("Ghost")!.GetComponent<MeshRenderer>()!.Color.A, 0, 0.05f);
        Seconds(0.9);
        Assert.True(Vector3.Distance(At("Ghost"), home) < 1, $"{At("Ghost")}");
        Assert.InRange(Find("Ghost")!.GetComponent<MeshRenderer>()!.Color.A, 0.35f, 0.401f);
        Assert.True(Vector3.Distance(At("Player"), start) < 0.3f, $"{At("Player")}");
        Assert.Empty(_problems);
    }

    [Fact]
    public void WindowsAreSolid_AndEscapeSaysHowToGoOn()
    {
        _run.Update(1f / 60);
        _run.Scene.Remove(Find("Ghost")!.Id);
        Seconds(0.3);
        Walk(3.5f, 5);
        Walk(3.5f, 2);
        _keys.SetKey(Key.W, true);
        _keys.SetKey(Key.Space, true);
        Seconds(3);
        Assert.InRange(At("Player").Z, 0.1f, 2.2f);
        Assert.InRange(At("Player").X, 2.5f, 4.5f);
        _keys.SetKey(Key.W, false);
        _keys.SetKey(Key.Space, false);
        _keys.SetKey(Key.Escape, true);
        Seconds(0.1);
        _keys.SetKey(Key.Escape, false);
        Assert.Equal("Click to look around with the mouse", Text("Mouse Hint"));
        Assert.Empty(_problems);
    }
}
