using System.Numerics;
using Tessera.Animation;
using Tessera.Cli;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Input;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Tilemaps;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>Records trigger callbacks on the object it is attached to (added in code; never serialized).</summary>
internal sealed class Phase2TriggerRecorder : Component
{
    public readonly List<GameObject> Entered = [];
    public readonly List<GameObject> Exited = [];
    public int Stays;
    public override void OnTriggerEnter2D(Collision2D other) => Entered.Add(other.Other);
    public override void OnTriggerStay2D(Collision2D other) => Stays++;
    public override void OnTriggerExit2D(Collision2D other) => Exited.Add(other.Other);
}

/// <summary>
/// A headless game built exactly like the window host builds it: a project on disk, validated and loaded by
/// <see cref="GameLauncher.Prepare"/>, services from <see cref="GameLauncher.CreateServices"/> (real
/// <see cref="ActionInput"/> over <see cref="InputState"/>, real <see cref="PhysicsWorld2D"/>, animation library) and
/// the host's frame protocol: script → <see cref="SceneRunner.Update"/> → <see cref="InputState.NextFrame"/>.
/// </summary>
internal sealed class Phase2Game : IDisposable
{
    public const string SceneId = "play";
    private readonly TempDir _tmp = new();

    private Phase2Game(string sceneJson, string? script, Action<string>? populate)
    {
        var created = ProjectCreator.Create(_tmp.Path, "Game");
        populate?.Invoke(created.RootPath);
        File.WriteAllText(Path.Combine(created.RootPath, "Scenes", "Play.scene.json"), sceneJson);

        PrepareIssues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = created.RootPath, SceneId = SceneId, InputScript = script }, PrepareIssues);
        Assert.True(game is not null, "The game did not start:\n" + string.Join("\n", PrepareIssues.Items));
        Project = game!.Project;
        Scene = game.Scene;
        Script = script is null ? null : SimulatedInputScript.Parse(script);
        Runner = new SceneRunner(Scene, GameLauncher.CreateServices(Project, Scene, State));
        Dt = Project.Settings.Physics.FixedTimestep;
    }

    public static Phase2Game Start(string sceneJson, string? script = null, Action<string>? populate = null) => new(sceneJson, script, populate);

    public IssueList PrepareIssues { get; }
    public GameProject Project { get; }
    public Scene Scene { get; }
    public InputState State { get; } = new();
    public SimulatedInputScript? Script { get; }
    public SceneRunner Runner { get; }
    public float Dt { get; }
    public long Frame { get; private set; }

    public GameObject Obj(string id) => Scene.Find(id) ?? throw new InvalidOperationException($"No object '{id}'.");
    public Vector3 Pos(string id) => Obj(id).Transform!.Position;
    public T Get<T>(string id) where T : Component => Obj(id).GetComponent<T>() ?? throw new InvalidOperationException($"'{id}' has no {typeof(T).Name}.");

    /// <summary>Runs whole frames with the deterministic step (one physics fixed step per frame).</summary>
    public void Run(int frames, Action? afterEachFrame = null)
    {
        for (int i = 0; i < frames; i++)
        {
            Script?.Apply(State, Frame);
            Runner.Update(Dt);
            State.NextFrame();
            Frame++;
            afterEachFrame?.Invoke();
        }
    }

    public void Dispose()
    {
        Runner.Shutdown();
        _tmp.Dispose();
    }
}

public class Phase2IntegrationTests
{
    private const string Camera = """
        { "id": "camera", "name": "Camera", "components": [
          { "type": "Transform", "position": [0, 2, 0] },
          { "type": "Camera", "orthographicSize": 6 },
          { "type": "CameraFollow2D", "target": "player", "smoothTime": 0 } ] }
        """;

    private const string Player = """
        { "id": "player", "name": "Player", "tag": "Player", "components": [
          { "type": "Transform", "position": [0, 0.6, 0] },
          { "type": "SpriteRenderer", "size": [0.8, 1] },
          { "type": "Rigidbody2D" },
          { "type": "BoxCollider2D", "size": [0.8, 1] },
          { "type": "PlatformerController2D" } ] }
        """;

    /// <summary>Ground whose top surface is y = 0, from x = -15 to 15.</summary>
    private const string BoxGround = """
        { "id": "ground", "name": "Ground", "components": [
          { "type": "Transform", "position": [0, -0.5, 0] },
          { "type": "SpriteRenderer", "size": [30, 1] },
          { "type": "BoxCollider2D", "size": [30, 1] } ] }
        """;

    private const string Coin = """
        { "id": "coin", "name": "Coin", "tag": "Coin", "components": [
          { "type": "Transform", "position": [3, 0.5, 0] },
          { "type": "SpriteRenderer", "size": [0.4, 0.4] },
          { "type": "CircleCollider2D", "radius": 0.25, "isTrigger": true } ] }
        """;

    private static string SceneJson(params string[] objects) =>
        "{ \"formatVersion\": 1, \"id\": \"play\", \"name\": \"Play\", \"dimension\": \"2D\", \"objects\": [\n" + string.Join(",\n", objects) + "\n] }";

    private static string PlatformerScene => SceneJson(Camera, BoxGround, Player, Coin);

    private static void AssertClean(Phase2Game game) =>
        Assert.True(game.PrepareIssues.Items.Count == 0, "Expected no validation issues:\n" + string.Join("\n", game.PrepareIssues.Items));

    // ---- Gameplay through the real runtime wiring ----------------------------------------------------------------

    [Fact]
    public void Services_AreWiredLikeTheWindowHost()
    {
        using var game = Phase2Game.Start(PlatformerScene);
        AssertClean(game);
        var services = game.Runner.Services;
        var input = Assert.IsType<ActionInput>(services.Input);
        Assert.Same(game.State, input.State);
        Assert.True(input.Map.TryGetAxis("MoveX", out _));
        Assert.True(input.Map.TryGetAction("Jump", out _));
        var world = Assert.IsType<PhysicsWorld2D>(services.Physics2D);
        Assert.Equal(game.Project.Settings.Physics.Gravity, world.Gravity);
        Assert.Equal(game.Project.Settings.Physics.FixedTimestep, services.Time.FixedDeltaTime);
        Assert.NotNull(services.Get<AnimationLibrary>());
        Assert.Same(game.Project.Assets, services.Assets);
        Assert.Equal(new Vector2(game.Project.Settings.Window.Width, game.Project.Settings.Window.Height), services.ScreenSize);
    }

