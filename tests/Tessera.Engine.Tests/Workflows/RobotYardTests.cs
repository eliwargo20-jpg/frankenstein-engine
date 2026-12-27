using System.Numerics;
using Tessera.Animation;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>The 3D Robot Yard template, played from the start to the cheer with the keys only, on slow and fast screens.</summary>
[Collection("CSharpScripts")]
public sealed class RobotYardTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly InputState _keys = new();
    private readonly List<string> _problems = [];
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly GameSession _run;
    private int _perSecond = 60;

    public RobotYardTests()
    {
        Log.Logged += Hear;
        var project = ProjectCreator.Create(_tmp.Path, "Game", "character");
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues);
        Assert.True(game is not null && issues.Items.Count == 0, string.Join("\n", issues.Items));
        _run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, _keys));
    }

    public void Dispose() { Log.Logged -= Hear; _run.Runner.Shutdown(); _run.Dispose(); _tmp.Dispose(); }
    private void Hear(LogEntry e) { if (e.Level is LogLevel.Error or LogLevel.Warning && Environment.CurrentManagedThreadId == _thread) _problems.Add(e.Message); }

    private GameObject Find(string name) => _run.Scene.FindByName(name)!;
    private Vector3 At(string name) => _run.Scene.GetWorldMatrix(Find(name)).Translation;
    private ModelAnimator Robot => Find("Robot").GetComponent<ModelAnimator>()!;
    private string Text(string name) => Find(name).GetComponent<TextRenderer>()!.DisplayText;

    private void Seconds(double seconds, Func<bool>? until = null)
    {
        for (int i = 0; i < seconds * _perSecond && until?.Invoke() != true; i++) { _run.Update(1f / _perSecond); _keys.NextFrame(); }
    }

    /// <summary>Walks there with the keys. Close to the goal the keys are let go, like a person does.</summary>
    private void Walk(float x, float z, float near = 0.35f, double most = 10, bool jump = false, Func<bool>? until = null)
    {
        bool There() => until?.Invoke() ?? Vector2.Distance(new(x, z), new(At("Robot").X, At("Robot").Z)) < near;
        for (int i = 0; i < most * _perSecond && !There(); i++)
        {
            var way = new Vector2(x - At("Robot").X, z - At("Robot").Z);
            way /= MathF.Max(MathF.Abs(way.X), MathF.Abs(way.Y));
            _keys.SetKey(Key.D, way.X > 0.5f); _keys.SetKey(Key.A, way.X < -0.5f); _keys.SetKey(Key.S, way.Y > 0.5f); _keys.SetKey(Key.W, way.Y < -0.5f);
            if (jump) _keys.SetKey(Key.Space, i % _perSecond < _perSecond / 4);
            Seconds(1.0 / _perSecond);
        }
        foreach (var k in new[] { Key.W, Key.A, Key.S, Key.D, Key.Space }) _keys.SetKey(k, false);
        Assert.True(There(), $"Wanted to walk to ({x}, {z}) but the robot is at {At("Robot")}, the guard at {At("Guard")}, {Text("Cell Counter")}, playing {Robot.CurrentClipId}.");
    }

    [Theory, InlineData(30), InlineData(60), InlineData(144)]
    public void EveryCell_AndTheCheer_UsingOnlyTheKeys(int picturesPerSecond)
    {
        _perSecond = picturesPerSecond;
        Seconds(0.5);
        Assert.Equal("Idle", Robot.CurrentClipId);
        Walk(5, 6.5f);
        Seconds(0.2);
        Assert.Equal("Power cells: 1 / 5", Text("Cell Counter"));
        Walk(7, 4.4f);
        Walk(7, 2, jump: true);
        Seconds(1);
        Assert.Equal("Power cells: 2 / 5", Text("Cell Counter"));
        Assert.InRange(At("Robot").Y, 1.1f, 1.4f); // it stands on the box with its feet
        Walk(9.2f, 0);
        Walk(9, -5);
        Walk(8, -8);
        Seconds(0.2);
        Assert.Equal("Power cells: 3 / 5", Text("Cell Counter"));
        Walk(3.4f, -9);
        Seconds(0.3);
        Assert.Equal("Bring all 5 power cells first.", Text("Message"));
        Walk(-5, -9);
        Walk(-9.2f, -8);
        Walk(-9.2f, 1.5f);
        Walk(-7, 1.5f);
        Walk(-7, -0.8f, jump: true);
        Seconds(0.8);
        Walk(-7, -4.5f, jump: true);
        Seconds(0.8);
        Assert.Equal("Power cells: 5 / 5", Text("Cell Counter"));
        Walk(-9.2f, -5);
        Walk(-9, -9);
        Walk(2.6f, -9.2f, until: () => Robot.CurrentClipId == "Cheer");
        Seconds(0.3);
        Assert.Equal("Cheer", Robot.CurrentClipId);
        Assert.Equal("", Text("Message"));
        Seconds(1.6);
        Assert.Equal("All power is back! Press R to play again.", Text("Message"));
        Assert.Equal("Idle", Robot.CurrentClipId);

        _keys.SetKey(Key.R, true);
        Seconds(0.1);
        _keys.SetKey(Key.R, false);
        Seconds(0.3);
        Assert.Equal("Power cells: 0 / 5", Text("Cell Counter"));
        Assert.Empty(_problems);
    }

    [Fact]
    public void ItWavesWhileItWalks_TheGuardWavesBack_AndTheLampStaysInTheHand()
    {
        Seconds(0.5);
        _keys.SetKey(Key.W, true);
        Seconds(0.3);
        _keys.SetKey(Key.E, true);
        Seconds(0.1);
        _keys.SetKey(Key.E, false);
        Assert.True(Robot.IsPlayingOn("Left Arm"));
        Assert.Equal("Walk", Robot.CurrentClipId);
        float high = 0, near = 9, far = 0;
        for (int i = 0; i < 60; i++)
        {
            Seconds(1.0 / 60);
            high = MathF.Max(high, Robot.PoseFor(Robot.Mesh!)!.Corners().Points.Max(p => MathF.Abs(p.X) > 0.3f ? p.Y : 0)); // the hand; the head is in the middle
            float apart = Vector3.Distance(At("Lamp"), At("Robot"));
            (near, far) = (MathF.Min(near, apart), MathF.Max(far, apart));
        }
        Assert.InRange(high, 1.4f, 2.2f);
        Assert.True(near > 0.4f && far < 1.1f && far - near > 0.02f, $"{near} {far}");
        Assert.True(Find("Guard").GetComponent<ModelAnimator>()!.IsPlayingOn("Left Arm"));
        _keys.SetKey(Key.W, false);
        Seconds(2);
        Assert.False(Robot.IsPlayingOn(""));
        Assert.Empty(_problems);
    }

    [Fact]
    public void TheAnimation_FitsWhatTheRobotDoes()
    {
        Seconds(0.5);
        _keys.SetKey(Key.W, true);
        Seconds(0.3);
        Assert.Equal("Walk", Robot.CurrentClipId);
        _keys.SetKey(Key.Space, true);
        Seconds(0.2);
        Assert.Equal("Jump", Robot.CurrentClipId);
        _keys.SetKey(Key.Space, false);
        _keys.SetKey(Key.W, false);
        Seconds(1.5);
        Assert.Equal("Idle", Robot.CurrentClipId);
        Assert.Equal("Walk", Find("Guard").GetComponent<ModelAnimator>()!.CurrentClipId); // the same model, each with its own animation
        Assert.Empty(_problems);
    }

    [Fact]
    public void TheGuard_FindsTheWayAroundABox()
    {
        Seconds(0.2);
        Find("Robot").Transform!.Position = new(8.9f, 0, 2);
        Find("Guard").Transform!.Position = new(5.1f, 0, 2);
        float least = 9, side = 0;
        Seconds(6, () =>
        {
            var at = At("Guard");
            least = MathF.Min(least, Vector2.Distance(new(at.X, at.Z), new(Math.Clamp(at.X, 5.5f, 8.5f), Math.Clamp(at.Z, 0.5f, 3.5f))));
            side = MathF.Max(side, MathF.Abs(at.Z - 2));
            return Robot.CurrentClipId == "Fall";
        });
        Assert.Equal("Fall", Robot.CurrentClipId);
        Assert.True(least > 0.33f && side > 1.8f, $"{least} {side}");
        Assert.Empty(_problems);
    }

    [Fact]
    public void TheGuard_CatchesTheRobot_WhichFallsOver_AndStartsAgain()
    {
        Seconds(0.5);
        var start = At("Robot");
        Seconds(0.1);
        _keys.SetKey(Key.W, true);
        Seconds(12, () => Robot.CurrentClipId == "Fall");
        Assert.Equal("Fall", Robot.CurrentClipId);
        Seconds(0.8);
        var lying = At("Robot");
        Assert.True(Vector3.Distance(lying, start) > 3);
        _keys.SetKey(Key.W, false);
        Seconds(0.8);
        Assert.True(Vector3.Distance(At("Robot"), start) < 0.2f, $"{At("Robot")}");
        Assert.Equal("Idle", Robot.CurrentClipId);
        Assert.Empty(_problems);
    }
}
