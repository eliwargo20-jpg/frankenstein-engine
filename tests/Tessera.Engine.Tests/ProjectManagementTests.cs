using System.IO.Compression;
using System.Numerics;
using Tessera.Cli;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Templates must be real, playable games: each one is validated and then played headless with scripted input.</summary>
public class ProjectTemplateTests
{
    public ProjectTemplateTests() => _ = ComponentRegistry.Default;

    public static TheoryData<string> TemplateIds()
    {
        var data = new TheoryData<string>();
        foreach (var t in ProjectTemplates.All) data.Add(t.Id);
        return data;
    }

    private sealed class Playing : IDisposable
    {
        private readonly SimulatedInputScript? _script;
        private readonly InputState _state = new();
        private readonly SceneRunner _runner;
        private readonly GameServices _services;
        private readonly float _dt;
        private long _frame;

        public Playing(string root, string? input = null)
        {
            var issues = new IssueList();
            var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = root, InputScript = input }, issues);
            Assert.True(game is not null, string.Join("\n", issues.Items));
            Scene = game!.Scene;
            _script = input is null ? null : SimulatedInputScript.Parse(input);
            _services = GameLauncher.CreateServices(game.Project, Scene, _state);
            _runner = new SceneRunner(Scene, _services);
            _dt = game.Project.Settings.Physics.FixedTimestep;
        }

        public Scene Scene { get; }
        public GameObject? Find(string name) => Scene.Objects.FirstOrDefault(o => o.Name == name);
        public BlockValue Variable(string name) => Scene.Objects.SelectMany(o => o.GetComponents<VisualScript>()).First(v => Declares(v, name)).GetVariable(name);
        private static bool Declares(VisualScript v, string name) { try { _ = v.GetVariable(name); return true; } catch (Exception) { return false; } }

        public void Run(int frames, Action? each = null)
        {
            for (int i = 0; i < frames; i++)
            {
                _script?.Apply(_state, _frame++);
                _runner.Update(_dt);
                _state.NextFrame();
                each?.Invoke();
            }
        }

        public void Dispose() => _runner.Shutdown();
    }

    [Fact]
    public void PlatformerTemplate_ShowsCoinsOnScreen_AndTheGoalTalks()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", "platformer");
        using var game = new Playing(project.RootPath);
        var counter = game.Find("Coin Counter")!.GetComponent<Rendering2D.TextRenderer>()!;
        var message = game.Find("Message")!.GetComponent<Rendering2D.TextRenderer>()!;
        game.Run(5);
        Assert.Equal("Coins: 0 / 5", counter.DisplayText);
        void Visit(string name) { game.Find("Player")!.Transform!.Position = game.Find(name)!.Transform!.Position; game.Run(5); }
        Visit("Goal");
        Assert.Contains("Collect all 5 coins", game.Find("Goal")!.GetComponent<VisualScript>()!.SpeechBubble);
        for (int i = 1; i <= 5; i++) Visit($"Coin {i}");
        Assert.Equal("Coins: 5 / 5", counter.DisplayText);
        Visit("Goal");
        Assert.Equal("You win!", message.DisplayText);
        Assert.Equal("", game.Find("Goal")!.GetComponent<VisualScript>()!.SpeechBubble);
    }

    [Theory, MemberData(nameof(TemplateIds))]
    public void Template_ValidatesCleanly_AndRunsWithoutErrors(string id)
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", id, 960, 540);
        Assert.Equal((960, 540), (project.Settings.Window.Width, project.Settings.Window.Height));
        var report = ProjectValidator.Validate(project.RootPath);
        Assert.True(report.Issues.Count == 0, string.Join("\n", report.Issues));

        var errors = new List<string>();
        int thread = Environment.CurrentManagedThreadId; // other tests run at the same time and log errors on purpose
        void OnLog(Debugging.LogEntry e) { if (e.Level == Debugging.LogLevel.Error && Environment.CurrentManagedThreadId == thread) errors.Add(e.ToString()); }
        Debugging.Log.Logged += OnLog;
        try
        {
            using var game = new Playing(project.RootPath, "Right@10-100; Space@30-90");
            game.Run(300);
        }
        finally { Debugging.Log.Logged -= OnLog; }
        Assert.DoesNotContain(errors, e => e.Contains("script", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Platformer_CollectsCoins_AndRespawnsAfterAFall()
    {
        using var tmp = new TempDir();
        using var game = new Playing(ProjectCreator.Create(tmp.Path, "Game", "platformer").RootPath, "Right@10-60; Left@80-400");
        game.Run(75);
        Assert.Null(game.Find("Coin 1"));
        float lowest = 0;
        var respawned = false;
        game.Run(400, () =>
        {
            var y = game.Find("Player")!.Transform!.Position.Y;
            lowest = Math.Min(lowest, y);
            if (lowest < -8 && y > -4) respawned = true;
        });
        Assert.True(respawned, $"The player never came back (lowest y {lowest}).");
    }

    [Fact]
    public void TopDown_GuardCatchesAnIdlePlayer()
    {
        using var tmp = new TempDir();
        using var game = new Playing(ProjectCreator.Create(tmp.Path, "Game", "top-down").RootPath);
        float closest = float.MaxValue;
        var wentHome = false;
        game.Run(700, () =>
        {
            var d = game.Find("Guard")!.Transform!.Position.X - game.Find("Player")!.Transform!.Position.X;
            if (closest < 2 && d > 10) wentHome = true;
            closest = Math.Min(closest, d);
        });
        Assert.True(wentHome, $"closest {closest}");
    }

    [Fact]
    public void Arcade_CatcherMoves_AndStarsScore()
    {
        using var tmp = new TempDir();
        using var game = new Playing(ProjectCreator.Create(tmp.Path, "Game", "arcade").RootPath, "Left@5-27");
        var scored = false;
        game.Run(240, () => scored |= game.Variable("score").AsNumber() > 0);
        Assert.True(game.Find("Player")!.Transform!.Position.X < -2);
        Assert.True(scored);
    }

    [Fact]
    public void Puzzle_CoveringBothPads_OpensTheDoor()
    {
        using var tmp = new TempDir();
        using var game = new Playing(ProjectCreator.Create(tmp.Path, "Game", "puzzle").RootPath,
            "Up@5-35; Right@40-140; Left@145-250; Down@255-315; Right@320-430");
        Assert.NotNull(game.Find("Door"));
        game.Run(450);
        Assert.True(game.Find("Door") is null, string.Join("; ", game.Scene.Objects.Select(o => $"{o.Name} {o.Transform!.Position}")));
    }

    [Fact]
    public void Shooter_BulletsHitInvaders_AndAreCleanedUp()
    {
        using var tmp = new TempDir();
        using var game = new Playing(ProjectCreator.Create(tmp.Path, "Game", "shooter").RootPath, "Left@5-18; Space@20-300");
        var scored = false;
        game.Run(300, () => scored |= game.Variable("score").AsNumber() > 0);
        Assert.True(scored);
        game.Run(80);
        Assert.Single(game.Scene.Objects, o => o.Tag == "Bullet"); // only the original is left
    }

    [Fact]
    public void Islands3D_CanBeWon_ByPlaying()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", "3d");
        Assert.All(new[] { "Grass", "Hero", "Gem" }, m => Assert.True(File.Exists(project.FullPath($"Materials/{m}.material.json"))));
        using var game = new Playing(project.RootPath);
        Vector3 At(string name) => game.Find(name)!.Transform!.Position;
        void Put(Vector3 p) { var o = game.Find("Player")!; o.Transform!.Position = p; o.GetComponent<Physics3D.Rigidbody3D>()!.Velocity = Vector3.Zero; }
        string Message() => game.Find("Message")!.GetComponent<Rendering2D.TextRenderer>()!.DisplayText;
        game.Run(5);
        Assert.Equal("Gems: 0 / 5", game.Find("Gem Counter")!.GetComponent<Rendering2D.TextRenderer>()!.DisplayText);

        Put(At("Goal"));
        game.Run(5);
        Assert.Equal("Collect all 5 gems first.", Message());
        for (int i = 1; i <= 5; i++) { Put(At($"Gem {i}")); game.Run(40); Assert.Null(game.Find($"Gem {i}")); }

        Put(new Vector3(20, 0, 0)); // beside the islands
        game.Run(120);
        Assert.InRange(At("Player").Z, 3.9f, 4.1f);
        Put(At("Roller"));
        game.Run(3);
        Assert.InRange(At("Player").Z, 3.9f, 4.1f);

        for (int i = 0; i < 700 && At("Lift").Y > -0.15f; i++) game.Run(1);
        Put(new Vector3(0, 1.2f, -20.2f)); // the lift carries the player up
        float highest = 0;
        game.Run(500, () => highest = Math.Max(highest, At("Player").Y));
        Assert.InRange(highest, 4.5f, 5.2f);
        Put(At("Goal"));
        game.Run(60);
        Assert.Equal("You win!", Message());
        Assert.Equal("#A5D66B", game.Find("Goal")!.GetComponent<Rendering3D.MeshRenderer>()!.Color.ToHex());
    }

    [Fact]
    public void Islands3D_TheGapCanBeJumped()
    {
        using var tmp = new TempDir();
        using var game = new Playing(ProjectCreator.Create(tmp.Path, "Game", "3d").RootPath, "Up@5-160; Space@112-120");
        game.Run(160);
        var p = game.Find("Player")!.Transform!.Position;
        Assert.True(p is { Y: > 0.5f, Z: < -8.2f }, $"the player is at {p}");
    }

    [Fact]
    public void UnknownTemplate_IsRefused_WithoutCreatingAnything()
    {
        using var tmp = new TempDir();
        var ex = Assert.Throws<ArgumentException>(() => ProjectCreator.Create(tmp.Path, "Game", "mmo"));
        Assert.Contains("platformer", ex.Message);
        Assert.False(Directory.Exists(Path.Combine(tmp.Path, "Game")));
    }
}