    [Fact]
    public void Player_FallsAndRestsOnTheGround()
    {
        using var game = Phase2Game.Start(PlatformerScene);
        game.Run(60);
        Assert.Equal(60, game.Runner.FixedStepCount); // the deterministic step gives exactly one fixed step per frame
        Assert.InRange(game.Pos("player").Y, 0.49f, 0.52f);
        Assert.InRange(game.Pos("player").X, -0.001f, 0.001f);
        Assert.True(game.Get<Rigidbody2D>("player").IsGrounded);
        Assert.True(game.Get<PlatformerController2D>("player").IsGrounded);
        Assert.Equal(PlatformerState.Idle, game.Get<PlatformerController2D>("player").State);
    }

    [Fact]
    public void HoldingTheMoveAction_MovesThePlayerRight_AndStopsWhenReleased()
    {
        using var game = Phase2Game.Start(PlatformerScene, "Right@30-89");
        game.Run(30);
        Assert.InRange(game.Pos("player").X, -0.001f, 0.001f); // nothing pressed yet

        game.Run(60);
        var controller = game.Get<PlatformerController2D>("player");
        float xWhileHeld = game.Pos("player").X;
        Assert.True(xWhileHeld > 4f, $"Expected the player to have run right, x = {xWhileHeld}");
        Assert.True(xWhileHeld < 6.1f, $"1 s at moveSpeed 6 cannot exceed 6 units, x = {xWhileHeld}");
        Assert.Equal(1f, controller.MoveInput);
        Assert.Equal(1, controller.Facing);
        Assert.True(controller.IsGrounded);

        game.Run(60); // released at frame 90: decelerates and stops
        float xAfter = game.Pos("player").X;
        game.Run(10);
        Assert.Equal(xAfter, game.Pos("player").X, 3);
        Assert.Equal(0f, controller.MoveInput);
        Assert.InRange(game.Pos("player").Y, 0.49f, 0.52f);
    }

    [Fact]
    public void MoveAxis_AlsoWorksWithTheOtherBindings_AndTheCameraFollows()
    {
        using var game = Phase2Game.Start(PlatformerScene, "A@20-60");
        game.Run(70);
        Assert.True(game.Pos("player").X < -3f, $"A is bound to MoveX negative, x = {game.Pos("player").X}");
        Assert.Equal(-1, game.Get<PlatformerController2D>("player").Facing);
        Assert.True(game.Get<SpriteRenderer>("player").FlipX);
        Assert.Equal(game.Pos("player").X, game.Pos("camera").X, 2); // CameraFollow2D with smoothTime 0
    }

    [Fact]
    public void Jump_LeavesTheGround_AndLandsAgain()
    {
        using var game = Phase2Game.Start(PlatformerScene, "Space@40-70");
        game.Run(40);
        var body = game.Get<Rigidbody2D>("player");
        var controller = game.Get<PlatformerController2D>("player");
        Assert.True(body.IsGrounded);
        float restY = game.Pos("player").Y;

        float maxY = restY;
        int airFrames = 0, jumps = 0;
        bool sawJumpState = false, sawFallState = false;
        controller.Jumped += (_, _) => jumps++;
        game.Run(110, () =>
        {
            maxY = MathF.Max(maxY, game.Pos("player").Y);
            if (!body.IsGrounded) airFrames++;
            sawJumpState |= controller.State == PlatformerState.Jump;
            sawFallState |= controller.State == PlatformerState.Fall;
        });

        Assert.Equal(1, jumps); // one press = one jump, even though the key is held for 31 frames
        // jumpVelocity 12 against gravity 20 peaks at v²/2g = 3.6 units.
        Assert.InRange(maxY - restY, 3.0f, 3.8f);
        Assert.InRange(airFrames, 60, 80); // 2v/g = 1.2 s = 72 frames
        Assert.True(sawJumpState && sawFallState);
        Assert.True(body.IsGrounded, "The player should have landed again.");
        Assert.Equal(restY, game.Pos("player").Y, 2);
        Assert.Equal(PlatformerState.Idle, controller.State);
    }

    [Fact]
    public void ShortJumpPress_IsCut_AndAHeldMoveKeyCarriesThePlayerInTheAir()
    {
        using var full = Phase2Game.Start(PlatformerScene, "Space@40-70");
        using var tap = Phase2Game.Start(PlatformerScene, "Space@40-42; Right@40-100");
        float fullMax = 0, tapMax = 0;
        full.Run(150, () => fullMax = MathF.Max(fullMax, full.Pos("player").Y));
        tap.Run(150, () => tapMax = MathF.Max(tapMax, tap.Pos("player").Y));
        Assert.True(tapMax > 1.0f, $"A tap still jumps, peak y = {tapMax}");
        Assert.True(tapMax < fullMax - 1f, $"A tap ({tapMax}) must be clearly lower than a held jump ({fullMax}).");
        Assert.True(tap.Pos("player").X > 3f);
        Assert.True(tap.Get<Rigidbody2D>("player").IsGrounded);
    }

    [Fact]
    public void TriggerCoin_FiresOnTriggerEnter2D_Once_ThenExit()
    {
        using var game = Phase2Game.Start(PlatformerScene, "Right@30-200");
        var recorder = game.Obj("coin").AddComponent(new Phase2TriggerRecorder());
        var playerRecorder = game.Obj("player").AddComponent(new Phase2TriggerRecorder());

        game.Run(30);
        Assert.Empty(recorder.Entered); // 3 units away

        game.Run(120);
        Assert.Single(recorder.Entered);
        Assert.Same(game.Obj("player"), recorder.Entered[0]);
        Assert.Single(playerRecorder.Entered); // both sides are told
        Assert.Same(game.Obj("coin"), playerRecorder.Entered[0]);
        Assert.True(recorder.Stays > 0);
        Assert.Single(recorder.Exited); // the player ran through and out the other side
        Assert.True(game.Pos("player").X > 4f, "A trigger must not block movement.");
    }

    [Fact]
    public void CollectingACoin_ByRemovingItInTheCallback_IsSafe()
    {
        using var game = Phase2Game.Start(PlatformerScene, "D@10-200");
        var recorder = game.Obj("coin").AddComponent(new Phase2TriggerRecorder());
        game.Run(150, () =>
        {
            if (recorder.Entered.Count > 0 && game.Scene.Find("coin") is not null) game.Scene.Remove("coin");
        });
        Assert.Single(recorder.Entered);
        Assert.Null(game.Scene.Find("coin"));
        Assert.True(game.Pos("player").X > 5f);
    }

