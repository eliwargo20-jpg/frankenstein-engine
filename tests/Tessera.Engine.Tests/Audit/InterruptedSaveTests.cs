using Tessera.Core;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Audit;

/// <summary>Saves that fail or are cut off: the last good version stays, and what they leave behind is tidied up.</summary>
public sealed class InterruptedSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-interrupted-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly string _scene;

    public InterruptedSaveTests()
    {
        Directory.CreateDirectory(_dir);
        _project = ProjectCreator.Create(_dir, "Game", "blank");
        _scene = _project.FullPath(_project.Scenes[0].RelativePath);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private string Leftover(string of, string text, double minutesOld = 60)
    {
        var file = of + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(file, text);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-minutesOld));
        return file;
    }

    [Fact]
    public void OpeningInTheEditor_RemovesTheRestOfAnInterruptedSave_AndNothingElse()
    {
        var good = File.ReadAllText(_scene);
        var old = Leftover(_scene, "{ \"formatVersion\": 1, \"obj");
        var beingSaved = Leftover(_scene, "{", minutesOld: 1);
        var only = Leftover(_project.FullPath("Scenes/Lost.scene.json"), good); // the real file is gone, so this may be all there is
        var mine = _project.FullPath("Assets/notes.tmp-list");
        File.WriteAllText(mine, "my own");
        File.SetLastWriteTimeUtc(mine, DateTime.UtcNow.AddDays(-1));

        Assert.NotNull(ProjectLoader.Open(_project.RootPath).Project); // a check or a game changes nothing
        Assert.True(File.Exists(old));

        var opened = ProjectLoader.Open(_project.RootPath, createMissingMeta: true);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(beingSaved));
        Assert.True(File.Exists(only));
        Assert.True(File.Exists(mine));
        Assert.Equal(good, File.ReadAllText(_scene));
        Assert.False(opened.Issues.HasErrors);
    }

    /// <summary>Windows refuses to replace a file that another program holds. (Linux and macOS allow it.)</summary>
    [Fact]
    public void ASaveThatFails_KeepsTheLastVersion_AndLeavesNothingBehind()
    {
        if (!OperatingSystem.IsWindows()) return;
        var good = File.ReadAllText(_scene);
        var scene = _project.LoadScene(_project.Scenes[0].Id, new IssueList())!;
        scene.CreateObject("Hero");
        using (new FileStream(_scene, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<Exception>(() => _project.SaveScene(scene));
        Assert.Equal(good, File.ReadAllText(_scene));
        Assert.Empty(Directory.GetFiles(_project.RootPath, "*.tmp-*", SearchOption.AllDirectories));
        _project.SaveScene(scene);
        Assert.Contains("Hero", File.ReadAllText(_scene));
    }

    [Fact]
    public void ASceneThatMayNotBeRead_IsAProblem_NotACrash()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = new FileInfo(_scene);
        var rights = file.GetAccessControl();
        var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ReadData, System.Security.AccessControl.AccessControlType.Deny);
        rights.AddAccessRule(deny);
        file.SetAccessControl(rights);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(_scene));
            var opened = ProjectLoader.Open(_project.RootPath);
            Assert.Single(opened.Project!.UnreadableScenes);
            Assert.Contains(opened.Issues.Items, i => i.Code == IssueCodes.FileUnreadable);
        }
        finally
        {
            rights.RemoveAccessRule(deny);
            file.SetAccessControl(rights);
        }
        Assert.Empty(ProjectLoader.Open(_project.RootPath).Project!.UnreadableScenes);
    }
}
