using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

public class ProjectTests
{
    [Fact]
    public void Create_ProducesStandardLayout_AndValidProject()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "My Game");

        Assert.True(File.Exists(Path.Combine(tmp.Path, "My Game", "My Game.gameproj")));
        foreach (var f in GameProject.StandardFolders) Assert.True(Directory.Exists(Path.Combine(project.RootPath, f)), f);
        Assert.Single(project.Scenes);
        Assert.Equal(project.Scenes[0].Id, project.Settings.StartupScene);

        var report = ProjectValidator.Validate(project.RootPath);
        Assert.True(report.IsValid, string.Join("\n", report.Issues));
        Assert.Equal(0, report.WarningCount);
        Assert.Equal(3, report.ObjectCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1Game")]
    [InlineData("../evil")]
    [InlineData("a/b")]
    public void Create_RejectsInvalidNames(string name)
    {
        using var tmp = new TempDir();
        Assert.Throws<ArgumentException>(() => ProjectCreator.Create(tmp.Path, name));
    }

    [Fact]
    public void Create_RefusesNonEmptyFolder_WithoutTouchingIt()
    {
        using var tmp = new TempDir();
        var existing = tmp.File("Game/keep.txt", "important");
        Assert.Throws<IOException>(() => ProjectCreator.Create(tmp.Path, "Game"));
        Assert.Equal("important", File.ReadAllText(existing));
    }

    [Fact]
    public void Open_ByFolderOrFile_AndReportsMissingOrAmbiguous()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game");
        Assert.True(ProjectLoader.Open(project.RootPath).Success);
        Assert.True(ProjectLoader.Open(project.ProjectFilePath).Success);

        var missing = ProjectLoader.Open(Path.Combine(tmp.Path, "Nope"));
        Assert.False(missing.Success);
        Assertions.HasIssue(missing.Issues.Items, IssueCodes.ProjectNotFound);

        File.Copy(project.ProjectFilePath, Path.Combine(project.RootPath, "Other.gameproj"));
        Assertions.HasIssue(ProjectLoader.Open(project.RootPath).Issues.Items, IssueCodes.MultipleProjectFiles);
    }

    [Fact]
    public void SaveAndReopen_PreservesSceneEdits_AndKeepsBackups()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game");
        var scene = project.LoadScene(project.Settings.StartupScene!, new IssueList())!;
        var enemy = scene.CreateObject("Enemy");
        enemy.Transform!.Position = new Vector3(4, 1, 0);
        enemy.AddComponent(new SpriteRenderer { Color = Color.Parse("#FF0000") });
        project.SaveScene(scene);

        var reopened = ProjectLoader.Open(project.RootPath).Project!;
        var again = reopened.LoadScene(scene.Id, new IssueList())!;
        Assert.Equal(new Vector3(4, 1, 0), again.Find(enemy.Id)!.Transform!.Position);
        Assert.NotEmpty(Directory.GetFiles(project.BackupPath, "*.bak")); // previous version kept
    }

    [Fact]
    public void ProjectSettings_RoundTrip()
    {
        var s = new ProjectSettings { Name = "X", Description = "d", StartupScene = "main", Window = { Title = "T", Width = 640, Height = 480, VSync = false, Resizable = false } };
        var issues = new IssueList();
        var back = ProjectSettings.Deserialize(s.Serialize(), issues)!;
        Assertions.NoErrors(issues.Items);
        Assert.Equal(s.Serialize(), back.Serialize());
    }

    [Fact]
    public void ProjectSettings_ReportsBadWindowValues()
    {
        var issues = new IssueList();
        ProjectSettings.Deserialize("""{ "formatVersion": 1, "id": "p", "name": "P", "window": { "width": 10, "heigth": 5 } }""", issues);
        Assertions.HasIssue(issues.Items, IssueCodes.ValueOutOfRange);
        Assert.Contains("height", Assertions.HasIssue(issues.Items, IssueCodes.UnknownField).Hint);
    }

    [Fact]
    public void SafeFile_WritesAtomically_SkipsIdenticalContent_AndRotatesBackups()
    {
        using var tmp = new TempDir();
        var file = Path.Combine(tmp.Path, "a.json");
        var backups = Path.Combine(tmp.Path, "bk");
        Assert.True(SafeFile.WriteAllText(file, "1", backups));
        Assert.False(SafeFile.WriteAllText(file, "1", backups));
        for (int i = 2; i < 20; i++) { SafeFile.WriteAllText(file, i.ToString(), backups); Thread.Sleep(2); }
        Assert.Equal("19", File.ReadAllText(file));
        Assert.InRange(Directory.GetFiles(backups).Length, 1, SafeFile.BackupsPerFile);
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.tmp-*"));
    }

    [Fact]
    public void ProjectPaths_RejectEscapes()
    {
        using var tmp = new TempDir();
        Assert.Null(ProjectPaths.ResolveInside(tmp.Path, "../outside.txt"));
        Assert.Null(ProjectPaths.ResolveInside(tmp.Path, "Assets/../../x"));
        Assert.Null(ProjectPaths.ResolveInside(tmp.Path, Path.GetFullPath("/etc/passwd")));
        Assert.NotNull(ProjectPaths.ResolveInside(tmp.Path, "Assets/a.png"));
    }

    [Fact]
    public void Recovery_FindsNewerAutosave_AndClearsOnRequest()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game");
        var scene = project.LoadScene(project.Settings.StartupScene!, new IssueList())!;
        var store = new RecoveryStore(project);
        Assert.Null(store.Find(scene.Id));

        scene.CreateObject("Unsaved");
        Thread.Sleep(20);
        store.Autosave(scene);
        var candidate = store.Find(scene.Id);
        Assert.NotNull(candidate);
        var recovered = new Serialization.SceneSerializer().Deserialize(File.ReadAllText(candidate!.AutosavePath), new IssueList())!;
        Assert.NotNull(recovered.FindByName("Unsaved"));

        store.Clear(scene.Id);
        Assert.Null(store.Find(scene.Id));
    }
}

