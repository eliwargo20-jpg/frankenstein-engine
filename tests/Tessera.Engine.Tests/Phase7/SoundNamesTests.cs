using Tessera.AssetManagement;
using Tessera.Audio;
using Tessera.Core;
using Tessera.Prefabs;
using Tessera.Projects;
using Tessera.Runtime.BuildSystem;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Sounds are found by name, a sound that can't be played says why, and renaming one keeps the blocks working.</summary>
public sealed class SoundNamesTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly GameProject _project;

    public SoundNamesTests() => _project = ProjectCreator.Create(_tmp.Path, "Game");
    public void Dispose() => _tmp.Dispose();

    /// <summary>Puts a sound file in the project the way the project of an older version could have it.</summary>
    private AssetEntry Sound(string path)
    {
        _tmp.File("Game/Assets/" + path, "x");
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        return _project.Assets.GetByPath("Assets/" + path)!;
    }

    private void Script(string id, params string[] sounds)
    {
        var stack = new BlockStack { Event = new BlockNode("events.whenGameStarts") };
        foreach (var s in sounds) stack.Body.Add(new BlockNode("sound.play") { Inputs = { ["sound"] = new BlockArg(BlockValue.Text(s)) } });
        var doc = new BlockScriptDocument { Id = id, Name = id };
        doc.Scripts.Add(stack);
        SafeFile.WriteAllText(_project.FullPath($"VisualScripts/{id}{BlockScriptDocument.FileExtension}"), doc.Serialize());
    }

    private string[] Played(string id) => SceneNames.Uses(VisualScriptLibrary.Load(_project.RootPath, new IssueList()).All.Single(d => d.Id == id), null, BlockSuggestion.Sound).Select(u => u.Name).ToArray();

    [Fact]
    public void ASoundIsFoundByIdNameOrFileName()
    {
        var jump = Sound("jump.wav");
        foreach (var text in new[] { jump.Id, "jump", "JUMP", " jump ", "jump.wav" }) Assert.Same(jump, Sounds.Find(_project.Assets, text));
        Assert.Null(Sounds.Find(_project.Assets, "jum"));
        Assert.Null(Sounds.Find(_project.Assets, ""));
        var second = Sound("other/jump.ogg");
        jump = _project.Assets.Get(jump.Id)!;
        Assert.Equal(jump.Id, Sounds.Find(_project.Assets, "jump")!.Id);
        Assert.Equal([("jump", "jump"), ("jump  (Assets/other/jump.ogg)", second.Id)], Sounds.Choices(_project.Assets));
    }

    [Fact]
    public void TheProblemSaysWhatIsWrong_AndWhichSoundsThereAre()
    {
        Assert.Contains("no sounds yet", Sounds.Problem(_project.Assets, "boom"));
        Sound("jump.wav");
        Sound("song.mp3");
        Assert.Null(Sounds.Problem(_project.Assets, "jump"));
        Assert.Equal("There is no sound named 'boom', so nothing is played. The sounds are: jump.", Sounds.Problem(_project.Assets, "boom"));
        Assert.Contains(".ogg", Sounds.Problem(_project.Assets, "song"));
        Assert.Contains("No sound is chosen", Sounds.Problem(_project.Assets, ""));
    }

    [Fact]
    public void Validation_WarnsAboutBlocksAndObjectsWhoseSoundCantPlay()
    {
        var song = Sound("song.mp3");
        Sound("jump.wav");
        Script("noise", "jump", "boom", "song");
        var scene = _project.LoadScene(_project.Settings.StartupScene!, new IssueList())!;
        scene.CreateObject("Radio").AddComponent(new AudioSource { Clip = new AssetRef(song.Id) });
        _project.SaveScene(scene);
        var issues = ProjectValidator.Validate(_project.RootPath).Issues;
        Assert.Equal(2, issues.Count(i => i.Code == VisualScriptIssueCodes.UnknownSound && i.Severity == IssueSeverity.Warning && i.File!.Contains("noise")));
        Assert.Contains("Radio", Assertions.HasIssue(issues, IssueCodes.UnsupportedAssetFile).Message);
        Assertions.NoErrors(issues); // such a project still opens and exports
    }

    [Fact]
    public void Importing_RefusesAFileTheGameCantPlay()
    {
        var mp3 = _tmp.File("song.mp3", "x");
        Assert.Contains(".ogg", Assert.Throws<ArgumentException>(() => _project.Assets.Import(mp3)).Message);
        Assert.False(File.Exists(_project.FullPath("Assets/song.mp3")));
    }

    [Fact]
    public void Renaming_ChangesTheBlocks_AndEveryBlockKeepsItsSound()
    {
        var jump = Sound("b/jump.wav");
        var other = Sound("c/leap.wav");
        Script("one", "jump", "JUMP.wav", jump.Id, "leap", "nosuch");
        Script("two", "leap");
        Assert.True(Sounds.UsedByName(_project, jump.Id));
        Assert.Equal(["VisualScripts/one.blocks.json"], AssetFiles.FindUsages(_project, jump.Id).Select(u => u.File));
        Assert.Equal(2, AssetFiles.FindUsages(_project, other.Id).Count);

        // "leap" now finds the renamed one first, so the blocks that played the other get its id.
        AssetFiles.Rename(_project, _project.Assets.Get(jump.Id)!, "leap");
        Assert.Equal(["leap", "leap", jump.Id, other.Id, "nosuch"], Played("one"));
        Assert.Equal([other.Id], Played("two"));
        AssetFiles.Rename(_project, _project.Assets.Get(jump.Id)!, "hop");
        Assert.Equal(["hop", "hop", jump.Id, other.Id, "nosuch"], Played("one"));
    }

    [Fact]
    public void AnExportedGame_HasItsPrefabs()
    {
        var scene = _project.LoadScene(_project.Settings.StartupScene!, new IssueList())!;
        new PrefabLibrary().Save(PrefabSync.CreateFrom(scene, scene.CreateObject("Coin")), _project);
        _tmp.File("engine/host.exe", "x");
        var log = new StringWriter();
        var result = GameBuilder.Build(_project.RootPath, Path.Combine(_tmp.Path, "engine"), "host.exe", null, log);
        Assert.True(result.Success, log.ToString());
        Assert.True(File.Exists(Path.Combine(result.OutputDirectory!, "game", "Prefabs", "Coin.prefab.json")));
    }
}
