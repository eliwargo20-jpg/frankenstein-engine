using System.Text.Json.Nodes;
using Tessera.Cli;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Runtime.BuildSystem;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>End-to-end tests through the runtime loader, build system and CLI (no window is opened).</summary>
public class RuntimeIntegrationTests
{
    [Fact]
    public void Prepare_LoadsValidProject_StartupScene()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath }, issues);
        Assert.NotNull(game);
        Assert.Equal(p.Settings.StartupScene, game!.Scene.Id);
        Assert.NotNull(CameraMath.FindMainCamera(game.Scene));
    }

    [Fact]
    public void Prepare_RefusesToStart_WhenProjectHasErrors()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        tmp.File("Game/Scenes/Main.scene.json", "{ broken");
        var issues = new IssueList();
        Assert.Null(GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath }, issues));
        Assert.True(issues.HasErrors);
    }

    [Fact]
    public void Prepare_WithEditorSceneFile_PlaysUnsavedScene_IgnoringStaleDiskErrors()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var scene = p.LoadScene(p.Settings.StartupScene!, new IssueList())!;
        scene.CreateObject("OnlyInEditor");
        var playFile = Path.Combine(p.InternalPath, "play", "x.scene.json");
        Directory.CreateDirectory(Path.GetDirectoryName(playFile)!);
        File.WriteAllText(playFile, new Serialization.SceneSerializer().Serialize(scene));
        tmp.File("Game/Scenes/Main.scene.json", "{ broken on disk"); // the saved copy is broken

        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath, SceneFile = playFile }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        Assert.NotNull(game!.Scene.FindByName("OnlyInEditor"));
    }

    private sealed class Counter : Component
    {
        public int Starts, Updates, Destroys;
        public override void OnStart() => Starts++;
        public override void OnUpdate(float dt) => Updates++;
        public override void OnDestroy() => Destroys++;
    }

    [Fact]
    public void SceneRunner_DrivesLifecycle_PauseAndInactiveObjects()
    {
        var scene = new Scene();
        var a = scene.CreateObject("A");
        var counter = new Counter();
        a.AddComponentUnchecked(counter);
        var inactive = scene.CreateObject("B");
        inactive.Active = false;
        var hidden = new Counter();
        inactive.AddComponentUnchecked(hidden);

        var runner = new SceneRunner(scene);
        runner.Update(0.016f);
        runner.Update(0.016f);
        runner.Paused = true;
        runner.Update(0.016f);
        runner.Shutdown();

        Assert.Equal(1, counter.Starts);
        Assert.Equal(2, counter.Updates);
        Assert.Equal(1, counter.Destroys);
        Assert.Equal(0, hidden.Updates);
        Assert.Equal(0.032, runner.GameTime, 3);
    }

    [Fact]
    public void Build_PackagesEngineAndGameData_WithManifest()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var engine = Path.Combine(tmp.Path, "engine");
        Directory.CreateDirectory(engine);
        File.WriteAllText(Path.Combine(engine, "host.exe"), "fake host");
        File.WriteAllText(Path.Combine(engine, "Tessera.Engine.dll"), "fake dll");
        File.WriteAllText(Path.Combine(engine, "Tessera.Engine.pdb"), "symbols");

        var log = new StringWriter();
        var result = GameBuilder.Build(p.RootPath, engine, "host.exe", null, log);
        Assert.True(result.Success, log.ToString());
        var output = result.OutputDirectory!;
        Assert.True(File.Exists(Path.Combine(output, "Game.exe")));
        Assert.True(File.Exists(Path.Combine(output, "Tessera.Engine.dll")));
        Assert.False(File.Exists(Path.Combine(output, "Tessera.Engine.pdb")));
        Assert.True(File.Exists(Path.Combine(output, GameLauncher.ManifestFileName)));
        Assert.True(File.Exists(Path.Combine(output, "game", "Game.gameproj")));
        Assert.True(File.Exists(Path.Combine(output, "game", "Scenes", "Main.scene.json")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(output, "game", "Builds"))); // builds never nest

        // The packaged game data is itself a valid project the runtime can load.
        Assert.Equal(Path.Combine(output, "game"), GameBuilder.ReadManifestGameFolder(Path.Combine(output, GameLauncher.ManifestFileName)));
        var packaged = ProjectValidator.Validate(Path.Combine(output, "game"));
        Assert.True(packaged.IsValid);
        Assert.Equal(0, packaged.WarningCount);

        // Rebuilding replaces the previous build.
        Assert.True(GameBuilder.Build(p.RootPath, engine, "host.exe", null, new StringWriter()).Success);
    }

    [Fact]
    public void Build_RefusesInvalidProject_AndForeignOutputFolder()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var engine = Path.Combine(tmp.Path, "engine");
        Directory.CreateDirectory(engine);
        File.WriteAllText(Path.Combine(engine, "host.exe"), "x");

        var foreign = Path.Combine(tmp.Path, "MyDocuments");
        tmp.File("MyDocuments/precious.txt", "keep me");
        Assert.False(GameBuilder.Build(p.RootPath, engine, "host.exe", foreign, new StringWriter()).Success);
        Assert.True(File.Exists(Path.Combine(foreign, "precious.txt")));

        tmp.File("Game/Scenes/Main.scene.json", "{");
        Assert.False(GameBuilder.Build(p.RootPath, engine, "host.exe", null, new StringWriter()).Success);
    }
}