public class ValidationTests
{
    private static GameProject NewProject(TempDir tmp) => ProjectCreator.Create(tmp.Path, "Game");

    [Fact]
    public void StartupSceneMissing_IsError_ListingAvailableIds()
    {
        using var tmp = new TempDir();
        var p = NewProject(tmp);
        p.Settings.StartupScene = "does-not-exist";
        p.SaveSettings();
        var issue = Assertions.HasIssue(ProjectValidator.Validate(p.RootPath).Issues, IssueCodes.StartupSceneMissing);
        Assert.Contains(p.Scenes[0].Id, issue.Hint);
    }

    [Fact]
    public void MissingAssetReference_IsError_WithFixHint()
    {
        using var tmp = new TempDir();
        var p = NewProject(tmp);
        var scene = p.LoadScene(p.Settings.StartupScene!, new IssueList())!;
        scene.FindByName("Player")!.GetComponent<SpriteRenderer>()!.Sprite = new AssetRef("no-such-asset");
        p.SaveScene(scene);

        var report = ProjectValidator.Validate(p.RootPath);
        Assert.False(report.IsValid);
        var issue = Assertions.HasIssue(report.Issues, IssueCodes.MissingAsset);
        Assert.Equal("Scenes/Main.scene.json", issue.File);
        Assert.Contains("sprite", issue.JsonPath);
        Assert.Contains("tessera import", issue.Hint);
    }

    [Fact]
    public void AssetChecks_TypeMismatch_OrphanMeta_MissingMeta_DuplicateIds()
    {
        using var tmp = new TempDir();
        var p = NewProject(tmp);
        tmp.File("Game/Assets/sound.wav", "RIFF");
        tmp.File("Game/Assets/sound.wav.meta", """{ "formatVersion": 1, "id": "snd", "type": "Audio" }""");
        tmp.File("Game/Assets/gone.png.meta", """{ "formatVersion": 1, "id": "gone", "type": "Texture" }""");
        tmp.File("Game/Assets/nometa.png", "x");
        tmp.File("Game/Assets/a.png", "x");
        tmp.File("Game/Assets/a.png.meta", """{ "formatVersion": 1, "id": "dup", "type": "Texture" }""");
        tmp.File("Game/Assets/b.png", "x");
        tmp.File("Game/Assets/b.png.meta", """{ "formatVersion": 1, "id": "dup", "type": "Texture" }""");

        var scene = p.LoadScene(p.Settings.StartupScene!, new IssueList())!;
        scene.FindByName("Player")!.GetComponent<SpriteRenderer>()!.Sprite = new AssetRef("snd");
        p.SaveScene(scene);

        var issues = ProjectValidator.Validate(p.RootPath).Issues;
        Assertions.HasIssue(issues, IssueCodes.AssetTypeMismatch);
        Assertions.HasIssue(issues, IssueCodes.MetaWithoutFile);
        Assert.Equal(IssueSeverity.Warning, Assertions.HasIssue(issues, IssueCodes.FileWithoutMeta).Severity);
        Assertions.HasIssue(issues, IssueCodes.DuplicateAssetId);
        // Validation never writes to the project.
        Assert.False(File.Exists(Path.Combine(p.RootPath, "Assets", "nometa.png.meta")));
    }

