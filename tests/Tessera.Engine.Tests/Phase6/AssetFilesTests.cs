using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Particles;
using Tessera.Prefabs;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

public class AssetFilesTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>A project with "Assets/hero.png" used by a sprite in the start scene, and a "Fire" effect.</summary>
    private static (GameProject Project, AssetEntry Hero, AssetEntry Fire) MakeProject(TempDir tmp)
    {
        var project = ProjectCreator.Create(tmp.Path, "Game");
        var png = Path.Combine(tmp.Path, "hero.png");
        File.WriteAllBytes(png, Png);
        var hero = project.Assets.Import(png);
        var fire = new ParticleEffect { Name = "Fire" };
        File.WriteAllText(project.FullPath("Effects/Fire.effect.json"), fire.Serialize());
        var scene = project.LoadScene(project.Settings.StartupScene!, new IssueList())!;
        var obj = scene.CreateObject("Hero");
        obj.AddComponent(new EntityComponentSystem.SpriteRenderer { Sprite = new AssetRef(hero.Id) });
        project.SaveScene(scene);
        project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        return (project, project.Assets.Get(hero.Id)!, project.Assets.Get(fire.Id)!);
    }

    /// <summary>The asset browser looks for uses in the background. Somebody who saves at that moment must not get "file is being used".</summary>
    [Fact]
    public async Task SavingAndDeleting_Work_WhileUsesAreSearched()
    {
        using var tmp = new TempDir();
        var (project, hero, _) = MakeProject(tmp);
        using var stop = new CancellationTokenSource();
        var searching = Task.Run(() => { int n = 0; while (!stop.IsCancellationRequested) { AssetFiles.FindUsages(project, hero.Id); n++; } return n; });
        var file = project.FullPath("Scenes/Extra.scene.json");
        try
        {
            for (int i = 0; i < 1500; i++)
            {
                SafeFile.WriteAllText(file, $$"""{ "id": "extra", "name": "{{i}}" }""");
                Assert.Contains($"\"{i}\"", File.ReadAllText(file));
                if (i % 5 == 0) { File.Delete(file); Assert.False(File.Exists(file)); }
            }
        }
        finally { stop.Cancel(); }
        Assert.True(await searching > 0);
    }

    [Fact]
    public void SplitName_KnowsDocumentEndings()
    {
        Assert.Equal(("Fire", ".effect.json"), AssetFiles.SplitName("Fire.effect.json"));
        Assert.Equal(("Enemy", ".prefab.json"), AssetFiles.SplitName("Enemy.prefab.json"));
        Assert.Equal(("hero.v2", ".png"), AssetFiles.SplitName("hero.v2.png"));
        Assert.NotNull(AssetFiles.CheckName("a/b"));
        Assert.NotNull(AssetFiles.CheckName(" "));
        Assert.Null(AssetFiles.CheckName("Big Hero 2"));
    }

    [Fact]
    public void Rename_MovesTheMetaToo_SoTheIdAndItsUsesStay()
    {
        using var tmp = new TempDir();
        var (project, hero, fire) = MakeProject(tmp);
        var rel = AssetFiles.Rename(project, hero, "player");
        Assert.Equal("Assets/player.png", rel);
        Assert.False(File.Exists(hero.FullPath));
        Assert.True(File.Exists(project.FullPath("Assets/player.png.meta")));
        project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        Assert.Equal(rel, project.Assets.Get(hero.Id)!.RelativePath);
        Assertions.NoErrors(ProjectValidator.Validate(project.RootPath).Issues); // the scene still finds its sprite

        // A document gets the new name inside, and keeps its id.
        var effectRel = AssetFiles.Rename(project, fire, "Big Fire");
        Assert.Equal("Effects/Big Fire.effect.json", effectRel);
        var renamed = ParticleEffect.Deserialize(File.ReadAllText(project.FullPath(effectRel)), new IssueList())!;
        Assert.Equal(("Big Fire", fire.Id), (renamed.Name, renamed.Id));

        // Taken or bad names are refused and nothing moves.
        File.WriteAllBytes(project.FullPath("Assets/taken.png"), Png);
        project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        Assert.Throws<ArgumentException>(() => AssetFiles.Rename(project, project.Assets.Get(hero.Id)!, "taken"));
        Assert.Throws<ArgumentException>(() => AssetFiles.Rename(project, project.Assets.Get(hero.Id)!, "a:b"));
        Assert.True(File.Exists(project.FullPath("Assets/player.png")));
    }

    [Fact]
    public void Duplicate_MakesASeparateAssetWithANewId()
    {
        using var tmp = new TempDir();
        var (project, hero, fire) = MakeProject(tmp);
        Assert.Equal("Assets/hero copy.png", AssetFiles.Duplicate(project, hero));
        Assert.Equal("Assets/hero copy 2.png", AssetFiles.Duplicate(project, hero));
        var effectCopy = AssetFiles.Duplicate(project, fire);
        Assert.Equal("Effects/Fire copy.effect.json", effectCopy);
        var issues = new IssueList();
        project.Assets.Refresh(issues, createMissingMeta: false);
        Assertions.NoErrors(issues.Items); // no duplicate ids
        Assert.Equal(5, project.Assets.Assets.Count(a => a.Type is AssetType.Texture or AssetType.ParticleEffect));
        var copy = ParticleEffect.Deserialize(File.ReadAllText(project.FullPath(effectCopy)), new IssueList())!;
        Assert.Equal("Fire copy", copy.Name);
        Assert.NotEqual(fire.Id, copy.Id);
    }

    [Fact]
    public void FindUsages_NamesTheFilesAndObjects_AndTrashKeepsTheFiles()
    {
        using var tmp = new TempDir();
        var (project, hero, fire) = MakeProject(tmp);
        var uses = AssetFiles.FindUsages(project, hero.Id);
        var use = Assert.Single(uses);
        Assert.Equal(project.Scenes[0].RelativePath, use.File);
        Assert.Equal(["Hero"], use.Objects);
        Assert.Empty(AssetFiles.FindUsages(project, fire.Id)); // its own file is not a use

        // Prefabs that use it are found too.
        var scene = project.LoadScene(project.Settings.StartupScene!, new IssueList())!;
        var lib = new PrefabLibrary();
        lib.Save(PrefabSync.CreateFrom(scene, scene.FindByName("Hero")!), project);
        Assert.Contains(AssetFiles.FindUsages(project, hero.Id), u => u.File == "Prefabs/Hero.prefab.json" && u.Objects.SequenceEqual(["Hero"]));

        var trash = AssetFiles.MoveToTrash(project, hero);
        Assert.StartsWith(".tessera/trash/", trash);
        Assert.False(File.Exists(hero.FullPath));
        Assert.True(File.Exists(Path.Combine(project.RootPath, trash, "Assets", "hero.png")));
        Assert.True(File.Exists(Path.Combine(project.RootPath, trash, "Assets", "hero.png.meta")));
        Assertions.HasIssue(ProjectValidator.Validate(project.RootPath).Issues, IssueCodes.MissingAsset); // the scene now misses it, and says so
    }
}
