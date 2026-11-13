using System.Numerics;
using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>Regression tests for defects found in the Phase 2 code review.</summary>
public class ReviewFixesTests
{
    // ---- Untrusted data ----------------------------------------------------------------------------------------

    [Fact]
    public void DuplicateJsonKeys_AreValidationErrors_NotCrashes()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        tmp.File("Game/Settings/input.json", """{ "formatVersion": 1, "actions": { "Jump": { "keys": ["Space"] }, "Jump": { "keys": ["Z"] } }, "axes": {} }""");
        tmp.File("Game/Assets/sheet.png", "x");
        tmp.File("Game/Assets/sheet.png.meta", """{ "formatVersion": 1, "id": "sheet", "type": "Texture", "slice": { "width": 8, "width": 8, "height": 8 } }""");

        var report = ProjectValidator.Validate(p.RootPath); // must not throw
        var dups = report.Issues.Where(i => i.Code == IssueCodes.DuplicateProperty).ToList();
        Assert.Contains(dups, i => i.File == "Settings/input.json");
        Assert.Contains(dups, i => i.File == "Assets/sheet.png.meta");
        Assert.All(dups, i => Assert.False(string.IsNullOrEmpty(i.Hint)));
    }

    [Fact]
    public void JsonPaths_PointAtTheFileEntry_EvenWhenTheLoaderSkippedOne()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        tmp.File("Game/Scenes/Main.scene.json", $$"""
            { "formatVersion": 1, "id": "{{p.Settings.StartupScene}}", "name": "Main", "objects": [
              { "id": "map", "components": [ { "type": "Transform" }, { "type": "Bogus" }, { "type": "Tilemap", "columns": 0, "tiles": [0] } ] } ] }
            """);
        var issues = ProjectValidator.Validate(p.RootPath).Issues;
        Assert.Contains(issues, i => i.Code == IssueCodes.UnknownComponent && i.JsonPath == "objects[0].components[1].type");
        var columns = Assert.Single(issues, i => i.Code == Tilemaps.TilemapIssueCodes.InvalidColumns);
        Assert.StartsWith("objects[0].components[2]", columns.JsonPath);
    }

    [Fact]
    public void GravityThatOverflowsFloat_IsRejected()
    {
        var issues = new IssueList();
        ProjectSettings.Deserialize("""{ "formatVersion": 1, "id": "p", "name": "P", "physics": { "gravity": [0, -1e39] } }""", issues);
        var issue = Assertions.HasIssue(issues.Items, IssueCodes.ValueOutOfRange);
        Assert.Equal("physics.gravity", issue.JsonPath);
    }

    [Fact]
    public void MetaFile_CannotClaimToBeAnAnimationClip()
    {
        var issues = new IssueList();
        AssetMeta.Deserialize("""{ "formatVersion": 1, "id": "run", "type": "AnimationClip" }""", issues);
        Assertions.HasIssue(issues.Items, IssueCodes.InvalidValue);
    }

    [Fact]
    public void HugeSpriteSheetHeader_DoesNotOverflowFrameCount()
    {
        var meta = new AssetMeta { Type = AssetType.Texture, SliceWidth = 1, SliceHeight = 1 };
        Assert.Equal(int.MaxValue, SpriteSheet.FrameCount(meta, 65535, 65535));
        Assert.Equal(new PixelRect(5, 0, 1, 1), SpriteSheet.GetFrameRect(meta, 65535, 65535, 5));
    }

    // ---- Runtime -----------------------------------------------------------------------------------------------

    private sealed class LifecycleLog : Component
    {
        public readonly List<string> Calls = new();
        public override void OnStart() => Calls.Add("start");
        public override void OnFixedUpdate(float dt) => Calls.Add("fixed");
        public override void OnUpdate(float dt) => Calls.Add("update");
    }

    private sealed class Activator : Component
    {
        public GameObject? Target;
        public override void OnFixedUpdate(float dt) { if (Target is { Active: false }) Target.Active = true; }
    }

    [Fact]
    public void ComponentActivatedDuringAFixedStep_StartsBeforeItsFirstFixedUpdate()
    {
        var scene = new Scene();
        var later = scene.CreateObject("Later");
        later.Active = false;
        var log = new LifecycleLog();
        later.AddComponentUnchecked(log);
        var trigger = scene.CreateObject("Trigger");
        trigger.AddComponentUnchecked(new Activator { Target = later });

        var runner = new SceneRunner(scene);
        runner.Update(2f / 60f); // two fixed steps in one frame: activation happens in the first
        Assert.Equal("start", log.Calls[0]);
        Assert.Contains("fixed", log.Calls);
    }

    [Fact]
    public void SimulatedInput_TwoEntriesOnOneAxis_DoNotDependOnScriptOrder()
    {
        foreach (var text in new[] { "GamepadLeftX=1@31-60; GamepadLeftX=-1@0-30", "GamepadLeftX=-1@0-30; GamepadLeftX=1@31-60" })
        {
            var script = SimulatedInputScript.Parse(text);
            var state = new InputState();
            for (long f = 0; f <= 35; f++) { script.Apply(state, f); if (f < 35) state.NextFrame(); }
            Assert.Equal(1f, state.GetGamepadAxis(GamepadAxis.LeftX), 3);
        }

        // Overlap: the later-started range wins while both are held; the earlier one ending does not zero the axis.
        var overlap = SimulatedInputScript.Parse("GamepadLeftX=-1@0-30; GamepadLeftX=1@20-50");
        var s2 = new InputState();
        for (long f = 0; f <= 40; f++) { overlap.Apply(s2, f); if (f < 40) s2.NextFrame(); }
        Assert.Equal(1f, s2.GetGamepadAxis(GamepadAxis.LeftX), 3);
    }

    // ---- Physics -----------------------------------------------------------------------------------------------

    [Fact]
    public void TriggerOnAChildOfABody_DetectsStaticTriggers()
    {
        var scene = new Scene();
        var player = Phys.Box(scene, "Player", new Vector2(0, 5), Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(player).GravityScale = 0;
        var sensor = Phys.Box(scene, "Sensor", Vector2.Zero, new Vector2(3, 3), trigger: true, parent: player.Id);
        var rec = new Physics2DRecorder();
        sensor.AddComponentUnchecked(rec);
        Phys.Box(scene, "Spike", new Vector2(1.2f, 5), Vector2.One, trigger: true);

        var world = new PhysicsWorld2D(scene, Phys.G);
        Phys.Run(world, 3);
        Assert.Equal(1, rec.Count("TriggerEnter:Spike"));
    }

    [Fact]
    public void FastBody_StillHitsAThinTrigger()
    {
        var scene = new Scene();
        var bullet = Phys.Box(scene, "Bullet", new Vector2(-5, 0), new Vector2(0.5f, 0.5f), BodyType2D.Dynamic);
        Phys.Rb(bullet).GravityScale = 0;
        Phys.Rb(bullet).Velocity = new Vector2(120, 0); // 2 units per step: jumps right over the coin
        var rec = new Physics2DRecorder();
        bullet.AddComponentUnchecked(rec);
        Phys.Box(scene, "Coin", Vector2.Zero, new Vector2(0.5f, 0.5f), trigger: true);

        var world = new PhysicsWorld2D(scene, Phys.G);
        Phys.Run(world, 10);
        Assert.True(Phys.Pos(bullet).X > 5);
        Assert.Equal(1, rec.Count("TriggerEnter:Coin"));
    }

    [Fact]
    public void ContinuousBody_DoesNotTunnelThroughDynamicBody()
    {
        var scene = new Scene();
        var bullet = Phys.Box(scene, "Bullet", new Vector2(-5, 0), new Vector2(0.2f, 0.2f), BodyType2D.Dynamic);
        Phys.Rb(bullet).GravityScale = 0;
        Phys.Rb(bullet).Continuous = true;
        Phys.Rb(bullet).Velocity = new Vector2(600, 0); // 10 units per step
        var rec = new Physics2DRecorder();
        bullet.AddComponentUnchecked(rec);
        var target = Phys.Box(scene, "Target", Vector2.Zero, Vector2.One, BodyType2D.Dynamic);
        Phys.Rb(target).GravityScale = 0;

        var world = new PhysicsWorld2D(scene, Phys.G);
        Phys.Run(world, 3);
        Assert.Equal(1, rec.Count("CollisionEnter:Target"));
        Assert.True(Phys.Rb(target).Velocity.X > 0, "the target should be pushed by the impact");
        Assert.True(Phys.Pos(bullet).X < Phys.Pos(target).X + 1, "the bullet must not end up beyond the target");
    }
}