public class ProjectPackageTests
{
    private static string Pack(TempDir tmp, out GameProject project)
    {
        project = ProjectCreator.Create(tmp.Path, "My Game", "platformer");
        tmp.File("My Game/Assets/note.bin", "asset");
        tmp.File("My Game/.tessera/backups/old.bak", "private");
        tmp.File("My Game/Builds/Out/game.exe", "binary");
        var file = Path.Combine(tmp.Path, "out", "game" + ProjectPackage.Extension);
        ProjectPackage.Export(project, file);
        return file;
    }

    [Fact]
    public void ExportThenImport_PreservesEveryProjectFile()
    {
        using var tmp = new TempDir();
        var file = Pack(tmp, out var original);
        var imported = ProjectPackage.Import(file, Path.Combine(tmp.Path, "other computer"));

        Assert.Equal(original.Settings.Id, imported.Settings.Id);
        Assert.True(ProjectValidator.Validate(imported.RootPath).IsValid);
        foreach (var f in Directory.EnumerateFiles(original.RootPath, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(original.RootPath, f).Replace('\\', '/');
            var copy = Path.Combine(imported.RootPath, rel);
            if (rel.StartsWith(".tessera/") || rel.StartsWith("Builds/Out/")) Assert.False(File.Exists(copy), rel);
            else Assert.Equal(File.ReadAllBytes(f), File.ReadAllBytes(copy));
        }
    }

    [Fact]
    public void Import_NeverOverwrites_AnExistingProject()
    {
        using var tmp = new TempDir();
        var file = Pack(tmp, out var original);
        var before = File.ReadAllText(original.ProjectFilePath);
        var imported = ProjectPackage.Import(file, tmp.Path);
        Assert.Equal("My Game 2", Path.GetFileName(imported.RootPath));
        Assert.Equal(before, File.ReadAllText(original.ProjectFilePath));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData(".git/hooks/post-checkout")]
    [InlineData("Scenes/x.json:stream")]
    public void Import_RefusesUnsafeNames_AndLeavesNothingBehind(string name)
    {
        using var tmp = new TempDir();
        var file = Pack(tmp, out _);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        using (var w = new StreamWriter(zip.CreateEntry("project/" + name).Open())) w.Write("evil");
        var target = Path.Combine(tmp.Path, "target");
        Assert.Throws<InvalidDataException>(() => ProjectPackage.Import(file, target));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "evil.txt")));
    }

    [Fact]
    public void Import_ExplainsDamagedAndNewerPackages()
    {
        using var tmp = new TempDir();
        Assert.Contains("damaged", Assert.Throws<InvalidDataException>(() => ProjectPackage.Import(tmp.File("bad.frankpack", "not a zip"), tmp.Path)).Message);

        var file = Pack(tmp, out _);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            zip.GetEntry(ProjectPackage.ManifestName)!.Delete();
            using var w = new StreamWriter(zip.CreateEntry(ProjectPackage.ManifestName).Open());
            w.Write("{ \"formatVersion\": 999, \"name\": \"Future\", \"engineVersion\": \"9.0\" }");
        }
        Assert.Contains("newer version", Assert.Throws<InvalidDataException>(() => ProjectPackage.Import(file, tmp.Path)).Message);
    }

    [Fact]
    public void Cli_PackUnpackAndTemplates_Work()
    {
        using var tmp = new TempDir();
        int Run(params string[] args) => CommandLine.Execute(args, new StringWriter(), new StringWriter());
        Assert.Equal(ExitCodes.Ok, Run("new", "Cli", "--path", tmp.Path, "--template", "puzzle"));
        var file = Path.Combine(tmp.Path, "cli.frankpack");
        Assert.Equal(ExitCodes.Ok, Run("pack", Path.Combine(tmp.Path, "Cli"), "--output", file));
        Assert.Equal(ExitCodes.Ok, Run("unpack", file, "--path", Path.Combine(tmp.Path, "b")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "b", "Cli", "VisualScripts", "Door.blocks.json")));
        Assert.Equal(ExitCodes.ValidationFailed, Run("unpack", tmp.File("x.frankpack", "junk")));
        Assert.Equal(ExitCodes.Usage, Run("unpack", file, "a-folder-without---path")); // not silently ignored
        var output = new StringWriter();
        CommandLine.Execute(["templates"], output, new StringWriter());
        foreach (var t in ProjectTemplates.All) Assert.Contains(t.Id, output.ToString());
    }
}

