using Tessera.Audio;
using Tessera.EntityComponentSystem;
using Tessera.Engine.Tests.Workflows;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>The music and sound blocks, played from a project on the disk with real sound files. The player keeps time without a sound card.</summary>
[Collection("CSharpScripts")]
public sealed class SoundBlockTests : IDisposable
{
    private readonly GameOnDisk _game = new();
    public void Dispose() => _game.Dispose();

    private NullAudioPlayer Player => (NullAudioPlayer)_game.Run.Services.Audio!;
    private string Heard => string.Join(" ", Player.Playing.Select(p => $"{Name(p.Clip)}:{p.Volume:0.##}").Order());
    private string Name(string id) => Path.GetFileNameWithoutExtension(_game.Project.Assets.Get(id)!.FileName);

    /// <summary>Half a second of sound.</summary>
    private void Sounds(params string[] names)
    {
        Directory.CreateDirectory(_game.Project.FullPath("Assets"));
        foreach (var n in names) File.WriteAllBytes(_game.Project.FullPath($"Assets/{n}.wav"), AudioDecoders.EncodeWav(new AudioClipData(1, 8000, new short[4000])));
        _game.Project.Assets.Refresh(new IssueList(), createMissingMeta: true);
    }

    private void Start(string code) { _game.Script(_game.Object("Me"), "s", code); _game.Play(); }

    [Fact]
    public void PlaySound_CanBeHeard_AtItsOwnPitch()
    {
        Sounds("beep");
        Start("when gameStarts { sound.play(\"beep\")\n sound.playAndWait(\"beep\") }");
        _game.Frames(2);
        Assert.Equal("beep:1 beep:1", Heard);
        Assert.All(Player.Played, p => Assert.Equal(1, p.Options.Pitch));
    }

    [Fact]
    public void PlayUntilDone_WaitsForTheEndOfTheSound()
    {
        Sounds("beep");
        Start("var r = 0\nwhen gameStarts { sound.playAndWait(\"beep\")\n r = scene.timer() }");
        _game.Frames(20);
        Assert.Equal(0, _game.Number("Me", "r"));
        _game.Frames(20);
        Assert.InRange(_game.Number("Me", "r"), 0.48, 0.56);
        Assert.Empty(_game.Problems);
    }

    [Fact]
    public void PlayUntilDone_GoesOn_WhenTheSoundIsMissingOrStopped()
    {
        Sounds("beep");
        Start("var r = 0\nvar q = 0\nwhen gameStarts { sound.playAndWait(\"nosuch\")\n r = 1 }\nwhen gameStarts { sound.playAndWait(\"beep\")\n q = 1 }\nwhen gameStarts { wait 0.1\n sound.stop(\"beep\") }");
        _game.Frames(3);
        Assert.Equal((1, 0), (_game.Number("Me", "r"), _game.Number("Me", "q")));
        _game.Frames(8);
        Assert.Equal(1, _game.Number("Me", "q"));
    }

    [Fact]
    public void Music_Repeats_FadesOver_AndIsNotStartedTwice()
    {
        Sounds("calm", "fight");
        Start("when gameStarts { sound.playMusic(\"calm\", 0)\n wait 1\n sound.playMusic(\"calm\", 0)\n sound.playMusic(\"fight\", 1) }");
        _game.Frames(5);
        Assert.Equal("calm:1", Heard);
        int first = MusicPlayer.For(_game.Run.Services).Handle;
        _game.Frames(50); // longer than the file
        Assert.Equal("calm:1", Heard);
        Assert.Equal(first, MusicPlayer.For(_game.Run.Services).Handle);
        _game.Frames(36);
        var both = Player.Playing.ToDictionary(p => Name(p.Clip), p => p.Volume);
        Assert.Equal(1, both["calm"] + both["fight"], 2);
        Assert.InRange(both["fight"], 0.3, 0.7);
        _game.Frames(60);
        Assert.Equal("fight:1", Heard);
    }

    [Fact]
    public void Volumes_OfMusicAndEffects_AreSeparate()
    {
        Sounds("song", "shot");
        Start("var r = 0\nwhen gameStarts { sound.playMusic(\"song\", 0)\n sound.setGroupVolume(\"music\", 20)\n sound.setGroupVolume(\"sound effects\", 50)\n sound.setGroupVolume(\"whole game\", 50)\n sound.playPitch(\"shot\", 80, 200)\n r = sound.groupVolume(\"music\") }");
        _game.Frames(2);
        Assert.Equal("shot:0.2 song:0.1", Heard);
        Assert.Equal(20, _game.Number("Me", "r"));
        _game.Frames(16); // twice the pitch: half as long
        Assert.Equal("song:0.1", Heard);
    }

    [Fact]
    public void StoppingOneSound_LeavesTheOthersAndTheMusic()
    {
        Sounds("song", "shot");
        Start("var r = 0\nvar q = 0\nwhen gameStarts { sound.playMusic(\"song\", 0)\n sound.play(\"song\")\n sound.play(\"shot\")\n sound.stop(\"song\")\n wait 0.05\n if sound.isSoundPlaying(\"shot\") { r = 1 }\n sound.stop(\"shot\")\n if sound.isSoundPlaying(\"shot\") { q = 1 }\n wait 0.1\n sound.stopMusic(0.1) }");
        _game.Frames(7);
        Assert.Equal("song:1", Heard);
        Assert.Equal((1, 0), (_game.Number("Me", "r"), _game.Number("Me", "q")));
        _game.Frames(15);
        Assert.Equal("", Heard);
    }

    [Fact]
    public void Music_GoesOnInTheNextScene_AndSoundsStop()
    {
        Sounds("song", "shot");
        _game.Project.SaveScene(GameOnDisk.NewScene("Next", SceneDimension.TwoD));
        Start("when gameStarts { sound.playMusic(\"song\", 0)\n sound.playPitch(\"shot\", 100, 10)\n wait 0.1\n scene.change(\"Next\") }");
        _game.Frames(3);
        Assert.Equal("shot:1 song:1", Heard);
        _game.Frames(30);
        Assert.Equal("Next", _game.Run.Scene.Name);
        Assert.Equal("song:1", Heard);
        _game.Run.Runner.Shutdown();
        Assert.Equal("", Heard);
    }

    [Fact]
    public void TheListenersVolume_DoesNotUndoTheBlock()
    {
        Sounds("shot");
        _game.Object("Ears", 0, 0, 0, new AudioListener { MasterVolume = 0.8f });
        Start("when gameStarts { wait 0.1\n sound.setVolume(30) }");
        _game.Frames(3);
        Assert.Equal(0.8f, Player.MasterVolume);
        _game.Frames(20);
        Assert.Equal(0.3f, Player.MasterVolume, 3);
    }
}
