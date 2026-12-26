using System.Numerics;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>The 3D Marble Run template, played from the start to the goal with the keys only, on slow and fast screens.</summary>
[Collection("CSharpScripts")]
public sealed class MarbleRunTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly InputState _keys = new();
    private readonly List<string> _problems = [];
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly GameSession _run;
    private int _perSecond = 60;

    public MarbleRunTests()
    {
        Log.Logged += Hear;
        var project = ProjectCreator.Create(_tmp.Path, "Game", "marble");
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        _run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, _keys));
    }

    public void Dispose() { Log.Logged -= Hear; _run.Runner.Shutdown(); _run.Dispose(); _tmp.Dispose(); }
    private void Hear(LogEntry e) { if (e.Level is LogLevel.Error or LogLevel.Warning && Environment.CurrentManagedThreadId == _thread) _problems.Add(e.Message); }

    private GameObject? Find(string name) => _run.Scene.FindByName(name);
    private GameObject Ball => Find("Marble")!;
    private Vector3 At(string name) => _run.Scene.GetWorldMatrix(Find(name)!).Translation;
    private Vector3 Speed => Ball.GetComponent<Rigidbody3D>()!.Velocity;
    private string Text(string name) => Find(name)!.GetComponent<TextRenderer>()!.DisplayText;
    private int Stars => (int)Find("Star Counter")!.GetComponent<TextRenderer>()!.DisplayText.Split(':', '/')[1].Trim()[0] - '0';

    private void Seconds(double seconds, Func<bool>? until = null)
    {
        for (int i = 0; i < seconds * _perSecond && until?.Invoke() != true; i++) { _run.Update(1f / _perSecond); _keys.NextFrame(); }
    }

    private void Steer(float x, float z)
    {
        _keys.SetKey(Key.D, x > 0.4f);
        _keys.SetKey(Key.A, x < -0.4f);
        _keys.SetKey(Key.S, z > 0.4f);
        _keys.SetKey(Key.W, z < -0.4f);
    }

    /// <summary>Holds the keys until the marble is there, and brakes with the opposite keys, like a person who looks at the screen.</summary>
    private void Roll(float x, float z, float near = 0.6f, float fastest = 5, double most = 15, bool stop = false)
    {
        bool There() { var a = At("Marble"); return Vector2.Distance(new(x, z), new(a.X, a.Z)) < near && (!stop || Speed.Length() < 0.8f); }
        for (int i = 0; i < most * _perSecond && !There(); i++)
        {
            var way = new Vector2(x - At("Marble").X, z - At("Marble").Z) * 2;
            if (way.Length() > fastest) way *= fastest / way.Length();
            Steer(way.X - Speed.X, way.Y - Speed.Z);
            Seconds(1.0 / _perSecond);
        }
        Steer(0, 0);
        Assert.True(There(), $"Wanted to roll to ({x}, {z}) but the marble is at {At("Marble")} with {Stars} stars, at {_run.Runner.GameTime:0.0} s.");
    }

    [Theory, InlineData(30), InlineData(60), InlineData(144)]
    public void TheGoal_IsReachedWithEveryStar_UsingOnlyTheKeys(int picturesPerSecond)
    {
        _perSecond = picturesPerSecond;
        Seconds(0.5);
        Roll(1.8f, -3);
        Roll(-1.8f, -12);
        Assert.Equal(2, Stars);

        // Past each gate on the side where it isn't.
        Roll(2.6f, -21.5f, stop: true);
        Seconds(6, () => At("Gate 1").X < -0.6f && Speed.Length() >= 0 && Find("Gate 1")!.GetComponent<Rigidbody3D>()!.Velocity.X < 0);
        Roll(2.8f, -26);
        Roll(-2.6f, -27.5f);
        Assert.Equal(3, Stars);
        Roll(-2.8f, -28.7f, stop: true);
        Seconds(6, () => At("Gate 2").X > 0.6f && Find("Gate 2")!.GetComponent<Rigidbody3D>()!.Velocity.X > 0);
        Roll(-2.8f, -33);

        // Around the turnstile and onto the purple pad.
        Roll(4.9f, -37.2f);
        Roll(5, -42);
        Assert.Equal(4, Stars);
        Roll(3, -47.6f, near: 1.2f);
        Seconds(3, () => At("Marble") is { Z: < -55, Y: < -0.3f });
        Assert.True(At("Marble").Y > -1, $"The marble did not get over the gap: {At("Marble")}");

        // Through the wall of crates, over the ice and down.
        Roll(0, -66, fastest: 8);
        Assert.Equal(5, Stars);
        var crates = Enumerable.Range(1, 10).Select(i => Find($"Crate {i}")!.Transform!).ToList();
        Assert.True(crates.Count(c => MathF.Abs(c.Position.Z + 63) > 1) >= 2, "The marble should break the pyramid:\n" + string.Join("\n", crates.Select(c => $"{c.Position} {c.Rotation}")));
        Roll(0, -69.5f, near: 0.3f, fastest: 2, stop: true);
        Roll(0, -86, fastest: 3);
        Assert.Equal(6, Stars);
        Assert.Equal("", Text("Message"));
        Roll(0, -107, near: 1.5f);
        Seconds(0.3);
        Assert.Equal("You made it! Press R to play again.", Text("Message"));
        var end = Text("Star Counter");
        Assert.StartsWith("Stars: 6 / 6", end);
        Seconds(1);
        Assert.Equal("#FFC93C", Find("Goal")!.GetComponent<Rendering3D.MeshRenderer>()!.Color.ToHex());
        Assert.Equal(end, Text("Star Counter")); // the clock stopped

        _keys.SetKey(Key.R, true);
        Seconds(0.1);
        _keys.SetKey(Key.R, false);
        Seconds(0.3);
        Assert.Equal(("", 0), (Text("Message"), Stars));
        Assert.True(At("Marble").Z > 1);
        Assert.Empty(_problems);
    }

    [Fact]
    public void AFall_GoesBackToTheLastPlate_AndTheMarbleTurnsWhileItRolls()
    {
        Seconds(0.5);
        Roll(0, -5);
        Assert.True(Ball.Transform!.Rotation.Length() > 10, $"{Ball.Transform.Rotation}");
        Roll(0, -20.5f, fastest: 4);
        Seconds(0.1);
        Ball.Transform.Position = new Vector3(20, -3, -20); // beside the track
        Seconds(4, () => At("Marble").X < 1);
        var at = At("Marble");
        Assert.True(Vector3.Distance(at, new Vector3(0, -2.2f, -20)) < 0.4f, $"{at}");
        Assert.True(Speed.Length() < 1);
        Assert.Empty(_problems);
    }

    [Fact]
    public void Space_JumpsFromTheGround_ButNotInTheAir()
    {
        Seconds(0.5);
        _keys.SetKey(Key.Space, true);
        Seconds(0.05);
        _keys.SetKey(Key.Space, false);
        Seconds(0.2);
        float up = Speed.Y;
        Assert.True(up > 1);
        _keys.SetKey(Key.Space, true);
        Seconds(0.05);
        Assert.True(Speed.Y < up);
    }
}
