using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>Games with several scenes: real projects on disk, prepared like the player does it and run without a window.</summary>
public sealed class SceneChangeTests : IDisposable
{
    private const float Dt = 1f / 60;
    private readonly TempDir _tmp = new();
    private readonly GameProject _project;
    private readonly InputState _keys = new();

    public SceneChangeTests()
    {
        _project = ProjectCreator.Create(_tmp.Path, "Levels", "blank");
        foreach (var s in _project.Scenes.ToList()) File.Delete(_project.FullPath(s.RelativePath));
        _project.RefreshScenes(new IssueList());
    }

    public void Dispose() => _tmp.Dispose();

    private static BlockNode Block(string id, params (string Name, object Value)[] inputs)
    {
        var n = new BlockNode(id);
        foreach (var (name, value) in inputs)
            n.Inputs[name] = value switch
            {
                BlockNode b => new BlockArg(b),
                double d => new BlockArg(BlockValue.Number(d)),
                _ => new BlockArg(BlockValue.Text((string)value)),
            };
        return n;
    }

    private static BlockNode Key(string key) => Block("events.whenKeyPressed", ("key", key));

    private void Script(string id, (BlockNode Hat, BlockNode[] Body)[] stacks, params BlockVariable[] variables)
    {
        var doc = new BlockScriptDocument { Id = id, Name = id };
        doc.Variables.AddRange(variables);
        foreach (var (hat, body) in stacks)
        {
            var stack = new BlockStack { Event = hat };
            stack.Body.AddRange(body);
            doc.Scripts.Add(stack);
        }
        SafeFile.WriteAllText(_project.FullPath($"{BlockScriptDocument.Folder}/{id}{BlockScriptDocument.FileExtension}"), doc.Serialize());
    }

    private Scene AddScene(string name, string? script = null, Action<Scene>? more = null)
    {
        var scene = new Scene(name);
        scene.CreateObject("Main Camera").AddComponent(new Camera());
        var hero = scene.CreateObject("Hero");
        if (script is not null) hero.AddComponent(new VisualScript { Script = new AssetRef(script) });
        more?.Invoke(scene);
        _project.SaveScene(scene);
        return scene;
    }