    [Fact]
    public void Tilemap_ProvidesSolidGround()
    {
        // 12 x 2 cells of 1 unit, top-left corner at (-6, 0): the top surface is y = 0, the right edge x = 6.
        const string tilemap = """
            { "id": "tiles", "name": "Tiles", "components": [
              { "type": "Transform", "position": [-6, 0, 0] },
              { "type": "Tilemap", "columns": 12, "tiles": [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1] } ] }
            """;
        using var game = Phase2Game.Start(SceneJson(Camera, tilemap, Player), "Right@40-400; Space@60-80");
        AssertClean(game);
        var body = game.Get<Rigidbody2D>("player");

        game.Run(40);
        Assert.True(body.IsGrounded, "The player should stand on the tilemap.");
        Assert.InRange(game.Pos("player").Y, 0.49f, 0.52f);
        Assert.Equal(1, game.Get<Tilemap>("tiles").ColliderRects.Count); // 24 cells merged into one box

        float maxY = 0;
        game.Run(100, () => maxY = MathF.Max(maxY, game.Pos("player").Y));
        Assert.True(maxY > 3f, "Jumping works from tile ground.");

        game.Run(260); // keeps running right, past the edge at x = 6, and falls off
        Assert.True(game.Pos("player").X > 6f);
        Assert.True(game.Pos("player").Y < -5f, $"Past the last tile there is nothing to stand on, y = {game.Pos("player").Y}");
    }

    [Fact]
    public void Tilemap_NonSolidTiles_DoNotCollide()
    {
        const string tilemap = """
            { "id": "tiles", "name": "Tiles", "components": [
              { "type": "Transform", "position": [-6, 0, 0] },
              { "type": "Tilemap", "columns": 12, "solid": false, "tiles": [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0] } ] }
            """;
        using var game = Phase2Game.Start(SceneJson(Camera, tilemap, Player));
        game.Run(60);
        Assert.True(game.Pos("player").Y < -5f);
        Assert.False(game.Get<Rigidbody2D>("player").IsGrounded);
    }

    private static void AddRunAnimation(string root)
    {
        AnimationTestData.WriteSheet(root); // Assets/player.png: 64x32, 16x16 cells = 8 frames, id tex-player
        File.WriteAllText(Path.Combine(root, "Animations", "run.anim.json"), AnimationTestData.Clip("player-run", "tex-player", "[4, 5, 6, 7]"));
        File.WriteAllText(Path.Combine(root, "Animations", "idle.anim.json"), AnimationTestData.Clip("player-idle", "tex-player", "[0, 1]"));
        // A block script for the coin (Phase 3), so the every-component scene also covers VisualScript.
        File.WriteAllText(Path.Combine(root, "VisualScripts", "coin.blocks.json"), """
            { "formatVersion": 1, "id": "coin-spin", "name": "Coin Spin",
              "scripts": [ { "id": "spin", "event": { "block": "events.whenGameStarts" },
                "body": [ { "block": "logic.forever", "branches": { "body": [ { "block": "transform.rotateBy", "inputs": { "degrees": 3 } } ] } } ] } ] }
            """);
    }

    [Fact]
    public void SpriteAnimator_AdvancesFrames_FromAClipFile()
    {
        const string animated = """
            { "id": "anim", "name": "Animated", "components": [
              { "type": "Transform" },
              { "type": "SpriteRenderer" },
              { "type": "SpriteAnimator", "clip": "player-run" } ] }
            """;
        using var game = Phase2Game.Start(SceneJson(Camera.Replace("\"target\": \"player\"", "\"target\": \"anim\""), animated), populate: AddRunAnimation);
        AssertClean(game);
        var animator = game.Get<SpriteAnimator>("anim");
        var renderer = game.Get<SpriteRenderer>("anim");

        var seen = new List<int>();
        game.Run(24, () => { if (seen.Count == 0 || seen[^1] != renderer.Frame) seen.Add(renderer.Frame); }); // 0.4 s at 10 fps
        Assert.True(animator.IsPlaying);
        Assert.Equal("player-run", animator.CurrentClipId);
        Assert.Equal("tex-player", renderer.Sprite.Id);
        Assert.Equal([4, 5, 6, 7, 4], seen); // the clip's cells in order, then it loops
        Assert.Same(game.Runner.Services.Get<AnimationLibrary>(), game.Runner.Services.Get<AnimationLibrary>());
        Assert.Equal(2, game.Runner.Services.Get<AnimationLibrary>()!.Count);
    }

    [Fact]
    public void PlatformerController_SwitchesClips_OnTheSpriteAnimator()
    {
        var player = Player
            .Replace("{ \"type\": \"PlatformerController2D\" }", "{ \"type\": \"SpriteAnimator\" }, { \"type\": \"PlatformerController2D\", \"idleClip\": \"player-idle\", \"runClip\": \"player-run\" }");
        using var game = Phase2Game.Start(SceneJson(Camera, BoxGround, player), "Right@40-80", AddRunAnimation);
        AssertClean(game);
        var animator = game.Get<SpriteAnimator>("player");
        game.Run(40);
        Assert.Equal("player-idle", animator.CurrentClipId);
        game.Run(30);
        Assert.Equal("player-run", animator.CurrentClipId);
        Assert.Contains(game.Get<SpriteRenderer>("player").Frame, new[] { 4, 5, 6, 7 });
        game.Run(60);
        Assert.Equal("player-idle", animator.CurrentClipId);
    }

    [Fact]
    public void MovingPlatform_CarriesThePlayer()
    {
        const string platform = """
            { "id": "lift", "name": "Lift", "components": [
              { "type": "Transform", "position": [0, -0.25, 0] },
              { "type": "SpriteRenderer", "size": [3, 0.5] },
              { "type": "Rigidbody2D", "bodyType": "Kinematic" },
              { "type": "BoxCollider2D", "size": [3, 0.5] },
              { "type": "MovingPlatform2D", "travel": [4, 0], "speed": 2, "pauseTime": 0 } ] }
            """;
        using var game = Phase2Game.Start(SceneJson(Camera, platform, Player));
        AssertClean(game);
        game.Run(100);
        Assert.True(game.Pos("lift").X > 2.5f, $"The platform should have moved, x = {game.Pos("lift").X}");
        Assert.True(game.Get<Rigidbody2D>("player").IsGrounded);
        Assert.InRange(game.Pos("player").X - game.Pos("lift").X, -0.3f, 0.3f); // the rider stays on it
        Assert.InRange(game.Pos("player").Y, 0.45f, 0.55f);
    }

    [Fact]
    public void ScriptedRuns_AreDeterministic()
    {
        const string script = "Right@10-50; Space@20-30, 70-72; Left@90-130; GamepadLeftX=1@140-170";
        string RunOnce()
        {
            using var game = Phase2Game.Start(PlatformerScene, script);
            var trace = new System.Text.StringBuilder();
            game.Run(200, () =>
            {
                var p = game.Pos("player");
                trace.Append(BitConverter.SingleToInt32Bits(p.X)).Append(',').Append(BitConverter.SingleToInt32Bits(p.Y)).Append(';');
            });
            return trace.ToString();
        }
        var first = RunOnce();
        Assert.Equal(first, RunOnce()); // bit-identical positions on every frame
    }

