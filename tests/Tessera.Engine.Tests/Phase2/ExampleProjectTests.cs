using System.Numerics;
using Tessera.Animation;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Input;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Tilemaps;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>
/// The example projects under <c>examples/</c> are the reference for how hand-written (AI-written) projects look, so
/// they must stay valid and playable. PlatformerDemo is simulated headless exactly like the window host runs it:
/// <see cref="GameLauncher.Prepare"/>, <see cref="GameLauncher.CreateServices"/> (real <see cref="ActionInput"/> over
/// an <see cref="InputState"/>, real <see cref="PhysicsWorld2D"/>, animation library), then per frame: input script,
/// <see cref="SceneRunner.Update"/>, <see cref="InputState.NextFrame"/>.
/// </summary>
public class ExampleProjectTests
{
    /// <summary>Half the player's collider height plus its offset: the player's y when standing on a surface at y = 0.</summary>
    private const float StandingHeight = 0.75f;

    /// <summary>The script documented in the example's README: run right, jump over the crate onto the first step.</summary>
    private const string RunAndJump = "Right@20-110; Space@52-70";

    public ExampleProjectTests()
    {
        // Animation clips are indexed into the asset database by an indexer that is registered when the component
        // registry is first created. Create it before opening a project so the tests do not depend on test order.
        _ = ComponentRegistry.Default;
    }

    private static string ExamplePath(string name) => Path.Combine(Assertions.RepoRoot(), "examples", name);

    [Fact]
    public void ParticleEffects_IsValid_AndItsBlocksStartEffects()
    {
        var report = ProjectValidator.Validate(ExamplePath("ParticleEffects"));
        Assert.True(report.Issues.All(i => i.Severity == IssueSeverity.Info), string.Join("\n", report.Issues));

        using var game = new ExampleGame("ParticleEffects", "Space@30-32");
        game.Run(29);
        int before = game.Scene.Objects.Count;
        Assert.True(game.Scene.Find("campfire")!.GetComponent<ParticleSystem2D>()!.AliveCount > 10);
        game.Run(10);
        Assert.True(game.Scene.Objects.Count > before, "Space did not show the explosion.");
    }