public class CliTests
{
    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = CommandLine.Execute(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void New_Validate_Inspect_Json_Workflow()
    {
        using var tmp = new TempDir();
        var (code, output, _) = Run("new", "Arena", "--path", tmp.Path, "--json");
        Assert.Equal(0, code);
        var created = JsonNode.Parse(output)!;
        var root = created["projectPath"]!.GetValue<string>();

        (code, output, _) = Run("validate", root, "--json");
        Assert.Equal(0, code);
        var report = JsonNode.Parse(output)!;
        Assert.True(report["valid"]!.GetValue<bool>());
        Assert.Equal(0, report["errors"]!.GetValue<int>());

        (code, output, _) = Run("inspect", root, "--json");
        Assert.Equal(0, code);
        var info = JsonNode.Parse(output)!;
        Assert.Equal("Arena", info["name"]!.GetValue<string>());
        Assert.Equal(3, info["scenes"]![0]!["objects"]!.AsArray().Count);
    }

    [Fact]
    public void Validate_ReturnsExitCode1_AndMachineReadableIssues()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var scenePath = Path.Combine(p.RootPath, "Scenes", "Main.scene.json");
        File.WriteAllText(scenePath, File.ReadAllText(scenePath).Replace("\"SpriteRenderer\"", "\"SpriteRendrer\""));

        var (code, output, _) = Run("validate", p.RootPath, "--json");
        Assert.Equal(1, code);
        var issue = JsonNode.Parse(output)!["issues"]!.AsArray().First(i => i!["code"]!.GetValue<string>() == IssueCodes.UnknownComponent)!;
        Assert.Equal("Scenes/Main.scene.json", issue["file"]!.GetValue<string>());
        Assert.Contains("SpriteRenderer", issue["hint"]!.GetValue<string>());
    }

    [Fact]
    public void Import_PrintsAssetId_ThatValidates()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var src = tmp.File("coin.png", "x");
        var (code, output, _) = Run("import", src, "--project", p.RootPath, "--json");
        Assert.Equal(0, code);
        var id = JsonNode.Parse(output)!["id"]!.GetValue<string>();

        var scenePath = Path.Combine(p.RootPath, "Scenes", "Main.scene.json");
        var json = JsonNode.Parse(File.ReadAllText(scenePath))!;
        json["objects"]![2]!["components"]![1]!["sprite"] = id;
        File.WriteAllText(scenePath, json.ToJsonString());
        Assert.Equal(0, Run("validate", p.RootPath).Code);
    }

    [Fact]
    public void Components_Json_ListsRegistry()
    {
        var (code, output, _) = Run("components", "--json");
        Assert.Equal(0, code);
        var arr = JsonNode.Parse(output)!.AsArray();
        Assert.Contains(arr, c => c!["type"]!.GetValue<string>() == "SpriteRenderer");
    }

    [Fact]
    public void UsageErrors_ReturnExitCode2()
    {
        Assert.Equal(2, Run("frobnicate").Code);
        Assert.Equal(2, Run("new").Code);
        Assert.Equal(2, Run("run", ".", "--frames", "abc").Code);
        Assert.Equal(2, Run().Code);
    }

    [Fact]
    public void New_InvalidName_IsReadableError()
    {
        using var tmp = new TempDir();
        var (code, _, err) = Run("new", "9lives", "--path", tmp.Path);
        Assert.Equal(1, code);
        Assert.Contains("not a valid project name", err);
    }
}