    private GameSession Start(string? sceneFile = null, string? sceneId = null)
    {
        var issues = new IssueList();
        _project.Settings.StartupScene = _project.Scenes.First(s => s.Name == "Title").Id;
        _project.SaveSettings();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = _project.RootPath, SceneFile = sceneFile, SceneId = sceneId }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        return new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, _keys));
    }

    private void Step(GameSession g, int frames = 1)
    {
        for (int i = 0; i < frames; i++) { g.Update(Dt); _keys.NextFrame(); }
    }

    private void Tap(GameSession g, Input.Key key) { _keys.SetKey(key, true); Step(g); _keys.SetKey(key, false); Step(g); }

    private static double Var(GameSession g, string name) => g.Scene.Objects.First(o => o.Name == "Hero").GetComponent<VisualScript>()!.GetVariable(name).AsNumber();

    /// <summary>A title and two levels: Enter goes on, counting in a variable of every scope.</summary>
    private void ThreeScenes(double fade = 0)
    {
        BlockNode Go(string to) => fade > 0 ? Block("scene.changeFade", ("scene", to), ("seconds", fade)) : Block("scene.change", ("scene", to));
        BlockVariable[] vars =
        [
            new() { Name = "coins", Scope = VariableScope.Global, Default = BlockValue.Number(3) },
            new() { Name = "here", Scope = VariableScope.Scene, Default = BlockValue.Number(0) },
            new() { Name = "own", Scope = VariableScope.Object, Default = BlockValue.Number(0) },
        ];
        BlockNode[] Count() => [.. new[] { "coins", "here", "own" }.Select(v => Block("variables.change", ("variable", v), ("amount", 1.0)))];
        Script("title", [(Block("events.whenGameStarts"), Count()), (Key("Enter"), [Go("Level 1")])], vars);
        Script("level", [(Block("events.whenGameStarts"), Count()), (Key("Enter"), [Go("Title")]), (Key("R"), [Block("scene.restart")]), (Key("Q"), [Block("scene.closeGame")]),
            (Key("X"), [..Count(), Go("Nowhere")])], vars);
        AddScene("Title", "title");
        AddScene("Level 1", "level");
    }

    [Fact]
    public void ABlockStartsTheOtherScene_AndGameVariablesStay()
    {
        ThreeScenes();
        using var g = Start();
        Step(g, 2);
        Assert.Equal((4, 1, 1), (Var(g, "coins"), Var(g, "here"), Var(g, "own")));
        var first = g.Scene;
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.Equal("Level 1", g.Scene.Name);
        Assert.Equal("Level 1", g.Scenes.Current.Name);
        Assert.Null(first.Services); // the old scene has ended
        Assert.Equal((5, 1, 1), (Var(g, "coins"), Var(g, "here"), Var(g, "own")));
        Tap(g, Input.Key.R); // restart: same scene from the start
        Step(g);
        Assert.Equal((6, 1, 1), (Var(g, "coins"), Var(g, "here"), Var(g, "own")));
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.Equal("Title", g.Scene.Name);
        Assert.NotSame(first, g.Scene);
        Assert.Equal(7, Var(g, "coins"));
    }

    [Fact]
    public void OneKeyPress_GoesOnlyOneSceneFurther()
    {
        ThreeScenes();
        using var g = Start();
        Step(g, 2);
        _keys.SetKey(Input.Key.Enter, true); // held for a second
        Step(g, 60);
        Assert.Equal("Level 1", g.Scene.Name);
    }

    [Fact]
    public void AGameVariableNobodyChanged_KeepsItsStartValueInTheNextScene()
    {
        Script("one", [(Key("Enter"), [Block("scene.change", ("scene", "Level 1"))])], new BlockVariable { Name = "lives", Scope = VariableScope.Global, Default = BlockValue.Number(3) });
        Script("two", [(Key("Enter"), [Block("scene.restart")])], new BlockVariable { Name = "lives", Scope = VariableScope.Global, Default = BlockValue.Number(99) });
        AddScene("Title", "one");
        AddScene("Level 1", "two");
        using var g = Start();
        Step(g, 2);
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.Equal(3, Var(g, "lives"));
    }

    [Fact]
    public void UnknownScene_StaysHere_AndTheGameGoesOn()
    {
        ThreeScenes();
        using var g = Start();
        Step(g, 2);
        Tap(g, Input.Key.Enter);
        Step(g);
        Tap(g, Input.Key.X);
        Step(g, 5);
        Assert.Equal("Level 1", g.Scene.Name);
        Assert.False(g.Scenes.IsChanging);
        Tap(g, Input.Key.X); // the script can still be started
        Assert.Equal(7, Var(g, "coins"));
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.Equal("Title", g.Scene.Name);
    }

    [Fact]
    public void Fade_GetsDark_ChangesInTheDark_AndGetsBrightAgain()
    {
        ThreeScenes(fade: 1);
        using var g = Start();
        Step(g, 2);
        var queue = new RenderQueue2D { Aspect = 16f / 9 };
        float Dark() { queue.Build(g.Scene); return queue.Sprites.Count > 0 && queue.Sprites[^1] is { Screen: true, TextureId: null } s && s.Color is { R: 0, G: 0, B: 0 } t ? t.A : 0; }
        Assert.Equal(0, Dark());
        Tap(g, Input.Key.Enter);
        Step(g, 14);
        Assert.Equal("Title", g.Scene.Name);
        Assert.InRange(Dark(), 0.4f, 0.6f);
        Step(g, 18);
        Assert.Equal("Level 1", g.Scene.Name);
        Assert.InRange(Dark(), 0.8f, 1f);
        Step(g, 40);
        Assert.Equal(0, Dark());
    }

    [Fact]
    public void ASceneWithErrors_IsNotStarted_AndTheGameGoesOn()
    {
        ThreeScenes(fade: 0.2);
        using var g = Start();
        Step(g, 2);
        File.WriteAllText(_project.FullPath(_project.Scenes.First(s => s.Name == "Level 1").RelativePath), "{ broken");
        var scene = g.Scene;
        Tap(g, Input.Key.Enter);
        Step(g, 30);
        Assert.Same(scene, g.Scene);
        Assert.NotNull(scene.Services);
        Assert.Equal(0, g.Scenes.Cover);
    }

    [Fact]
    public void ClosingTheGame_IsAskedFor()
    {
        ThreeScenes();
        using var g = Start();
        Step(g, 2);
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.False(g.Scenes.CloseRequested);
        Tap(g, Input.Key.Q);
        Assert.True(g.Scenes.CloseRequested);
    }

    [Fact]
    public void SpeedClockAndPhysics_StartAgain()
    {
        Script("slow", [(Key("Enter"), [Block("scene.setTimeScale", ("scale", 0.5)), Block("scene.change", ("scene", "Level 1"))])]);
        AddScene("Title", "slow", s => s.CreateObject("Wall").AddComponent(new BoxCollider2D()));
        AddScene("Level 1", null, s =>
        {
            var ball = s.CreateObject("Ball");
            ball.AddComponent(new Rigidbody2D());
            ball.AddComponent(new CircleCollider2D());
        });
        using var g = Start();
        Step(g, 30);
        var physics = g.Services.Physics2D;
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.Equal("Level 1", g.Scene.Name);
        Assert.NotSame(physics, g.Services.Physics2D);
        Assert.Equal(1, g.Services.Time.TimeScale);
        Assert.True(g.Services.Time.Time < 0.1);
        Assert.True(g.GameTime > 0.4); // the whole game's time goes on
        Step(g, 60);
        Assert.True(g.Scene.Objects.First(o => o.Name == "Ball").Transform!.Position.Y < -1, "The ball falls in the new scene.");
    }

    [Fact]
    public void PlayingFromTheStart_UsesTheEditorsUnsavedScene_WhenTheGameGetsThere()
    {
        ThreeScenes();
        var level = _project.LoadScene(_project.Scenes.First(s => s.Name == "Level 1").Id, new IssueList())!;
        level.CreateObject("Not saved yet");
        var unsaved = _tmp.File("play.scene.json", new Serialization.SceneSerializer().Serialize(level));
        using (var there = Start(unsaved)) Assert.Equal("Level 1", there.Scene.Name);
        using var g = Start(unsaved, _project.Scenes.First(s => s.Name == "Title").Id);
        Assert.Equal("Title", g.Scene.Name);
        Step(g, 2);
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.Contains(g.Scene.Objects, o => o.Name == "Not saved yet");
    }

    [Fact]
    public void TheLastWishCounts_AndTheSameWishTwiceIsOne()
    {
        var c = new SceneChanger([new("a", "Title"), new("b", "Level 1"), new("c", "level 2")], new("a", "Title"));
        Assert.True(c.Change("LEVEL 1", 1));
        Assert.Null(c.Advance(0.25));
        Assert.Equal(0.5f, c.Cover);
        Assert.True(c.Change("Level 1", 1)); // e.g. a "forever" block: does not start the fade again
        Assert.Equal(0.5f, c.Cover);
        Assert.True(c.Change("Level 2"));
        Assert.False(c.Change(""));
        Assert.False(c.Change("Level 3"));
        Assert.Equal("c", c.Advance(0.5));
        c.Finished(loaded: true);
        Assert.Equal("level 2", c.Current.Name);
        Assert.Null(c.Advance(0.5));
        Assert.Equal(0, c.Cover);
        Assert.True(c.Change("Level 1", double.NaN));
        Assert.Equal("b", c.Advance(0));
    }

    [Fact]
    public void Validation_NamesABlockWithAnUnknownScene()
    {
        ThreeScenes();
        var report = ProjectValidator.Validate(_project.RootPath);
        var issue = Assert.Single(report.Issues, i => i.Code == VisualScriptIssueCodes.UnknownScene);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("Nowhere", issue.Message);
        Assert.Contains("Level 1", issue.Hint);
        Assert.Contains("level", issue.File);
    }

    [Fact]
    public void Renaming_ChangesTheFileAndTheBlocks()
    {
        ThreeScenes();
        var id = _project.Scenes.First(s => s.Name == "Level 1").Id;
        var path = _project.FindScene(id)!.RelativePath;
        Assert.NotNull(SceneFiles.WhyNotName(_project, "title", id));
        Assert.NotNull(SceneFiles.WhyNotName(_project, "  ", id));
        Assert.Null(SceneFiles.WhyNotName(_project, "level 1", id));
        Assert.Throws<ArgumentException>(() => SceneFiles.Rename(_project, id, "Title"));
        Assert.Equal(1, SceneFiles.Rename(_project, id, "Forest"));
        Assert.Equal(("Forest", path), (_project.FindScene(id)!.Name, _project.FindScene(id)!.RelativePath));
        using var g = Start();
        Step(g, 2);
        Tap(g, Input.Key.Enter);
        Step(g);
        Assert.Equal("Forest", g.Scene.Name);
    }

    [Fact]
    public void DuplicateAndDelete_KeepTheProjectWhole()
    {
        ThreeScenes();
        var title = _project.Scenes.First(s => s.Name == "Title");
        SceneFiles.SetFirst(_project, title.Id);
        var copy = SceneFiles.Duplicate(_project, _project.Scenes.First(s => s.Name == "Level 1").Id);
        Assert.Equal("Level 2", copy.Name);
        Assert.Equal(3, _project.Scenes.Count);
        Assert.Equal(2, _project.LoadScene(copy.Id, new IssueList())!.Objects.Count);
        Assert.Equal(["level"], SceneFiles.UsedBy(_project, title));

        var trash = SceneFiles.Delete(_project, title.Id);
        Assert.True(File.Exists(Path.Combine(_project.FullPath(trash), title.RelativePath)), "A deleted scene is in the trash.");
        Assert.Equal(_project.Scenes[0].Id, _project.Settings.StartupScene);
        SceneFiles.Delete(_project, _project.Scenes[0].Id);
        Assert.Throws<InvalidOperationException>(() => SceneFiles.Delete(_project, _project.Scenes[0].Id));
        Assert.Single(_project.Scenes);
        Assertions.NoErrors(ProjectValidator.Validate(_project.RootPath).Issues);
    }
}