    /// <summary>A headless run of an example project.</summary>
    private sealed class ExampleGame : IDisposable
    {
        public ExampleGame(string exampleName, string? script = null)
        {
            var issues = new IssueList();
            var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = ExamplePath(exampleName), InputScript = script }, issues);
            Assert.True(game is not null, $"{exampleName} did not start:\n" + string.Join("\n", issues.Items));
            Scene = game!.Scene;
            Script = script is null ? null : SimulatedInputScript.Parse(script);
            Runner = new SceneRunner(Scene, GameLauncher.CreateServices(game.Project, Scene, State));
            Dt = game.Project.Settings.Physics.FixedTimestep;
        }

        public Scene Scene { get; }
        public InputState State { get; } = new();
        public SimulatedInputScript? Script { get; }
        public SceneRunner Runner { get; }
        public float Dt { get; }
        public long Frame { get; private set; }

        public GameObject Obj(string id) => Scene.Find(id) ?? throw new InvalidOperationException($"No object '{id}'.");
        public Vector3 Pos(string id) => Obj(id).Transform!.Position;
        public T Get<T>(string id) where T : Component => Obj(id).GetComponent<T>() ?? throw new InvalidOperationException($"'{id}' has no {typeof(T).Name}.");

        /// <summary>Runs whole frames with the deterministic step (one fixed physics step per frame).</summary>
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

        public void Dispose() => Runner.Shutdown();
    }

    // ---- Validation ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("HelloTessera")]
    [InlineData("Hello3D")]
    [InlineData("CrystalYard")]
    [InlineData("PlatformerDemo")]
    public void Example_Validates_WithZeroErrorsAndZeroWarnings(string name)
    {
        var report = ProjectValidator.Validate(ExamplePath(name));
        // Builds/ only holds a .gitkeep; source mirrors (tools/check.ps1) leave the folder out. Nothing else is excused.
        var issues = report.Issues.Where(i => !(i.Code == IssueCodes.MissingFolder && i.Message.Contains("Builds"))).ToList();
        var errors = issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        var warnings = issues.Where(i => i.Severity == IssueSeverity.Warning).ToList();
        Assert.True(errors.Count == 0, $"{name} has errors:\n" + string.Join("\n", errors));
        Assert.True(warnings.Count == 0, $"{name} has warnings:\n" + string.Join("\n", warnings));
        Assert.True(report.IsValid);
        Assert.True(report.SceneCount >= 1 && report.ObjectCount >= 1 && report.AssetCount >= 1,
            $"{name}: {report.SceneCount} scenes, {report.ObjectCount} objects, {report.AssetCount} assets");
    }

    [Fact]
    public void PlatformerDemo_IsBuiltFromTheBuiltInComponents()
    {
        using var game = new ExampleGame("PlatformerDemo");
        var objects = game.Scene.Objects;

        // Level: one solid tilemap whose decoration tiles are walk-through.
        var map = game.Get<Tilemap>("terrain");
        Assert.Equal(64, map.Columns);
        Assert.Equal(64 * 12, map.Tiles.Length);
        Assert.True(map.Solid);
        Assert.DoesNotContain(8, map.SolidTiles);
        Assert.Contains(0, map.SolidTiles);

        // Player: animated sprite sheet + physics + controller with all four clips.
        var controller = game.Get<PlatformerController2D>("player");
        var library = game.Runner.Services.Get<AnimationLibrary>();
        Assert.NotNull(library);
        foreach (var clip in new[] { controller.IdleClip.Id, controller.RunClip.Id, controller.JumpClip.Id, controller.FallClip.Id })
            Assert.True(library!.Get(clip) is not null, $"Clip '{clip}' is missing from Animations/.");
        Assert.Equal(BodyType2D.Dynamic, game.Get<Rigidbody2D>("player").BodyType);
        Assert.NotNull(game.Obj("player").GetComponent<SpriteAnimator>());

        // Camera with follow + bounds, parallax layers, moving platforms, ambience particles, triggers, pushable crates.
        var follow = game.Get<CameraFollow2D>("main-camera");
        Assert.True(follow.UseBounds);
        Assert.Equal("player", follow.Target.Id);
        Assert.True(objects.Count(o => o.GetComponent<Parallax2D>() is not null) >= 3, "sky, mountains and hills are parallax layers");
        Assert.Equal(2, objects.Count(o => o.GetComponent<MovingPlatform2D>() is not null));
        Assert.All(objects.Where(o => o.GetComponent<MovingPlatform2D>() is not null),
            o => Assert.Equal(BodyType2D.Kinematic, o.GetComponent<Rigidbody2D>()!.BodyType));
        Assert.True(objects.Count(o => o.GetComponent<ParticleEmitter2D>() is not null) >= 2);
        Assert.True(objects.Count(o => o.Tag == "Pickup" && o.GetComponent<CircleCollider2D>() is { IsTrigger: true }) >= 10);
        Assert.Equal(2, objects.Count(o => o.Tag == "Pushable" && o.GetComponent<Rigidbody2D>() is { BodyType: BodyType2D.Dynamic }));
    }

    // ---- Headless play -------------------------------------------------------------------------------------------

    [Fact]
    public void PlatformerDemo_AtRest_EverythingStandsOnTheTiles_AndTheWorldIsAlive()
    {
        using var game = new ExampleGame("PlatformerDemo");
        var raftStart = game.Pos("raft");
        var liftStart = game.Pos("lift");
        var crate1Start = game.Pos("crate-1");
        int seedFrames = 0, lastSeedFrame = -1;
        float minPlayerY = float.MaxValue;
        game.Run(300, () =>
        {
            minPlayerY = MathF.Min(minPlayerY, game.Pos("player").Y);
            int f = game.Get<SpriteRenderer>("seed-01").Frame;
            if (f != lastSeedFrame) { seedFrames++; lastSeedFrame = f; }
        });

        // The player and the crates rest on the ground surface (y = 0), not inside or below it.
        Assert.InRange(game.Pos("player").Y, StandingHeight - 0.01f, StandingHeight + 0.02f);
        Assert.InRange(minPlayerY, StandingHeight - 0.01f, StandingHeight + 0.02f);
        Assert.Equal(3f, game.Pos("player").X, 3);
        Assert.True(game.Get<Rigidbody2D>("player").IsGrounded);
        Assert.Equal(PlatformerState.Idle, game.Get<PlatformerController2D>("player").State);
        Assert.Equal("wick-idle", game.Get<SpriteAnimator>("player").CurrentClipId);
        foreach (var crate in new[] { "crate-1", "crate-2" })
        {
            Assert.InRange(game.Pos(crate).Y, 0.49f, 0.52f);
            Assert.True(game.Get<Rigidbody2D>(crate).IsGrounded, $"{crate} should rest on the tiles");
        }
        Assert.Equal(crate1Start.X, game.Pos("crate-1").X, 3);

        // The raft only moves sideways, the lift only up and down; both stay inside their travel.
        Assert.Equal(raftStart.Y, game.Pos("raft").Y, 4);
        Assert.InRange(game.Pos("raft").X, raftStart.X - 0.01f, raftStart.X + 5.01f);
        Assert.Equal(liftStart.X, game.Pos("lift").X, 4);
        Assert.InRange(game.Pos("lift").Y, liftStart.Y - 0.01f, liftStart.Y + 2.51f);
        Assert.True(MathF.Abs(game.Pos("raft").X - raftStart.X) > 0.5f || MathF.Abs(game.Pos("lift").Y - liftStart.Y) > 0.5f,
            "after 5 s at least one platform is away from its start");

        // Ambience: particles are alive and the pickups animate through their sprite-sheet frames.
        Assert.True(game.Get<ParticleEmitter2D>("fireflies-meadow").AliveCount > 0);
        Assert.True(game.Get<ParticleEmitter2D>("spores-hollow").AliveCount > 0);
        Assert.True(seedFrames >= 4, $"the seed clip should cycle, saw {seedFrames} frame changes");

        // The camera sits at the left edge of its bounds: half the 20-unit view from x = 0.
        Assert.Equal(10f, game.Pos("main-camera").X, 2);
    }

    [Fact]
    public void PlatformerDemo_RunningRightAndJumping_MovesThePlayer_WhoNeverFallsThroughTheGround()
    {
        using var game = new ExampleGame("PlatformerDemo", RunAndJump);
        var body = game.Get<Rigidbody2D>("player");
        var controller = game.Get<PlatformerController2D>("player");
        var animator = game.Get<SpriteAnimator>("player");

        game.Run(20);
        float startX = game.Pos("player").X;
        Assert.True(body.IsGrounded, "the player starts standing on the tiles");

        float minY = float.MaxValue, maxY = float.MinValue, lastX = startX;
        bool movedBackwards = false;
        var states = new HashSet<PlatformerState>();
        var clips = new HashSet<string?>();
        game.Run(220, () =>
        {
            var p = game.Pos("player");
            minY = MathF.Min(minY, p.Y);
            maxY = MathF.Max(maxY, p.Y);
            movedBackwards |= p.X < lastX - 0.001f;
            lastX = p.X;
            states.Add(controller.State);
            clips.Add(animator.CurrentClipId);
        });

        var end = game.Pos("player");
        Assert.True(end.X > startX + 6f, $"holding Right for 1.5 s should move the player well to the right: {startX} -> {end.X}");
        Assert.False(movedBackwards, "the player never moves left while Right is held or after it is released");
        // Everything left of the hollow (x < 22) has its lowest walkable surface at y = 0.
        Assert.True(end.X < 21f, $"the script stops before the hollow, x = {end.X}");
        Assert.True(minY >= StandingHeight - 0.01f, $"the player sank into the ground: lowest y = {minY}");
        Assert.True(maxY > StandingHeight + 2f, $"Space should make the player jump, highest y = {maxY}");
        Assert.True(body.IsGrounded, "the player has landed again at the end");
        Assert.Equal(1, controller.Facing);

        Assert.Superset(new HashSet<PlatformerState> { PlatformerState.Run, PlatformerState.Jump, PlatformerState.Fall, PlatformerState.Idle }, states);
        Assert.Superset(new HashSet<string?> { "wick-run", "wick-jump", "wick-fall", "wick-idle" }, clips);
        Assert.Equal("wick-idle", animator.CurrentClipId);

        // The camera followed the player but stayed inside the level bounds (x 0..64, view 20 wide).
        Assert.InRange(game.Pos("main-camera").X, 10f, 54f);
        Assert.True(game.Pos("main-camera").X > 10.5f, "the camera follows the player to the right");
    }

    [Fact]
    public void PlatformerDemo_WalkingIntoACrate_PushesIt()
    {
        using var game = new ExampleGame("PlatformerDemo", "Right@20-80");
        float crateStart = game.Pos("crate-1").X;
        float minCrateY = float.MaxValue;
        game.Run(140, () => minCrateY = MathF.Min(minCrateY, game.Pos("crate-1").Y));

        float crateX = game.Pos("crate-1").X;
        Assert.True(crateX > crateStart + 0.5f, $"the crate should have been pushed right: {crateStart} -> {crateX}");
        Assert.True(crateX <= 10.51f, $"the crate stops at the first step (x = 11), center = {crateX}");
        Assert.True(minCrateY >= 0.49f, $"the crate sank into the ground: lowest y = {minCrateY}");
        Assert.True(game.Pos("player").X < crateX - 0.8f, "the player stays behind the crate, not inside it");
        Assert.InRange(game.Pos("player").Y, StandingHeight - 0.01f, StandingHeight + 0.02f);
    }

    [Fact]
    public void PlatformerDemo_FallingIntoTheHollow_LandsOnItsFloor()
    {
        // Runs past the first steps and off the ledge at x = 22. The hollow's floor is at y = -2; nothing in the level
        // is lower, so wherever the player ends up it must never be below that floor.
        using var game = new ExampleGame("PlatformerDemo", "Right@20-400; Space@52-70,150-165");
        float minY = float.MaxValue;
        game.Run(480, () => minY = MathF.Min(minY, game.Pos("player").Y));

        var end = game.Pos("player");
        Assert.True(end.X > 22f, $"the player should have reached the hollow, x = {end.X}");
        Assert.True(minY >= -2f + StandingHeight - 0.01f, $"the player fell through the floor of the hollow: lowest y = {minY}");
        Assert.True(game.Get<Rigidbody2D>("player").IsGrounded, "the player stands on something at the end");
        Assert.InRange(game.Pos("main-camera").Y, -4f + 5.625f - 0.01f, 12f - 5.625f + 0.01f);
    }
}
