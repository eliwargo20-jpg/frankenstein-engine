using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;
using Xunit;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>Older versions and deleted files can be found and put back, and nothing is lost by it.</summary>
public sealed class ProjectBackupsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-backups-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;

    public ProjectBackupsTests() => _project = ProjectCreator.Create(_dir, "Game", "blank");
    public void Dispose() => Directory.Delete(_dir, true);

    private IReadOnlyList<BackupItem> Find() => ProjectBackups.Find(_project, out _);
    private static void Tick() => Thread.Sleep(5); // backups are named by the millisecond
    private Scene Load(string id) => _project.LoadScene(id, new IssueList())!;

    private Scene Level(string name, params string[] objects)
    {
        var scene = new Scene(name);
        foreach (var o in objects) scene.CreateObject(o);
        _project.SaveScene(scene);
        return scene;
    }

    private string Script(string id, string name, int score = 1)
    {
        var doc = BlockCode.Parse($"script \"{name}\"\nglobal var score = 0\nwhen gameStarts {{\n    score = {score}\n}}\n").Document!;
        doc.Id = id;
        doc.Name = name;
        var path = $"{BlockScriptDocument.Folder}/{id}{BlockScriptDocument.FileExtension}";
        SafeFile.WriteAllText(_project.FullPath(path), doc.Serialize(), _project.BackupPath);
        return path;
    }

    private AssetEntry Picture(string path, byte content)
    {
        var full = _project.FullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [content]);
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        return _project.Assets.GetByPath(path)!;
    }

    [Fact]
    public void AnOlderSceneComesBack_AndRestoringCanBeTakenBack()
    {
        var scene = Level("Level 2", "Hero", "Enemy");
        scene.Remove(scene.FindByName("Enemy")!.Id);
        scene.CreateObject("Coin");
        Tick();
        _project.SaveScene(scene);

        var item = Assert.Single(Find(), i => i.Id == scene.Id);
        Assert.Equal(("Scene", "Level 2", false), (item.Kind, item.Name, item.Deleted));
        var about = ProjectBackups.Describe(_project, item, item.Copies[0]);
        Assert.Contains("2 objects: Hero, Enemy", about);
        Assert.Contains("Comes back: Enemy", about);
        Assert.Contains("Not in this version: Coin", about);

        Tick();
        ProjectBackups.Restore(_project, item, item.Copies[0]);
        Assert.NotNull(Load(scene.Id).FindByName("Enemy"));
        Assert.Null(Load(scene.Id).FindByName("Coin"));

        item = Find().Single(i => i.Id == scene.Id);
        Assert.Equal(2, item.Copies.Count);
        Tick();
        ProjectBackups.Restore(_project, item, item.Copies[0]);
        Assert.NotNull(Load(scene.Id).FindByName("Coin"));
    }

    [Fact]
    public void TheOldestCopyCanBeRestored_AlthoughRestoringPushesItOut()
    {
        for (int i = 0; i <= SafeFile.BackupsPerFile; i++) { Script("hero", "Hero", 100 + i); Tick(); }
        var item = Assert.Single(Find(), i => i.Id == "hero");
        Assert.Equal(SafeFile.BackupsPerFile, item.Copies.Count);
        var path = ProjectBackups.Restore(_project, item, item.Copies[^1]);
        Assert.Contains("100", File.ReadAllText(_project.FullPath(path)));
        Assert.False(File.Exists(item.Copies[^1].File));
    }

    [Fact]
    public void AThingKeepsTheNameItHasNow_BecauseBlocksFindItByName()
    {
        var scene = Level("Level 2", "Hero");
        Tick();
        SceneFiles.Rename(_project, scene.Id, "Castle");
        var item = Find().Single(i => i.Id == scene.Id);
        Assert.Equal("Castle", item.Name);
        ProjectBackups.Restore(_project, item, item.Copies[^1]);
        Assert.Equal("Castle", Load(scene.Id).Name);
    }

    [Fact]
    public void ARenamedFile_KeepsItsOlderVersions()
    {
        Script("hero", "Hero", 111);
        Tick();
        Script("hero", "Hero", 222);
        _project.Assets.Refresh(new IssueList(), false);
        var path = AssetFiles.Rename(_project, _project.Assets.Get("hero")!, "Knight");
        var item = Assert.Single(Find(), i => i.Id == "hero");
        Assert.Equal((path, false), (item.Target, item.Deleted));
        Assert.Contains(item.Copies, c => File.ReadAllText(c.File).Contains("111"));
    }

    [Fact]
    public void DeletedThingsComeBack_OnceAndWithTheirId()
    {
        var scene = Level("Level 2", "Hero");
        SceneFiles.Delete(_project, scene.Id);
        Level("Level 2"); // takes the name and the file
        var item = Find().Single(i => i.Id == scene.Id);
        Assert.True(item.Deleted);
        ProjectBackups.Restore(_project, item, item.Copies[0]);
        Assert.NotNull(Load(scene.Id).FindByName("Hero"));
        Assert.Equal("Level 3", Load(scene.Id).Name); // scenes have different names
        Assert.Equal(3, _project.Scenes.Count);
        Assert.False(File.Exists(item.Copies[0].File));
        Assert.DoesNotContain(Find(), i => i.Id == scene.Id && i.Deleted);
        Assert.Throws<InvalidDataException>(() => ProjectBackups.Restore(_project, item, item.Copies[0])); // it is there already

        var picture = Picture("Assets/Cave/wall.png", 7);
        AssetFiles.MoveToTrash(_project, picture);
        _project.Assets.Refresh(new IssueList(), false);
        item = Find().Single(i => i.Id == picture.Id);
        Assert.Equal(("Picture", "wall", true), (item.Kind, item.Name, item.Deleted));
        Assert.Equal("Assets/Cave/wall.png", ProjectBackups.Restore(_project, item, item.Copies[0]));
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(picture.FullPath));
        Assert.Equal("Assets/Cave/wall.png", _project.Assets.Get(picture.Id)?.RelativePath);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_project.InternalPath, "wall*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WhatWasDeletedInAWorkspace_ComesBack()
    {
        var path = Script("hero", "Hero", 5);
        var kept = Path.Combine(_project.BackupPath, ProjectBackups.DeletedFolder, "20261224-101112-hero" + BlockScriptDocument.FileExtension);
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        File.Move(_project.FullPath(path), kept);
        var item = Find().Single(i => i.Id == "hero");
        Assert.True(item.Deleted);
        Assert.Equal(new DateTime(2026, 12, 24, 10, 11, 12), item.Copies[0].SavedUtc.ToLocalTime());
        Assert.Equal(path, ProjectBackups.Restore(_project, item, item.Copies[0]));
        Assert.True(File.Exists(_project.FullPath(path)));
    }

    [Fact]
    public void ADeletedFile_IsNewerThanTheSavesBeforeIt_AlsoWithinOneSecond()
    {
        var full = _project.FullPath(Script("hero", "Hero", 5));
        var local = new DateTime(2026, 12, 24, 10, 11, 12);
        Directory.CreateDirectory(Path.Combine(_project.BackupPath, ProjectBackups.DeletedFolder));
        File.Copy(full, Path.Combine(_project.BackupPath, $"{Path.GetFileName(full)}.{local.AddMilliseconds(500).ToUniversalTime():yyyyMMdd-HHmmss-fff}.bak"));
        // Dated to the second, as versions up to 0.12 did.
        File.Move(full, Path.Combine(_project.BackupPath, ProjectBackups.DeletedFolder, "20261224-101112-" + Path.GetFileName(full)));
        Assert.Equal([true, false], Find().Single(i => i.Id == "hero").Copies.Select(c => c.FromTrash));

        var paths = new HashSet<string>();
        for (int i = 0; i < 20; i++)
        {
            var path = ProjectBackups.PathForDeleted(_project, full);
            Assert.True(paths.Add(path)); // never over another one
            File.WriteAllText(path, "{ \"id\": \"hero\", \"name\": \"Hero\" }");
        }
        Assert.Equal(22, Find().Single(i => i.Id == "hero").Copies.Count);
    }

    [Fact]
    public void ADamagedFile_CanBeReplacedByAGoodVersion_AndADamagedCopyIsRefused()
    {
        var path = _project.FullPath(Script("hero", "Hero", 1));
        Tick();
        Script("hero", "Hero", 2);
        File.WriteAllText(path, "{ \"id\": \"hero\", broken");
        var item = Assert.Single(Find(), i => i.Target.EndsWith("hero" + BlockScriptDocument.FileExtension));
        Assert.False(item.Deleted);
        ProjectBackups.Restore(_project, item, item.Copies[0]);
        Assert.NotNull(BlockScriptDocument.Deserialize(File.ReadAllText(path), new IssueList()));

        item = Find().Single(i => i.Id == "hero");
        var before = File.ReadAllText(path);
        File.WriteAllText(item.Copies[^1].File, "{ \"id\": \"hero\", ");
        Assert.Contains("damaged", ProjectBackups.Describe(_project, item, item.Copies[^1]));
        Assert.Throws<InvalidDataException>(() => ProjectBackups.Restore(_project, item, item.Copies[^1]));
        File.WriteAllText(item.Copies[^1].File, "{ \"formatVersion\": 999, \"id\": \"hero\", \"name\": \"Hero\" }");
        Assert.Contains("newer version", Assert.Throws<InvalidDataException>(() => ProjectBackups.Restore(_project, item, item.Copies[^1])).Message);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void PicturesKeepTenVersions_AlsoWhenTheirSettingsChangeOften()
    {
        var picture = Picture("Assets/hero.png", 0);
        for (byte i = 1; i <= 3; i++) { SafeFile.WriteAllBytes(picture.FullPath, [i], _project.BackupPath); Tick(); }
        var meta = picture.FullPath + EngineInfo.MetaExtension;
        for (int i = 1; i <= 12; i++) { picture.Meta.PixelsPerUnit = i; SafeFile.WriteAllText(meta, picture.Meta.Serialize(), _project.BackupPath); Tick(); }
        SafeFile.WriteAllBytes(picture.FullPath, [9], _project.BackupPath);

        var items = Find();
        Assert.Equal(4, items.Single(i => i.Kind == "Picture").Copies.Count);
        Assert.Equal(SafeFile.BackupsPerFile, items.Single(i => i.Kind == "Picture settings").Copies.Count);

        // Two pictures with the same file name: the copies don't say whose they are.
        Picture("Assets/Other/hero.png", 1);
        Assert.DoesNotContain(ProjectBackups.Find(_project, out var unmatched), i => i.Kind == "Picture");
        Assert.Equal(4, unmatched);
    }

    [Fact]
    public void ForeignFilesInTheFolders_DoNoHarm()
    {
        Directory.CreateDirectory(_project.BackupPath);
        foreach (var name in new[] { "x", "a.scene.json.bak", "a.scene.json.20261399-101010-000.bak", "a.scene.json.20261224-101010-000.bak", ".bak" }) File.WriteAllText(Path.Combine(_project.BackupPath, name), "{");
        Directory.CreateDirectory(Path.Combine(_project.InternalPath, "trash", "nonsense"));
        File.WriteAllText(Path.Combine(_project.InternalPath, "trash", "nonsense", "y.png"), "");
        File.WriteAllText(Path.Combine(_project.InternalPath, "trash", "z.png"), "");
        Assert.Empty(ProjectBackups.Find(_project, out var unmatched));
        Assert.Equal(1, unmatched);
        Directory.Delete(_project.InternalPath, true);
        Assert.Empty(Find());
    }
}