    [Fact]
    public void BrokenSceneFile_IsReportedWithFileName()
    {
        using var tmp = new TempDir();
        var p = NewProject(tmp);
        tmp.File("Game/Scenes/Broken.scene.json", "{ \"formatVersion\": 1, ");
        var issue = Assertions.HasIssue(ProjectValidator.Validate(p.RootPath).Issues, IssueCodes.InvalidJson);
        Assert.Equal("Scenes/Broken.scene.json", issue.File);
    }

    [Fact]
    public void DuplicateSceneIds_AndMisnamedSceneFiles_AreReported()
    {
        using var tmp = new TempDir();
        var p = NewProject(tmp);
        File.Copy(Path.Combine(p.RootPath, "Scenes", "Main.scene.json"), Path.Combine(p.RootPath, "Scenes", "Copy.scene.json"));
        tmp.File("Game/Scenes/level.json", "{}");
        var issues = ProjectValidator.Validate(p.RootPath).Issues;
        Assertions.HasIssue(issues, IssueCodes.DuplicateSceneId);
        Assertions.HasIssue(issues, IssueCodes.SceneFileNaming);
    }

    [Fact]
    public void MissingFolders_AreWarnings()
    {
        using var tmp = new TempDir();
        var p = NewProject(tmp);
        Directory.Delete(Path.Combine(p.RootPath, "Animations"), true);
        var report = ProjectValidator.Validate(p.RootPath);
        Assert.True(report.IsValid);
        Assertions.HasIssue(report.Issues, IssueCodes.MissingFolder);
    }

    [Fact]
    public void IssueToString_IsReadableSingleLine()
    {
        var i = new ValidationIssue(IssueSeverity.Error, "TS1301", "Bad thing.", "Scenes/Main.scene.json", "objects[0]", "Do this.");
        Assert.Equal("error TS1301: Scenes/Main.scene.json objects[0]: Bad thing. Fix: Do this.", i.ToString());
    }
}

public class AssetTests
{
    [Fact]
    public void Import_CopiesFile_CreatesMeta_AndNeverOverwrites()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var src = tmp.File("hero.png", "fake-png");
        var a = p.Assets.Import(src);
        var b = p.Assets.Import(src);

        Assert.Equal(AssetType.Texture, a.Type);
        Assert.Equal("Assets/hero.png", a.RelativePath);
        Assert.Equal("Assets/hero_1.png", b.RelativePath);
        Assert.NotEqual(a.Id, b.Id);
        Assert.True(File.Exists(a.FullPath + ".meta"));

        var reopened = ProjectLoader.Open(p.RootPath).Project!;
        Assert.Equal("Assets/hero.png", reopened.Assets.Get(a.Id)!.RelativePath);
    }

    [Fact]
    public void Import_RejectsSubfolderEscape()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var src = tmp.File("x.png", "x");
        Assert.Throws<ArgumentException>(() => p.Assets.Import(src, "../../outside"));
        Assert.Equal("Assets/Sprites/x.png", p.Assets.Import(src, "Sprites").RelativePath);
    }

    [Fact]
    public void EditorOpen_CreatesMissingMeta_ValidatorDoesNot()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        tmp.File("Game/Assets/tile.png", "x");
        Assert.Empty(ProjectLoader.Open(p.RootPath, createMissingMeta: false).Project!.Assets.Assets);
        var opened = ProjectLoader.Open(p.RootPath, createMissingMeta: true).Project!;
        Assert.Single(opened.Assets.Assets);
        Assert.True(File.Exists(Path.Combine(p.RootPath, "Assets", "tile.png.meta")));
    }

    [Fact]
    public void MovingAsset_WithMeta_KeepsReferencesValid()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        var entry = p.Assets.Import(tmp.File("hero.png", "x"));
        var scene = p.LoadScene(p.Settings.StartupScene!, new IssueList())!;
        scene.FindByName("Player")!.GetComponent<SpriteRenderer>()!.Sprite = new AssetRef(entry.Id);
        p.SaveScene(scene);

        Directory.CreateDirectory(Path.Combine(p.RootPath, "Assets", "Characters"));
        File.Move(entry.FullPath, Path.Combine(p.RootPath, "Assets", "Characters", "player.png"));
        File.Move(entry.FullPath + ".meta", Path.Combine(p.RootPath, "Assets", "Characters", "player.png.meta"));
        Assert.True(ProjectValidator.Validate(p.RootPath).IsValid);
    }
}

public class ComponentRegistryTests
{
    public enum Mood { Calm, Angry }

    [ComponentInfo("TestHealth", Category = "Gameplay", Description = "Test component")]
    public sealed class TestHealth : Component
    {
        [Property("Max HP", Min = 1)] public int MaxHealth { get; set; } = 100;
        [Property] public float Regen { get; set; } = 0.5f;
        [Property] public Mood Mood { get; set; }
        [Property] public EntityRef Target { get; set; }
        [Property] public string Label { get; set; } = "hp";
        public int NotSerialized { get; set; } = 7;
    }