    // ---- Launch options and CLI plumbing -------------------------------------------------------------------------

    [Fact]
    public void LaunchOptions_FrameStep_IsFixedForBoundedOrScriptedRuns()
    {
        const double step = 1.0 / 60.0;
        Assert.Equal(0, new LaunchOptions { ProjectPath = "." }.ResolveFrameStep(step)); // normal play: real time
        Assert.Equal(step, new LaunchOptions { ProjectPath = ".", MaxFrames = 10 }.ResolveFrameStep(step));
        Assert.Equal(step, new LaunchOptions { ProjectPath = ".", ScreenshotPath = "a.png" }.ResolveFrameStep(step));
        Assert.Equal(step, new LaunchOptions { ProjectPath = ".", InputScript = "Space@1" }.ResolveFrameStep(step));
        Assert.Equal(0.02, new LaunchOptions { ProjectPath = ".", FixedDeltaTime = 0.02 }.ResolveFrameStep(step));
        Assert.Equal(0, new LaunchOptions { ProjectPath = ".", MaxFrames = 10, FixedDeltaTime = -1 }.ResolveFrameStep(step));
        Assert.Equal(0.25, new LaunchOptions { ProjectPath = ".", FixedDeltaTime = 5 }.ResolveFrameStep(step)); // clamped
    }