public class DraftStoreTests
{
    [Fact]
    public void Drafts_SurviveUntilSavedOrDiscarded_AndNeverTouchTheRealFile()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", "platformer");
        const string rel = "VisualScripts/Coin.blocks.json";
        var saved = File.ReadAllText(project.FullPath(rel));
        new DraftStore(project).Save(rel, "edited");
        new DraftStore(project).Save("Scripts/New.cs", "class A { }");

        var drafts = new DraftStore(project).Find(); // a new instance, like after a restart
        Assert.Equal([rel, "Scripts/New.cs"], drafts.Select(d => d.RelativePath).OrderByDescending(x => x));
        Assert.Equal("edited", drafts.Single(d => d.RelativePath == rel).Text);
        Assert.Equal(saved, File.ReadAllText(project.FullPath(rel)));

        new DraftStore(project).Save(rel, saved); // same as the file: nothing to recover
        Assert.Single(new DraftStore(project).Find());
        new DraftStore(project).ClearAll();
        Assert.Empty(new DraftStore(project).Find());
        Assert.Throws<ArgumentException>(() => new DraftStore(project).Save("../../outside", "x"));
    }

    [Fact]
    public void CorruptProjectFile_IsReported_AndLeftUntouched()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game");
        File.WriteAllText(project.ProjectFilePath, "{ \"formatVersion\": 1, \"name\": ");
        var bytes = File.ReadAllBytes(project.ProjectFilePath);
        var result = ProjectLoader.Open(project.RootPath, createMissingMeta: true);
        Assert.False(result.Success);
        Assert.NotEmpty(result.Issues.Items);
        Assert.Equal(bytes, File.ReadAllBytes(project.ProjectFilePath));
    }
}
