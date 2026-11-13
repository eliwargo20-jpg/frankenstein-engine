using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.Scripting;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Script loading changes the process-wide registries, so these tests never run in parallel with others.</summary>
[CollectionDefinition("CSharpScripts", DisableParallelization = true)]
public sealed class CSharpScriptsCollection;

[Collection("CSharpScripts")]
public sealed class CSharpScriptingTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly string? _oldTrust = Environment.GetEnvironmentVariable("TESSERA_TRUST_FILE");

    public const string MoverSource = """
        [ComponentInfo("Mover", Category = "Gameplay", Description = "Moves right at Speed units per second.")]
        public class Mover : Component
        {
            [Property("Units per second.")] public float Speed { get; set; } = 2;
            public int Updates;
            public override void OnUpdate(float deltaTime)
            {
                Updates++;
                GameObject!.Transform!.Position += new Vector3(Speed * deltaTime, 0, 0);
            }
        }

        public static class GameBlocks
        {
            [Block("double {x}", Description = "Twice x.")]
            public static float Double(float x) => x * 2;

            [Block("rename me to {name}")]
            public static void Rename(GameObject self, string name) => self.Name = name;

            [Block("is fast {speed}")]
            public static bool IsFast(double speed) => speed > 10;
        }
        """;

    public CSharpScriptingTests()
    {
        Environment.SetEnvironmentVariable("TESSERA_TRUST_FILE", Path.Combine(_tmp.Path, "trust.json"));
        ScriptingModule.Initialize();
    }

    public void Dispose()
    {
        ScriptHost.Unload();
        Environment.SetEnvironmentVariable("TESSERA_TRUST_FILE", _oldTrust);
        _tmp.Dispose();
    }

    private GameProject NewProject(string name = "Scripty")
    {
        var p = ProjectCreator.Create(_tmp.Path, name);
        return p;
    }

    [Fact]
    public void CompileErrors_HaveFileLineAndCode_AndNothingLoads()
    {
        var p = NewProject();
        _tmp.File(Path.Combine(p.RootPath, "Scripts", "Broken.cs"), "public class Broken : Component\n{\n    public override void OnStart() { int x = \"text\" }\n}\n");
        var c = ScriptCompiler.Compile(p.RootPath);
        Assert.False(c.Success);
        var e = Assertions.HasIssue(c.Issues, ScriptIssueCodes.CompileError);
        Assert.Equal("Scripts/Broken.cs", e.File);
        Assert.Equal(3, ScriptCompiler.ParseLocation(e.JsonPath).Line);
        Assert.StartsWith("CS", e.Message);

        // tessera validate reports the same errors (compiling never runs code).
        var report = ProjectValidator.Validate(p.RootPath);
        Assertions.HasIssue(report.Issues, ScriptIssueCodes.CompileError);

        var issues = new IssueList();
        Assert.False(ScriptHost.CompileAndLoad(p.RootPath, trusted: true, issues));
        Assert.Null(ScriptHost.Current);
    }

    [Fact]
    public void UntrustedProject_DoesNotRun_AndKeepsScriptComponentsIntact()
    {
        var p = NewProject();
        _tmp.File(Path.Combine(p.RootPath, "Scripts", "Mover.cs"), MoverSource);
        var issues = new IssueList();
        Assert.False(ScriptHost.CompileAndLoad(p.RootPath, trusted: false, issues));
        Assertions.HasIssue(issues.Items, ScriptIssueCodes.NotTrusted);
        Assert.Null(ScriptHost.Current);
        Assert.Null(ComponentRegistry.Default.Get("Mover"));

        // A scene that uses the script component loads with a warning and saves it back unchanged.
        var sceneJson = """
            { "formatVersion": 1, "id": "main", "name": "Main", "dimension": "2D", "objects": [
              { "id": "box", "name": "Box", "active": true, "parent": null, "components": [
                { "type": "Transform", "id": "box.t", "position": [0, 0, 0] },
                { "type": "Mover", "id": "box.m", "speed": 5.5, "futureField": { "a": [1, 2] } } ] } ] }
            """;
        var loadIssues = new IssueList();
        var scene = new SceneSerializer(null, p.ScriptComponentNames).Deserialize(sceneJson, loadIssues);
        Assert.NotNull(scene);
        Assertions.NoErrors(loadIssues.Items);
        Assertions.HasIssue(loadIssues.Items, ScriptIssueCodes.ComponentNotLoaded);
        var missing = Assert.IsType<MissingComponent>(scene!.Objects[0].Components[1]);
        Assert.Equal("Mover", missing.TypeName);
        var saved = new SceneSerializer().Serialize(scene);
        Assert.Contains("\"speed\": 5.5", saved);
        Assert.Contains("futureField", saved);
        Assert.Contains("\"box.m\"", saved);

        // Without the script declaring it, the same component is an error (but its data is still kept).
        var strict = new IssueList();
        var scene2 = new SceneSerializer().Deserialize(sceneJson, strict);
        Assertions.HasIssue(strict.Items, IssueCodes.UnknownComponent);
        Assert.Contains("futureField", new SceneSerializer().Serialize(scene2!));
    }

    [Fact]
    public void TrustedProject_ScriptComponent_RunsAndSerializes()
    {
        var p = NewProject();
        _tmp.File(Path.Combine(p.RootPath, "Scripts", "Mover.cs"), MoverSource);
        ScriptTrust.Trust(p.RootPath);
        Assert.True(ScriptTrust.IsTrusted(p.RootPath));
        var issues = new IssueList();
        Assert.True(ScriptHost.CompileAndLoad(p.RootPath, trusted: false, issues), string.Join("\n", issues.Items));
        var desc = ComponentRegistry.Default.Get("Mover");
        Assert.NotNull(desc);
        Assert.Equal("speed", desc!.Properties.Single().Name);

        var scene = new SceneManagement.Scene("T");
        var obj = scene.CreateObject("Box");
        var mover = obj.AddComponent(desc.Create());
        desc.Properties[0].SetValue(mover, 3f);
        var services = new SceneManagement.GameServices();
        var runner = new SceneRunner(scene, services);
        for (int i = 0; i < 60; i++) runner.Update(1f / 60f);
        Assert.InRange(obj.Transform!.Position.X, 2.9f, 3.1f);

        // Round trip through JSON with the real type.
        var json = new SceneSerializer().Serialize(scene);
        Assert.Contains("\"type\": \"Mover\"", json);
        var again = new SceneSerializer().Deserialize(json, new IssueList())!;
        Assert.Equal(desc.ClrType, again.Objects[0].Components[1].GetType());

        // Unloading removes the type again.
        ScriptHost.Unload();
        Assert.Null(ComponentRegistry.Default.Get("Mover"));
        Assert.Null(BlockLibrary.Default.Get("code.GameBlocks.Double"));
    }

    [Fact]
    public void BlockMethods_BecomeBlocks_UsableFromBlockScripts()
    {
        var p = NewProject();
        _tmp.File(Path.Combine(p.RootPath, "Scripts", "Mover.cs"), MoverSource + """

            public static class BadBlocks
            {
                [Block("oops {y}")] public static void Oops(float x) { }
            }
            """);
        var issues = new IssueList();
        Assert.True(ScriptHost.CompileAndLoad(p.RootPath, trusted: true, issues));
        Assertions.HasIssue(issues.Items, ScriptIssueCodes.InvalidBlockMethod);

        var dbl = BlockLibrary.Default.Get("code.GameBlocks.Double");
        Assert.NotNull(dbl);
        Assert.Equal(BlockShape.Reporter, dbl!.Shape);
        Assert.Equal(BlockCategories.Code, dbl.Category);
        Assert.Equal(BlockShape.Stack, BlockLibrary.Default.Get("code.GameBlocks.Rename")!.Shape);
        Assert.Equal(BlockShape.Boolean, BlockLibrary.Default.Get("code.GameBlocks.IsFast")!.Shape);
        Assert.Single(BlockLibrary.Default.Get("code.GameBlocks.Rename")!.Inputs); // "self" is not an input

        var h = new BlockHarness();
        var (o, vs) = h.Spawn("Runner", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "x", "value": { "block": "code.GameBlocks.Double", "inputs": { "x": 21 } } } },
              { "block": "logic.if", "inputs": { "condition": { "block": "code.GameBlocks.IsFast", "inputs": { "speed": 12 } } },
                "branches": { "then": [ { "block": "code.GameBlocks.Rename", "inputs": { "name": "Speedy" } } ] } } ]
            """, """[ { "name": "x", "scope": "object" } ]""", id: "codeblocks"));
        h.Frames(2);
        Assert.Equal(42, vs.GetVariable("x").AsNumber());
        Assert.Equal("Speedy", o.Name);

        // The generated C# calls the method.
        var code = BlockCodeGenerator.Generate(h.Library.Get("codeblocks")!);
        Assert.Contains("GameBlocks.Double(21)", code);
    }

    [Fact]
    public void MissingCSharpBlock_IsAWarning_NotAnError()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script("""[ { "block": "code.Gone.Method", "inputs": {} }, { "block": "debug.log", "inputs": { "text": "still runs" } } ]"""));
        var compiled = BlockCompiler.Compile(doc, new IssueList());
        Assert.False(compiled.HasErrors, string.Join("\n", compiled.Issues));
        Assert.Contains(compiled.Issues, i => i.Code == VisualScriptIssueCodes.UnknownBlock && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void CSharp_CanCallCustomBlocks_OfABlockScript()
    {
        var p = NewProject();
        _tmp.File(Path.Combine(p.RootPath, "Scripts", "Caller.cs"), """
            [ComponentInfo("Caller")]
            public class Caller : Component
            {
                public double Result = -1;
                public override void OnUpdate(float deltaTime)
                {
                    if (Result >= 0) return;
                    var blocks = GameObject!.GetComponent<VisualScript>()!;
                    Result = blocks.Call("add", 2, 3.5)?.AsNumber() ?? -2;
                    blocks.Call("count up");
                }
            }
            """);
        var issues = new IssueList();
        Assert.True(ScriptHost.CompileAndLoad(p.RootPath, trusted: true, issues), string.Join("\n", issues.Items));

        var h = new BlockHarness();
        var (o, vs) = h.Spawn("Obj", BlockHarness.Script("[]", """[ { "name": "n", "scope": "object" } ]""", """
            [ { "name": "add", "params": [ { "name": "a", "type": "number" }, { "name": "b", "type": "number" } ], "returns": "number",
                "body": [ { "block": "functions.return", "inputs": { "value": { "block": "math.add", "inputs": { "a": { "param": "a" }, "b": { "param": "b" } } } } } ] },
              { "name": "count up", "body": [ { "block": "variables.change", "inputs": { "variable": "n", "amount": 1 } } ] } ]
            """, id: "callee"));
        var caller = o.AddComponent(ComponentRegistry.Default.Get("Caller")!.Create());
        h.Frames(3);
        Assert.Equal(5.5, (double)caller.GetType().GetField("Result")!.GetValue(caller)!);
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
    }

    [Fact]
    public void Launcher_RequiresTrust_AndRunsTrustedScripts()
    {
        var p = NewProject("LaunchMe");
        _tmp.File(Path.Combine(p.RootPath, "Scripts", "Mover.cs"), MoverSource);
        var issues = new IssueList();
        Assert.Null(GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath }, issues));
        Assertions.HasIssue(issues.Items, ScriptIssueCodes.NotTrusted);

        issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = p.RootPath, TrustScripts = true }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        Assert.NotNull(ComponentRegistry.Default.Get("Mover"));
    }

    [Fact]
    public void Build_PrecompilesScripts()
    {
        var p = NewProject("BuiltGame");
        _tmp.File(Path.Combine(p.RootPath, "Scripts", "Mover.cs"), MoverSource);
        var engineDir = Path.Combine(_tmp.Path, "engine");
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(engineDir, "host.exe"), "fake host");
        var result = Runtime.BuildSystem.GameBuilder.Build(p.RootPath, engineDir, "host.exe", Path.Combine(_tmp.Path, "out"), new StringWriter());
        Assert.True(result.Success, string.Join("\n", result.Issues));
        Assert.True(File.Exists(Path.Combine(_tmp.Path, "out", "game", Runtime.BuildSystem.GameBuilder.ScriptsAssemblyName)));

        // The built game loads the precompiled assembly (no trust prompt: the person who built it chose to).
        ScriptHost.Unload();
        var gameDir = Path.Combine(_tmp.Path, "out", "game");
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions
        {
            ProjectPath = gameDir,
            PrecompiledScripts = Path.Combine(gameDir, Runtime.BuildSystem.GameBuilder.ScriptsAssemblyName),
        }, issues);
        Assert.True(game is not null, string.Join(Environment.NewLine, issues.Items));
        Assert.NotNull(ComponentRegistry.Default.Get("Mover"));
        Assert.False(ScriptingModule.SkipValidationCompile);
    }

    [Fact]
    public void ScriptedTesseraExample_IsCleanAndPlays_WhenTrusted()
    {
        var path = Path.Combine(Assertions.RepoRoot(), "examples", "ScriptedTessera");
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = path, TrustScripts = true }, issues);
        Assert.True(game is not null, string.Join(Environment.NewLine, issues.Items));
        // Scripts loaded: no "not loaded" warnings. (TS1401 = empty Builds/ folder, which test mirrors leave out.)
        Assert.Empty(issues.Items.Where(i => i.Severity != IssueSeverity.Info && i.Code != "TS1401"));

        var report = ProjectValidator.Validate(path);
        var relevant = report.Issues.Where(i => i.Code != "TS1401").ToList();
        Assert.True(relevant.Count == 0, string.Join(Environment.NewLine, relevant));

        var scene = game!.Scene;
        var coin = scene.Objects.Single(o => o.Name == "Coin 1");
        Assert.Contains(coin.Components, c => c.TypeName == "Bob");
        var runner = new SceneRunner(scene, GameLauncher.CreateServices(game.Project, scene, new Input.InputState()));
        var ys = new List<float>();
        for (int i = 0; i < 60; i++) { runner.Update(1f / 60f); ys.Add(coin.Transform!.Position.Y); }
        Assert.True(ys.Max() - ys.Min() > 0.1f, "Bob should move the coin up and down");
    }
}