    [Fact]
    public void Prepare_RejectsAnInvalidInputScript_BeforeAnyWindowOpens()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var issues = new IssueList();
        Assert.Null(GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath, InputScript = "NoSuchKey@1-2" }, issues));
        var issue = Assertions.HasIssue(issues.Items, InputIssueCodes.InvalidSimulationScript);
        Assert.Equal("--input", issue.JsonPath);
        Assert.False(string.IsNullOrEmpty(issue.Hint));

        Assert.NotNull(GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath, InputScript = "Right@0-90; Space@20-24" }, new IssueList()));
    }

    [Theory]
    [InlineData("--input", "Bogus@@")]
    [InlineData("--fixed-dt", "abc")]
    [InlineData("--fixed-dt", "5")]
    [InlineData("--frames", "-3")]
    public void Cli_Run_RejectsBadOptions_WithUsageError(string option, string value)
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(ExitCodes.Usage, CommandLine.Execute(["run", p.RootPath, option, value], output, error));
        Assert.Contains(option, error.ToString());
    }

    [Fact]
    public void Cli_Run_StopsOnValidationErrors_BeforeOpeningAWindow_EvenWithNewOptions()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        tmp.File("Game/Settings/input.json", """{ "formatVersion": 1, "actions": { "Jump": { "keys": ["Spacebar"] } } }""");
        var output = new StringWriter();
        int code = CommandLine.Execute(["run", p.RootPath, "--frames", "5", "--input", "Space@1", "--debug-physics", "--fixed-dt", "0.02"], output, new StringWriter());
        Assert.Equal(ExitCodes.ValidationFailed, code);
        Assert.Contains("TS1501", output.ToString());
        Assert.Contains("Settings/input.json", output.ToString());
    }

    [Fact]
    public void Cli_Help_DocumentsTheNewRunOptions()
    {
        var output = new StringWriter();
        Assert.Equal(ExitCodes.Ok, CommandLine.Execute(["help"], output, new StringWriter()));
        foreach (var option in new[] { "--input", "--debug-physics", "--fixed-dt", "--realtime", "--screenshot", "--frames" })
            Assert.Contains(option, output.ToString());
    }

    [Fact]
    public void Cli_Components_ListsEveryPhase2Component()
    {
        var output = new StringWriter();
        Assert.Equal(ExitCodes.Ok, CommandLine.Execute(["components", "--json"], output, new StringWriter()));
        foreach (var name in Phase2Components) Assert.Contains($"\"type\": \"{name}\"", output.ToString());
    }

    // ---- Registration, project template and validation -----------------------------------------------------------

    private static readonly string[] Phase2Components =
    [
        "Rigidbody2D", "BoxCollider2D", "CircleCollider2D", "SpriteAnimator", "Tilemap", "ParticleEmitter2D",
        "PlatformerController2D", "TopDownController2D", "CameraFollow2D", "Parallax2D", "MovingPlatform2D",
    ];

    [Fact]
    public void BuiltIns_IncludeEveryPhase2Component_InDefaultAndFreshRegistries()
    {
        foreach (var registry in new[] { ComponentRegistry.Default, ComponentRegistry.CreateWithBuiltIns() })
        foreach (var name in Phase2Components)
            Assert.True(registry.Get(name) is not null, $"Component '{name}' is not registered as a built-in.");
        foreach (var type in GameplayComponents.Types) Assert.NotNull(ComponentRegistry.Default.GetDescriptor(type));
    }

    [Fact]
    public void NewProject_HasDefaultInputMap_AndValidatesWithZeroIssues()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Fresh Game");
        var inputFile = Path.Combine(p.RootPath, "Settings", "input.json");
        Assert.True(File.Exists(inputFile));
        Assert.Equal(InputMap.CreateDefault().Serialize(), File.ReadAllText(inputFile));

        var report = ProjectValidator.Validate(p.RootPath);
        Assert.True(report.Issues.Count == 0, "A new project must validate without any issue:\n" + string.Join("\n", report.Issues));
        Assert.True(report.IsValid);
        Assert.Equal(0, report.WarningCount);

        var output = new StringWriter();
        Assert.Equal(ExitCodes.Ok, CommandLine.Execute(["new", "CliGame", "--path", tmp.Path], output, new StringWriter()));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "CliGame", "Settings", "input.json")));
        var cliReport = ProjectValidator.Validate(Path.Combine(tmp.Path, "CliGame"));
        Assert.True(cliReport.Issues.Count == 0, string.Join("\n", cliReport.Issues));
    }

    /// <summary>A scene that uses every registered component type with non-default values.</summary>
    private const string EverythingScene = """
        {
          "formatVersion": 1, "id": "play", "name": "Everything", "dimension": "2D",
          "objects": [
            { "id": "camera", "name": "Camera", "components": [
              { "type": "Transform", "id": "camera.t", "position": [0, 2, 0] },
              { "type": "Camera", "id": "camera.c", "orthographicSize": 7, "backgroundColor": "#102030" },
              { "type": "CameraFollow2D", "id": "camera.f", "target": "player", "offset": [0, 1.5], "smoothTime": 0.2, "deadZone": [1, 0.5],
                "lookAhead": 1.5, "useBounds": true, "boundsMin": [-30, -8], "boundsMax": [30, 12] } ] },
            { "id": "sky", "name": "Sky", "components": [
              { "type": "Transform", "id": "sky.t", "position": [0, 4, 0] },
              { "type": "SpriteRenderer", "id": "sky.s", "size": [40, 10], "color": "#22334480", "layer": -10 },
              { "type": "Parallax2D", "id": "sky.p", "scrollFactor": [0.2, 0.9], "camera": "camera", "repeatWidth": 40 } ] },
            { "id": "tiles", "name": "Tiles", "components": [
              { "type": "Transform", "id": "tiles.t", "position": [-8, 0, 0] },
              { "type": "Tilemap", "id": "tiles.m", "tileset": "tex-player", "columns": 4, "cellSize": [4, 1], "tiles": [0, 1, 2, 3, 4, -1, -1, 7],
                "color": "#EEEEEE", "layer": -1, "order": 2, "solid": true, "solidTiles": [0, 1, 2, 3], "isTrigger": false, "collisionLayer": 3, "visible": true } ] },
            { "id": "player", "name": "Player", "tag": "Player", "components": [
              { "type": "Transform", "id": "player.t", "position": [0, 1, 0] },
              { "type": "SpriteRenderer", "id": "player.s", "sprite": "tex-player", "frame": 0, "size": [1, 1], "order": 10 },
              { "type": "SpriteAnimator", "id": "player.a", "clip": "player-idle", "playOnStart": true, "speed": 1.5 },
              { "type": "Rigidbody2D", "id": "player.rb", "mass": 2, "gravityScale": 1.2, "linearDamping": 0.1, "continuous": true },
              { "type": "BoxCollider2D", "id": "player.col", "size": [0.8, 1], "offset": [0, 0.05], "friction": 0.3, "bounciness": 0.1, "layer": 1 },
              { "type": "PlatformerController2D", "id": "player.ctl", "moveAxis": "MoveX", "jumpAction": "Jump", "moveSpeed": 7, "acceleration": 50,
                "deceleration": 60, "airControl": 0.5, "jumpVelocity": 11, "jumpCutMultiplier": 0.4, "coyoteTime": 0.08, "jumpBufferTime": 0.1,
                "maxFallSpeed": 18, "airJumps": 1, "flipSprite": true, "idleClip": "player-idle", "runClip": "player-run",
                "jumpClip": "player-run", "fallClip": "player-idle" } ] },
            { "id": "lift", "name": "Lift", "components": [
              { "type": "Transform", "id": "lift.t", "position": [12, 2, 0] },
              { "type": "SpriteRenderer", "id": "lift.s", "size": [3, 0.5] },
              { "type": "TextRenderer", "id": "lift.text", "text": "Lift {floor}\nup", "size": 0.4, "color": "#E8AE58", "anchor": "BottomLeft", "align": "Right", "maxWidth": 4, "backgroundColor": "#10172280", "layer": 1, "order": 2, "visible": false },
              { "type": "Rigidbody2D", "id": "lift.rb", "bodyType": "Kinematic" },
              { "type": "BoxCollider2D", "id": "lift.col", "size": [3, 0.5] },
              { "type": "MovingPlatform2D", "id": "lift.mp", "travel": [0, 3], "speed": 1.5, "pauseTime": 1, "pingPong": true } ] },
            { "id": "coin", "name": "Coin", "tag": "Coin", "components": [
              { "type": "Transform", "id": "coin.t", "position": [4, 1.5, 0] },
              { "type": "SpriteRenderer", "id": "coin.s", "size": [0.5, 0.5], "color": "#FFD040" },
              { "type": "CircleCollider2D", "id": "coin.col", "radius": 0.3, "isTrigger": true, "layer": 2 },
              { "type": "ParticleSystem2D", "id": "coin.sys", "effect": "fx-fire", "rateFactor": 2, "sizeFactor": 0.5, "tint": "#FFE080", "layer": 1, "order": 3 },
              { "type": "ParticleEmitter2D", "id": "coin.fx", "texture": "tex-player", "frame": 3, "playOnStart": true, "loop": true, "duration": 2,
                "emissionRate": 8, "burst": 4, "maxParticles": 64, "lifetimeMin": 0.5, "lifetimeMax": 1, "speedMin": 0.5, "speedMax": 1.5,
                "direction": 90, "spread": 60, "gravity": [0, -2], "startSize": 0.15, "endSize": 0.02, "startColor": "#FFE080",
                "endColor": "#FFE08000", "worldSpace": true, "seed": 7, "layer": 1, "order": 3 },
              { "type": "VisualScript", "id": "coin.script", "script": "coin-spin" } ] },
            { "id": "drone", "name": "Drone", "components": [
              { "type": "Transform", "id": "drone.t", "position": [-20, 6, 0] },
              { "type": "SpriteRenderer", "id": "drone.s", "size": [0.6, 0.6] },
              { "type": "Rigidbody2D", "id": "drone.rb", "gravityScale": 0 },
              { "type": "CircleCollider2D", "id": "drone.col", "radius": 0.3 },
              { "type": "TopDownController2D", "id": "drone.ctl", "moveXAxis": "MoveX", "moveYAxis": "MoveY", "speed": 4, "acceleration": 30,
                "normalizeDiagonal": true, "flipSprite": false, "idleClip": null, "walkClip": null } ] },
            { "id": "bot", "name": "Bot", "components": [
              { "type": "Transform", "id": "bot.t", "position": [60, 0, 0] },
              { "type": "MeshRenderer", "id": "bot.m", "model": "model-bot", "modelTurn": 180 },
              { "type": "ModelAnimator", "id": "bot.a", "animation": "Walk", "playOnStart": true, "speed": 1.5, "blendSeconds": 0.3 },
              { "type": "PathWalker", "id": "bot.w", "speed": 2, "faceDirection": false, "radius": 0.4, "height": 1.6, "stepHeight": 0.2, "maxSlope": 30 } ] },
            { "id": "bot-hat", "name": "Bot Hat", "parent": "bot", "components": [
              { "type": "Transform", "id": "bot-hat.t", "position": [0, 0.5, 0] },
              { "type": "AttachToModel", "id": "bot-hat.a", "bodyPart": "Head" } ] },
            { "id": "box3d", "name": "Box 3D", "components": [
              { "type": "Transform", "id": "box3d.t", "position": [40, 0, 0] },
              { "type": "MeshRenderer", "id": "box3d.m", "shape": "Capsule", "model": null, "material": null, "color": "#80C0FF", "castShadows": false },
              { "type": "Rigidbody3D", "id": "box3d.rb", "bodyType": "Kinematic", "mass": 2, "gravityScale": 0.5, "linearDamping": 0.1, "velocity": [0, 0, 0] },
              { "type": "BoxCollider3D", "id": "box3d.col", "size": [1, 2, 1], "center": [0, 0, 0], "isTrigger": false, "layer": 4, "friction": 0.1, "bounciness": 0 },
              { "type": "SphereCollider3D", "id": "box3d.sph", "radius": 0.4, "center": [0, 1, 0], "isTrigger": true },
              { "type": "CapsuleCollider3D", "id": "box3d.cap", "radius": 0.3, "height": 1.5, "center": [0, 1, 0], "isTrigger": true },
              { "type": "CharacterController3D", "id": "box3d.ctl", "moveSpeed": 4, "acceleration": 30, "jumpSpeed": 6, "turnSpeed": 360,
                "cameraRelative": false, "horizontalAxis": "MoveX", "verticalAxis": "MoveY", "jumpAction": "Jump" } ] },
            { "id": "sun3d", "name": "Sun 3D", "components": [
              { "type": "Transform", "id": "sun3d.t", "position": [40, 5, 0], "rotation": [-45, 30, 0] },
              { "type": "Light", "id": "sun3d.l", "lightType": "Spot", "color": "#FFEEDD", "intensity": 1.5, "range": 12, "spotAngle": 60, "castShadows": false },
              { "type": "CameraFollow3D", "id": "sun3d.f", "target": "box3d", "offset": [0, 4, 8], "smoothing": 3, "lookAtTarget": true } ] },
            { "id": "level3d", "name": "Level 3D", "components": [
              { "type": "Transform", "id": "level3d.t", "position": [60, 0, 0] },
              { "type": "MeshRenderer", "id": "level3d.m", "shape": "Cone" },
              { "type": "ModelCollider3D", "id": "level3d.c", "center": [0, 1, 0], "isTrigger": false, "layer": 2, "friction": 0.1, "bounciness": 0.2 } ] },
            { "id": "eyes3d", "name": "Eyes 3D", "components": [
              { "type": "Transform", "id": "eyes3d.t", "position": [60, 3, 0] },
              { "type": "Camera", "id": "eyes3d.c", "projection": "Perspective", "primary": false },
              { "type": "FirstPersonCamera", "id": "eyes3d.f", "target": "box3d", "eyeHeight": 1.4, "mouseSpeed": 2, "stickSpeed": 90, "maxLook": 60, "invertUp": true, "lockMouse": false, "showTarget": true } ] },
            { "id": "swing", "name": "Swing", "components": [
              { "type": "Transform", "id": "swing.t", "position": [20, 4, 0], "rotation": [0, 0, 30] },
              { "type": "Rigidbody2D", "id": "swing.rb", "canRotate": true, "angularVelocity": 45, "angularDamping": 0.2 },
              { "type": "BoxCollider2D", "id": "swing.col", "size": [2, 0.2] },
              { "type": "HingeJoint2D", "id": "swing.hinge", "connectedBody": null, "anchor": [-1, 0], "collideConnected": false, "breakForce": 0,
                "useMotor": true, "motorSpeed": 90, "maxMotorTorque": 50, "useLimits": true, "lowerAngle": -60, "upperAngle": 60 },
              { "type": "DistanceJoint2D", "id": "swing.rope", "connectedBody": "lift", "anchor": [1, 0], "connectedAnchor": [0, 0.25],
                "length": 0, "rope": true, "spring": 0, "damping": 0.5 } ] },
            { "id": "piston", "name": "Piston", "components": [
              { "type": "Transform", "id": "piston.t", "position": [24, 2, 0] },
              { "type": "Rigidbody2D", "id": "piston.rb" },
              { "type": "BoxCollider2D", "id": "piston.col", "size": [0.5, 0.5] },
              { "type": "SliderJoint2D", "id": "piston.slide", "angle": 90, "useLimits": true, "lowerLimit": -1, "upperLimit": 1,
                "useMotor": true, "motorSpeed": 0.5, "maxMotorForce": 40 },
              { "type": "FixedJoint2D", "id": "piston.glue", "connectedBody": "swing", "breakForce": 500, "spring": 2, "damping": 0.3 } ] },
            { "id": "pill", "name": "Pill", "components": [
              { "type": "Transform", "id": "pill.t", "position": [28, 3, 0], "rotation": [0, 0, 15] },
              { "type": "Rigidbody2D", "id": "pill.rb", "canRotate": true },
              { "type": "CapsuleCollider2D", "id": "pill.col", "size": [0.6, 1.4], "offset": [0, 0.1], "friction": 0.4, "bounciness": 0.1 } ] },
            { "id": "rock", "name": "Rock", "components": [
              { "type": "Transform", "id": "rock.t", "position": [28, 0, 0] },
              { "type": "PolygonCollider2D", "id": "rock.col", "points": [[-2, -0.5], [2, -0.5], [2, 0], [0, 0], [0, 1], [-2, 1]], "layer": 3 } ] },
            { "id": "ledge", "name": "Ledge", "components": [
              { "type": "Transform", "id": "ledge.t", "position": [32, 2, 0] },
              { "type": "BoxCollider2D", "id": "ledge.col", "size": [3, 0.3], "oneWay": true } ] },
            { "id": "menu", "name": "Menu", "components": [
              { "type": "Transform", "id": "menu.t", "position": [-0.3, 0.3, 0] },
              { "type": "UiPanel", "id": "menu.u", "color": "#10172280", "cornerRadius": 0.2, "borderWidth": 0.05, "borderColor": "#35C9BD", "image": null,
                "anchor": "BottomRight", "size": [6, 5], "stretch": "Height", "margin": 0.4, "layer": 2, "visible": true, "enabled": true } ] },
            { "id": "menu-title", "name": "Title", "parent": "menu", "components": [
              { "type": "Transform", "id": "title.t" },
              { "type": "UiLabel", "id": "title.u", "text": "Lab {n}", "textSize": 0.6, "textColor": "#EDF2F5", "align": "Left", "anchor": "Top", "size": [4, 1] } ] },
            { "id": "menu-icon", "name": "Icon", "parent": "menu", "components": [
              { "type": "Transform", "id": "icon.t" },
              { "type": "UiImage", "id": "icon.u", "image": "tex-player", "frame": 0, "color": "#FFFFFF", "anchor": "TopLeft", "size": [1, 1] } ] },
            { "id": "menu-play", "name": "Play", "parent": "menu", "components": [
              { "type": "Transform", "id": "play.t", "position": [0, 1, 0] },
              { "type": "UiButton", "id": "play.u", "text": "Play", "size": [3, 0.8], "enabled": false } ] },
            { "id": "menu-bar", "name": "Health", "parent": "menu", "components": [
              { "type": "Transform", "id": "bar.t" },
              { "type": "UiBar", "id": "bar.u", "value": 20, "max": 80, "lowPercent": 30, "direction": "Up", "showText": "ValueAndMax", "variable": "health", "size": [0.5, 2] } ] },
            { "id": "menu-volume", "name": "Volume", "parent": "menu", "components": [
              { "type": "Transform", "id": "volume.t", "position": [0, -1, 0] },
              { "type": "UiSlider", "id": "volume.u", "min": -5, "max": 5, "step": 0.5, "value": 2.5, "stretch": "Width", "margin": 0.5 } ] },
            { "id": "menu-name", "name": "Player Name", "parent": "menu", "components": [
              { "type": "Transform", "id": "name.t", "position": [0, -2, 0] },
              { "type": "UiTextBox", "id": "name.u", "text": "Igor", "hint": "Your name", "maxLength": 12 } ] },
            { "id": "bag", "name": "Bag", "components": [
              { "type": "Transform", "id": "bag.t" },
              { "type": "UiGrid", "id": "bag.u", "columns": 4, "rows": 2, "gap": 0.1, "list": "items", "anchor": "Left", "size": [4, 2] } ] },
            { "id": "talk", "name": "Talk", "components": [
              { "type": "Transform", "id": "talk.t" },
              { "type": "UiDialogue", "id": "talk.u", "speaker": "Igor", "text": "Yes, master.", "lettersPerSecond": 20, "hideAtStart": false } ] },
            { "id": "radio", "name": "Radio", "components": [
              { "type": "Transform", "id": "radio.t", "position": [2, 1, 0] },
              { "type": "AudioSource", "id": "radio.s", "clip": null, "volume": 0.5, "pitch": 1.5, "loop": true, "playOnStart": false, "spatial": true, "maxDistance": 12 },
              { "type": "AudioListener", "id": "radio.l", "masterVolume": 0.8 } ] }
          ]
        }
        """;

    private static void AddFire(string root)
    {
        File.WriteAllText(Path.Combine(root, "Effects", "Fire.effect.json"), """{ "formatVersion": 1, "id": "fx-fire", "name": "Fire" }""");
        File.WriteAllBytes(Path.Combine(root, "Assets", "Bot.glb"), RobotModel.Glb());
        File.WriteAllText(Path.Combine(root, "Assets", "Bot.glb.meta"), """{ "formatVersion": 1, "id": "model-bot", "type": "Model" }""");
    }

    [Fact]
    public void SceneUsingEveryComponent_RoundTrips_Validates_AndRuns()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        AddFire(p.RootPath);
        p.Assets.Refresh(new IssueList(), createMissingMeta: false);
        AddRunAnimation(p.RootPath);
        File.WriteAllText(Path.Combine(p.RootPath, "Scenes", "Play.scene.json"), EverythingScene);

        // 1. Loads without a single issue and really contains every registered component type.
        var serializer = new SceneSerializer();
        var issues = new IssueList();
        var scene = serializer.Deserialize(EverythingScene, issues);
        Assert.True(scene is not null && issues.Items.Count == 0, string.Join("\n", issues.Items));
        var used = scene!.Objects.SelectMany(o => o.Components).Select(c => c.TypeName).ToHashSet();
        foreach (var d in ComponentRegistry.CreateWithBuiltIns().All)
            Assert.True(used.Contains(d.Name), $"Add the new component '{d.Name}' to EverythingScene so its round trip is covered.");

        // 2. Round trip: values survive, and the canonical form is stable.
        var text1 = serializer.Serialize(scene);
        var issues2 = new IssueList();
        var scene2 = serializer.Deserialize(text1, issues2);
        Assert.True(scene2 is not null && issues2.Items.Count == 0, string.Join("\n", issues2.Items));
        Assert.Equal(text1, serializer.Serialize(scene2!));

        var controller = scene2!.Find("player")!.GetComponent<PlatformerController2D>()!;
        Assert.Equal((7f, 11f, 1, "player-run"), (controller.MoveSpeed, controller.JumpVelocity, controller.AirJumps, controller.RunClip.Id));
        var map = scene2.Find("tiles")!.GetComponent<Tilemap>()!;
        Assert.Equal((4, 2, 7, 3), (map.Columns, map.Rows, map.GetTile(3, 1), map.CollisionLayer));
        Assert.Equal([0, 1, 2, 3], map.SolidTiles);
        var follow = scene2.Find("camera")!.GetComponent<CameraFollow2D>()!;
        Assert.Equal(("player", new Vector2(0, 1.5f), true, new Vector2(30, 12)), (follow.Target.Id, follow.Offset, follow.UseBounds, follow.BoundsMax));
        var emitter = scene2.Find("coin")!.GetComponent<ParticleEmitter2D>()!;
        Assert.Equal((8f, 4, 64, 7), (emitter.EmissionRate, emitter.Burst, emitter.MaxParticles, emitter.Seed));
        Assert.Equal(new Vector2(0, -2), emitter.Gravity);
        Assert.Equal(BodyType2D.Kinematic, scene2.Find("lift")!.GetComponent<Rigidbody2D>()!.BodyType);
        Assert.Equal(new Vector2(0, 3), scene2.Find("lift")!.GetComponent<MovingPlatform2D>()!.Travel);
        Assert.Equal(new Vector2(0.2f, 0.9f), scene2.Find("sky")!.GetComponent<Parallax2D>()!.ScrollFactor);
        Assert.Equal(1.5f, scene2.Find("player")!.GetComponent<SpriteAnimator>()!.Speed);
        Assert.Equal(4f, scene2.Find("drone")!.GetComponent<TopDownController2D>()!.Speed);

        // 3. The whole project validates: no errors and no warnings from any subsystem hook.
        var report = ProjectValidator.Validate(p.RootPath);
        var problems = report.Issues.Where(i => i.Severity != IssueSeverity.Info).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.Equal(2, report.SceneCount);

        // 4. And it runs: every component's lifecycle executes for two seconds without logging an error.
        var errors = new List<string>();
        // The log is process-wide and other tests (running in parallel) log errors on purpose: only count this thread's.
        var thread = Environment.CurrentManagedThreadId;
        void Sink(Debugging.LogEntry e)
        {
            if (e.Level == Debugging.LogLevel.Error && Environment.CurrentManagedThreadId == thread) lock (errors) errors.Add(e.ToString());
        }
        Debugging.Log.Logged += Sink;
        try
        {
            using var game = Phase2Game.Start(EverythingScene, "Right@30-60; Space@40-45", root => { AddRunAnimation(root); AddFire(root); });
            game.Run(120);
            Assert.True(game.Get<ParticleSystem2D>("coin").AliveCount > 0);
            Assert.True(game.Get<ParticleEmitter2D>("coin").AliveCount > 0);
            Assert.True(game.Pos("lift").Y > 2.5f);
            Assert.True(game.Pos("player").X > 1f);
            Assert.True(float.IsFinite(game.Pos("camera").X) && float.IsFinite(game.Pos("sky").X));
        }
        finally { Debugging.Log.Logged -= Sink; }
        lock (errors) Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Fact]
    public void Validator_CallsEverySubsystemHook_WithFileAndJsonPath_AndNeverWrites()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        AnimationTestData.WriteSheet(p.RootPath);
        File.WriteAllBytes(Path.Combine(p.RootPath, "Assets", "loose.png"), AnimationTestData.Png(8, 8)); // no .meta: must not get one
        tmp.File("Game/Animations/run.anim.json", AnimationTestData.Clip("player-run", "tex-player", "[0, 99]"));
        tmp.File("Game/Settings/input.json", """{ "formatVersion": 1, "actions": { "Jump": { "keys": ["Spacebar"] } }, "axes": {} }""");
        tmp.File("Game/Scenes/Bad.scene.json", """
            {
              "formatVersion": 1, "id": "bad", "name": "Bad",
              "objects": [
                { "id": "a", "components": [
                  { "type": "Transform" },
                  { "type": "Rigidbody2D" },
                  { "type": "BoxCollider2D", "size": [0, 1] },
                  { "type": "SpriteAnimator", "clip": "player-run" } ] },
                { "id": "b", "components": [
                  { "type": "Transform" },
                  { "type": "Tilemap", "columns": 0, "tiles": [0, 1] },
                  { "type": "ParticleEmitter2D", "texture": "tex-player", "frame": 500 },
                  { "type": "PlatformerController2D" } ] }
              ]
            }
            """);

        var before = Snapshot(p.RootPath);
        var report = ProjectValidator.Validate(p.RootPath);
        Assert.Equal(before, Snapshot(p.RootPath)); // read-only: no .meta created, nothing touched
        Assert.False(report.IsValid);

        void Expect(string code, string file, string path)
        {
            var matches = report.Issues.Where(i => i.Code == code).ToList();
            Assert.True(matches.Count > 0, $"Expected {code}. Got:\n{string.Join("\n", report.Issues)}");
            Assert.Contains(matches, i => i.File == file && i.JsonPath == path);
            Assert.All(matches, i => Assert.False(string.IsNullOrWhiteSpace(i.Hint), $"{code} needs a fix hint."));
        }

        Expect(InputIssueCodes.UnknownKey, "Settings/input.json", "actions.Jump.keys[0]");
        Expect(Physics2DIssueCodes.InvalidBoxSize, "Scenes/Bad.scene.json", "objects[0].components[2].size");
        Expect(AnimationIssueCodes.AnimatorWithoutRenderer, "Scenes/Bad.scene.json", "objects[0].components[3]");
        Expect(AnimationIssueCodes.FrameOutOfRange, "Animations/run.anim.json", "frames[1]");
        Expect(TilemapIssueCodes.InvalidColumns, "Scenes/Bad.scene.json", "objects[1].components[1].columns");
        Expect(TilemapIssueCodes.ParticleFrameOutOfRange, "Scenes/Bad.scene.json", "objects[1].components[2].frame");
        Expect(GameplayIssueCodes.PlatformerMissingRigidbody, "Scenes/Bad.scene.json", "objects[1].components[3]");

        // Every issue of the whole report names its file.
        Assert.All(report.Issues, i => Assert.False(string.IsNullOrEmpty(i.File), $"Issue without a file: {i}"));

        // The same errors stop 'run' and are printed through the CLI.
        var output = new StringWriter();
        Assert.Equal(ExitCodes.ValidationFailed, CommandLine.Execute(["validate", p.RootPath], output, new StringWriter()));
        foreach (var code in new[] { "TS1501", "TS1552", "TS1610", "TS1651", "TS1675" }) Assert.Contains(code, output.ToString());
        Assert.Equal(before, Snapshot(p.RootPath));
    }

    [Fact]
    public void UnsavedEditorScene_GetsTheSameSubsystemChecks()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var playFile = Path.Combine(p.InternalPath, "play", "x.scene.json");
        Directory.CreateDirectory(Path.GetDirectoryName(playFile)!);
        File.WriteAllText(playFile, """
            { "formatVersion": 1, "id": "x", "name": "X", "objects": [
              { "id": "a", "components": [ { "type": "Transform" }, { "type": "BoxCollider2D", "size": [-1, 1] } ] } ] }
            """);
        var issues = new IssueList();
        Assert.Null(GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath, SceneFile = playFile }, issues));
        var issue = Assertions.HasIssue(issues.Items, Physics2DIssueCodes.InvalidBoxSize);
        Assert.Equal("x.scene.json", issue.File);
        Assert.Equal("objects[0].components[1].size", issue.JsonPath);
    }

    [Fact]
    public void ExampleProject_Validates_AndIsPlayable()
    {
        var example = Path.Combine(Assertions.RepoRoot(), "examples", "HelloTessera");
        var report = ProjectValidator.Validate(example);
        // Builds/ only holds a .gitkeep, which a source mirror may drop; everything else must be clean.
        var problems = report.Issues.Where(i => i.Severity != IssueSeverity.Info && !(i.Code == IssueCodes.MissingFolder && i.Message.Contains("Builds"))).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));

        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = example, InputScript = "Right@30-120; Space@60-80" }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        var state = new InputState();
        var runner = new SceneRunner(game!.Scene, GameLauncher.CreateServices(game.Project, game.Scene, state));
        var script = SimulatedInputScript.Parse("Right@30-120; Space@60-80");
        var player = game.Scene.Find("player")!;
        var body = player.GetComponent<Rigidbody2D>()!;
        float startX = 0, maxY = float.MinValue;
        for (int frame = 0; frame < 200; frame++)
        {
            script.Apply(state, frame);
            runner.Update(game.Project.Settings.Physics.FixedTimestep);
            state.NextFrame();
            if (frame == 29) { startX = player.Transform!.Position.X; Assert.True(body.IsGrounded, "The example player should stand on the ground."); }
            maxY = MathF.Max(maxY, player.Transform!.Position.Y);
        }
        runner.Shutdown();
        Assert.True(player.Transform!.Position.X > startX + 3f, "Holding Right moves the example player.");
        Assert.True(maxY > player.Transform.Position.Y + 1f, "Space makes the example player jump.");
        Assert.True(body.IsGrounded);
    }

    /// <summary>Relative path, size and last write time of every file under <paramref name="root"/>.</summary>
    private static string Snapshot(string root) =>
        string.Join("\n", Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => File.Exists(f)
                ? $"{Path.GetRelativePath(root, f)}|{new FileInfo(f).Length}|{File.GetLastWriteTimeUtc(f).Ticks}"
                : Path.GetRelativePath(root, f) + "/"));
}
