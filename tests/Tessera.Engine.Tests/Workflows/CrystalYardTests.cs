using System.Numerics;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.UI;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>examples/CrystalYard: a 3D game without any C#. It is played to the end with keys and the mouse only, before and after a save.</summary>
[Collection("CSharpScripts")]
public sealed class CrystalYardTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly InputState _keys = new();
    private readonly List<string> _problems = [];
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private GameSession? _run;

    public CrystalYardTests() => Log.Logged += Hear;
    public void Dispose() { Log.Logged -= Hear; Stop(); _tmp.Dispose(); }
    private void Hear(LogEntry e) { if (e.Level is LogLevel.Error or LogLevel.Warning && Environment.CurrentManagedThreadId == _thread) _problems.Add(e.Message); }
    private void Stop() { _run?.Runner.Shutdown(); _run?.Dispose(); _run = null; }

    private static string Example => Path.Combine(Assertions.RepoRoot(), "examples", "CrystalYard");

    private void Start(string path)
    {
        Stop();
        _keys.ReleaseAll();
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = path }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        _run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, _keys));
        Frames(30);
    }

    private void Frames(int n) { for (int i = 0; i < n; i++) { _run!.Update(1f / 60); _keys.NextFrame(); } }
    private void Tap(Key k) { _keys.SetKey(k, true); Frames(2); _keys.SetKey(k, false); Frames(2); }
    private GameObject? Find(string name) => _run!.Scene.FindByName(name);
    private Vector3 At(string name) => _run!.Scene.GetWorldMatrix(Find(name)!).Translation;
    private int Crystals => (int)Find("Game")!.GetComponent<VisualScript>()!.GetVariable("crystals").AsNumber();

    /// <summary>Holds W, A, S and D until the player is there, like a person who looks at the screen.</summary>
    private void Walk(float x, float z, bool jump = false, float near = 0.25f, int most = 600)
    {
        for (int i = 0; i < most; i++)
        {
            var d = new Vector2(x, z) - new Vector2(At("Player").X, At("Player").Z);
            if (d.Length() < near) break;
            _keys.SetKey(Key.D, d.X > 0.12f);
            _keys.SetKey(Key.A, d.X < -0.12f);
            _keys.SetKey(Key.S, d.Y > 0.12f);
            _keys.SetKey(Key.W, d.Y < -0.12f);
            _keys.SetKey(Key.Space, jump && i % 10 == 5);
            Frames(1);
        }
        foreach (var k in new[] { Key.W, Key.A, Key.S, Key.D, Key.Space }) _keys.SetKey(k, false);
        Frames(2);
        var at = At("Player");
        Assert.True(Vector2.Distance(new(x, z), new(at.X, at.Z)) < near + 0.3f, $"Wanted to walk to ({x}, {z}) but got stuck at {at}. Crystals: {Crystals}");
    }

    private void PlayToTheEnd()
    {
        Assert.Equal(0, Crystals);
        Walk(-6, 6);
        Assert.Equal(1, Crystals);
        Walk(5, 7.4f);
        Walk(5, 5, jump: true); // on the step
        Assert.Equal(2, Crystals);

        // Push the big ball onto the goal: the gate sinks.
        Walk(8, 6.5f);
        Assert.True(At("Gate").Y > 1);
        Walk(8, -2, near: 0.5f);
        Frames(240);
        Assert.True(At("Gate").Y < -1.2f, $"The gate is at {At("Gate")}, the ball at {At("Big Ball")}");
        Walk(5.6f, -2);
        Walk(5.6f, -7.5f, jump: true);
        Walk(8, -9);
        Assert.Equal(3, Crystals);

        // Back, through between the wall and the crates, and to the last two.
        Walk(5.6f, -7.5f);
        Walk(5.6f, -2, jump: true);
        Walk(3, -3);
        Walk(2.8f, -6);
        Walk(0, -6);
        Assert.Equal(4, Crystals);
        Walk(-3.4f, -4.4f);
        Tap(Key.A); // face the button
        Tap(Key.E);
        Frames(10);
        Walk(-3.4f, -6);
        Walk(-5.6f, -6.2f);
        Walk(-8, -4.4f, jump: true);
        for (int i = 0; i < 600 && At("Lift").Y > 0.2f; i++) Frames(1); // the lift left without the player; wait for it
        Walk(-8, -4.4f, jump: true);
        Throw(At("Button")); // a ball starts the lift too
        for (int i = 0; i < 300 && At("Lift").Y < 3; i++) Frames(1);
        Assert.True(At("Player").Y > 3.5f, $"The player is at {At("Player")}, the lift at {At("Lift")}");
        Walk(-8, -8);
        Assert.Equal(5, Crystals);
        Assert.True(Find("Won Label")!.GetComponent<UiLabel>()!.Visible);
        Assert.Empty(_problems);
    }

    private void Throw(Vector3 at)
    {
        var camera = CameraMath.FindMainCamera(_run!.Scene)!;
        var size = _run.Services.ScreenSize;
        var view = CameraMath.View(_run.Scene, camera.GameObject!) * CameraMath.Projection(camera, size.X / size.Y);
        var p = Vector4.Transform(new Vector4(at, 1), view);
        _keys.SetMousePosition(new((p.X / p.W + 1) / 2 * size.X, (1 - p.Y / p.W) / 2 * size.Y));
        _keys.SetMouseButton(MouseButton.Left, true);
        Frames(1);
        _keys.SetMouseButton(MouseButton.Left, false);
        Frames(1);
    }

    [Fact]
    public void TheProject_HasOnlyBlocks_AndNoProblems()
    {
        var report = ProjectValidator.Validate(Example);
        var issues = report.Issues.Where(i => i.Code != IssueCodes.MissingFolder); // git keeps no empty folders
        Assert.True(!issues.Any(), string.Join("\n", issues));
        Assert.Empty(Directory.EnumerateFiles(Example, "*.cs", SearchOption.AllDirectories));
        var scene = ProjectLoader.Open(Example).Project!.LoadScene("yard", new IssueList())!;
        Assert.DoesNotContain(scene.Objects, o => o.Components.Any(c => c is CharacterController3D or CameraFollow3D)); // blocks do that
    }

    [Fact]
    public void TheGame_CanBeWon_AndAgainAfterSavingAndReopening()
    {
        Start(Example);
        Assert.Equal("yard-yard", _run!.Services.Get<Audio.MusicPlayer>()?.Clip);
        Assert.IsType<Rendering2D.FileFont>(Rendering2D.ProjectFonts.For(_run.Services.Assets, Find("Won Label")!.GetComponent<UiLabel>()!.Font));
        PlayToTheEnd();

        var project = CopyOfTheExample();
        var copy = project.RootPath;
        project.SaveScene(project.LoadScene("yard", new IssueList())!);
        foreach (var doc in VisualScriptLibrary.Load(copy, new IssueList()).All.ToList()) File.WriteAllText(project.FullPath(doc.RelativePath!), doc.Serialize());
        Start(copy);
        PlayToTheEnd();
    }

    private GameProject CopyOfTheExample()
    {
        var copy = Path.Combine(_tmp.Path, "Copy");
        foreach (var f in Directory.EnumerateFiles(Example, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(Example, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        return ProjectLoader.Open(copy).Project!;
    }

    /// <summary>What someone does who switches an older project to the 3D physics with turning: the setting first, then "Can rotate" on what should roll.</summary>
    private string WithTurning(bool rolling)
    {
        var project = CopyOfTheExample();
        project.Settings.Physics.Realistic3D = true;
        project.SaveSettings();
        if (!rolling) return project.RootPath;
        var scene = project.LoadScene("yard", new IssueList())!;
        foreach (var o in scene.Objects.Where(o => o.Name.StartsWith("Crate") || o.Name.EndsWith("Ball"))) o.GetComponent<Rigidbody3D>()!.CanRotate = true;
        project.SaveScene(scene);
        return project.RootPath;
    }

    [Theory, InlineData(false), InlineData(true)]
    public void TheGame_CanStillBeWon_WithTurning(bool rolling)
    {
        Start(WithTurning(rolling));
        Assert.IsType<RigidWorld3D>(_run!.Services.Physics3D);
        PlayToTheEnd();
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Balls_KnockDownCrates_AndGoAway_TheCameraFollows_AndTheMapOpens(bool turning)
    {
        Start(turning ? WithTurning(rolling: true) : Example);
        Walk(0, 2);
        Frames(60);
        Assert.True(Vector3.Distance(At("Main Camera"), At("Player") + new Vector3(0, 6, 9)) < 0.3f, $"{At("Main Camera")}");
        int objects = _run!.Scene.Objects.Count;
        for (int i = 0; i < 4; i++) { Throw(At("Crate 6")); Frames(20); }
        Assert.Equal(objects + 4, _run.Scene.Objects.Count);
        Assert.True(At("Crate 6").Y < 2, $"{At("Crate 6")}");
        Frames(300);
        Assert.Equal(objects, _run.Scene.Objects.Count);

        _keys.AddScroll(3);
        Frames(3);
        Assert.Equal(43, Find("Main Camera")!.GetComponent<Camera>()!.FieldOfView, 1);
        Tap(Key.M);
        Assert.Equal("Map Camera", CameraMath.FindMainCamera(_run.Scene)!.GameObject!.Name);
        Tap(Key.M);
        Assert.Equal("Main Camera", CameraMath.FindMainCamera(_run.Scene)!.GameObject!.Name);
        Assert.Empty(_problems);
    }
}
