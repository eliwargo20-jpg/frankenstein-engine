using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Input;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Audit;

/// <summary>Projects made by a newer version: this version says so, and never writes in them.</summary>
public sealed class NewerVersionTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fe-newer-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly GameProject _project;

    public NewerVersionTests() => _project = ProjectCreator.Create(_dir, "Game", "blank");
    public void Dispose() => Directory.Delete(_dir, true);

    private void Put(string file, string json)
    {
        var full = _project.FullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, json);
    }

    private void Change(string file, Action<JsonObject> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(_project.FullPath(file)))!.AsObject();
        change(root);
        File.WriteAllText(_project.FullPath(file), root.ToJsonString());
    }

    /// <summary>Every file and folder, with its content and when it was written.</summary>
    private List<string> Everything() => Directory.EnumerateFileSystemEntries(_project.RootPath, "*", SearchOption.AllDirectories).Order()
        .Select(f => $"{f} {File.GetLastWriteTimeUtc(f).Ticks} {(File.Exists(f) ? Convert.ToHexString(File.ReadAllBytes(f)) : "")}").ToList();

    private string ProjectFile => Path.GetFileName(_project.ProjectFilePath);

    [Theory]
    [InlineData("Scenes/Later.scene.json")]
    [InlineData("VisualScripts/Deep/Later.blocks.json")]
    [InlineData("Prefabs/Later.prefab.json")]
    [InlineData("Effects/Later.effect.json")]
    [InlineData("Animations/Later.anim.json")]
    [InlineData("Drawings/Later.drawing.json")]
    [InlineData("Materials/Later.material.json")]
    [InlineData("Assets/later.png.meta")]
    [InlineData("Settings/input.json")]
    public void AnyNewerFile_IsFoundAndNamed_AndNothingIsWritten(string file)
    {
        Put("Assets/later.png", "x");
        Put("Assets/no-settings-yet.png", "x"); // opening usually writes a file for this one
        Put(file, """{ "formatVersion": 2, "id": "later", "name": "Later", "texture": "x" }""");
        var before = Everything();

        var opened = ProjectLoader.Open(_project.RootPath, createMissingMeta: true);

        Assert.Equal([file], opened.NewerFiles);
        var issue = Assert.Single(ProjectValidator.Validate(_project.RootPath).Issues, i => i.File == file && i.Message.Contains("newer version"));
        Assert.Equal(IssueSeverity.Error, issue.Severity); // so it can't be built with parts missing
        Assert.Equal(before, Everything());
    }

    [Fact]
    public void ANewerProjectFile_IsNotOpened_AndSaysWhichVersionMadeIt()
    {
        Change(ProjectFile, r => { r["formatVersion"] = 2; r["engineVersion"] = "3.1.0"; });
        var before = Everything();
        var opened = ProjectLoader.Open(_project.RootPath, createMissingMeta: true);
        Assert.Null(opened.Project);
        Assert.Equal([ProjectFile], opened.NewerFiles);
        Assert.Equal("3.1.0", opened.NewerEngine);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public void ANewerEngineWithTheSameFormat_Opens_AndStaysMarkedAsNewer()
    {
        Change(ProjectFile, r => { r["engineVersion"] = "99.0.0"; r["cloud"] = true; });
        var opened = ProjectLoader.Open(_project.RootPath);
        Assert.Empty(opened.NewerFiles);
        Assert.Equal("99.0.0", opened.NewerEngine);
        Assert.Single(opened.Issues.Items, i => i.Code == IssueCodes.NewerEngine);
        opened.Project!.Settings.Description = "changed";
        opened.Project.SaveSettings();
        var saved = JsonNode.Parse(File.ReadAllText(_project.ProjectFilePath))!;
        Assert.Equal("99.0.0", (string?)saved["engineVersion"]);
        Assert.Equal("changed", (string?)saved["description"]);
        Assert.True((bool)saved["cloud"]!);
    }

    [Fact]
    public void AnOlderProject_OpensAsAlways_AndIsMarkedWithThisVersion()
    {
        Change(ProjectFile, r => r["engineVersion"] = "0.1.0");
        var opened = ProjectLoader.Open(_project.RootPath);
        Assert.Empty(opened.NewerFiles);
        Assert.Null(opened.NewerEngine);
        Assert.DoesNotContain(opened.Issues.Items, i => i.Code == IssueCodes.NewerEngine);
        opened.Project!.SaveSettings();
        Assert.Equal(EngineInfo.Version, (string?)JsonNode.Parse(File.ReadAllText(_project.ProjectFilePath))!["engineVersion"]);
    }

    [Fact]
    public void APackageWithANewerScene_IsNotImported_AndLeavesNoFolder()
    {
        Put("Scenes/Later.scene.json", """{ "formatVersion": 2, "id": "later", "name": "Later" }""");
        var package = Path.Combine(_dir, "game" + ProjectPackage.Extension);
        ProjectPackage.Export(_project, package);
        var target = Path.Combine(_dir, "imported");
        var ex = Assert.Throws<InvalidDataException>(() => ProjectPackage.Import(package, target));
        Assert.Contains("newer version", ex.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Theory]
    [InlineData("""{ "formatVersion": 2 }""", 2)]
    [InlineData("""{ "nested": { "formatVersion": 9 }, "formatVersion": 1 }""", 1)]
    [InlineData("""{ "list": [ { "formatVersion": 9 } ] }""", 0)]
    [InlineData("""{ "formatVersion": "2" }""", 0)]
    [InlineData("""{ "formatVersion": 2, "cut off""", 2)]
    [InlineData("""{ "name": "x" """, 0)]
    [InlineData("not json", 0)]
    [InlineData("", 0)]
    [InlineData("[2]", 0)]
    public void OnlyTheVersionOfTheFileItselfCounts(string json, double format)
    {
        Put("Scenes/a.scene.json", json);
        Assert.Equal(format, NewerFiles.FormatOf(_project.FullPath("Scenes/a.scene.json")));
        Put("Scenes/b.scene.json", "\uFEFF" + json);
        Assert.Equal(format, NewerFiles.FormatOf(_project.FullPath("Scenes/b.scene.json")));
    }

    [Fact]
    public void TheVersionIsFound_FarDownInAFile()
    {
        Put("Scenes/a.scene.json", $$"""{ "note": "{{new string('é', 40_000)}}", "formatVersion": 3 }""");
        Assert.Equal(3, NewerFiles.FormatOf(_project.FullPath("Scenes/a.scene.json")));
    }

    [Fact]
    public void NewerControls_AreReportedAsUnreadable_SoTheyAreNotReplaced()
    {
        Put("Settings/input.json", """{ "formatVersion": 2, "actions": {} }""");
        var issues = new IssueList();
        InputMap.LoadForProject(_project.RootPath, issues, out var unreadable);
        Assert.True(unreadable);
        Assert.Contains("newer version", Assert.Single(issues.Items).Message);
        File.Delete(_project.FullPath("Settings/input.json"));
        InputMap.LoadForProject(_project.RootPath, new IssueList(), out unreadable);
        Assert.False(unreadable); // no file: the default controls can be saved
    }

    [Theory]
    [InlineData("99.0.0", true)]
    [InlineData("99.0", true)]
    [InlineData("99.0.0-beta+abc", true)]
    [InlineData("0.1.0", false)]
    [InlineData(EngineInfo.Version, false)]
    [InlineData("soon", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void VersionsAreCompared(string? version, bool newer) => Assert.Equal(newer, EngineInfo.IsNewer(version));
}