    private sealed class Plugin : Extensibility.IEnginePlugin
    {
        public string Name => "Test plugin";
        public void Register(Extensibility.PluginContext context) => context.Components.Register<TestHealth>();
    }

    [Fact]
    public void BuiltIns_AreRegistered_WithMetadata()
    {
        var r = ComponentRegistry.Default;
        Assert.NotNull(r.Get("Transform"));
        Assert.True(r.Get("Transform")!.Required);
        var sprite = r.Get("SpriteRenderer")!;
        Assert.Equal(AssetType.Texture, sprite.FindProperty("sprite")!.AssetType);
        Assert.Equal(PropertyKind.Enum, r.Get("Camera")!.FindProperty("projection")!.Kind);
    }

    [Fact]
    public void PluginComponent_SerializesAndValidates_LikeBuiltIns()
    {
        Extensibility.PluginHost.Register(new Plugin());
        var desc = ComponentRegistry.Default.Get("TestHealth")!;
        Assert.Equal(5, desc.Properties.Count); // NotSerialized is excluded

        var scene = new Scene("S");
        var a = scene.CreateObject("A");
        var b = scene.CreateObject("B");
        a.AddComponent(new TestHealth { MaxHealth = 30, Mood = Mood.Angry, Target = new EntityRef(b.Id), Label = "boss" });

        var s = new Serialization.SceneSerializer();
        var issues = new IssueList();
        var back = s.Deserialize(s.Serialize(scene), issues)!;
        Assertions.NoErrors(issues.Items);
        var h = back.Find(a.Id)!.GetComponent<TestHealth>()!;
        Assert.Equal(30, h.MaxHealth);
        Assert.Equal(Mood.Angry, h.Mood);
        Assert.Equal(b.Id, h.Target.Id);

        // Dangling entity references and range violations are caught.
        var json = s.Serialize(scene).Replace($"\"target\": \"{b.Id}\"", "\"target\": \"ghost-object\"").Replace("\"maxHealth\": 30", "\"maxHealth\": 0");
        issues = new IssueList();
        s.Deserialize(json, issues);
        Assertions.HasIssue(issues.Items, IssueCodes.EntityRefNotFound);
        Assertions.HasIssue(issues.Items, IssueCodes.ValueOutOfRange);
    }

    [ComponentInfo("Bad Name!")] public sealed class BadName : Component { }
    public sealed class NoAttribute : Component { }
    [ComponentInfo("BadProp")] public sealed class BadProp : Component { [Property] public List<int> Items { get; set; } = []; }

    [Fact]
    public void Register_RejectsMalformedTypes()
    {
        var r = new ComponentRegistry();
        Assert.Throws<ArgumentException>(() => r.Register<BadName>());
        Assert.Throws<ArgumentException>(() => r.Register<NoAttribute>());
        Assert.Throws<ArgumentException>(() => r.Register<BadProp>());
    }

    [Fact]
    public void GameObject_EnforcesSingleInstance_AndRequiredTransform()
    {
        var scene = new Scene();
        var o = scene.CreateObject("O");
        Assert.Throws<InvalidOperationException>(() => o.AddComponent(new Transform()));
        Assert.Throws<InvalidOperationException>(() => o.RemoveComponent(o.Transform!));
    }

    [Fact]
    public void Scene_Hierarchy_WorldMatrix_AndReparentCycleGuard()
    {
        var scene = new Scene();
        var parent = scene.CreateObject("Parent");
        parent.Transform!.Position = new Vector3(10, 0, 0);
        parent.Transform.Scale = new Vector3(2, 2, 1);
        var child = scene.CreateObject("Child", parent.Id);
        child.Transform!.Position = new Vector3(1, 0, 0);
        var w = scene.GetWorldMatrix(child);
        Assert.Equal(12, w.M41, 3);

        Assert.Throws<InvalidOperationException>(() => scene.SetParent(parent.Id, child.Id));
        Assert.Equal(2, scene.Remove(parent.Id).Count); // removes descendants too
        Assert.Empty(scene.Objects);
    }

    [Fact]
    public void SceneJsonSchema_DocumentsEveryBuiltInComponent()
    {
        var schema = File.ReadAllText(Path.Combine(Assertions.RepoRoot(), "docs", "schemas", "scene.schema.json"));
        foreach (var d in ComponentRegistry.CreateWithBuiltIns().All)
        {
            Assert.Contains($"\"{d.Name}\"", schema);
            foreach (var p in d.Properties) Assert.Contains($"\"{p.Name}\"", schema);
        }
    }
}
