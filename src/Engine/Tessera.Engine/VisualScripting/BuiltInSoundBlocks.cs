using Tessera.Audio;
using static Tessera.VisualScripting.BlockCategories;
using static Tessera.VisualScripting.BuiltInBlocksExtra;

namespace Tessera.VisualScripting;

/// <summary>Blocks for music, for the volume of music and sound effects, and for one sound among others.</summary>
internal static class BuiltInSoundBlocks
{
    private static readonly string[] Groups = ["music", "sound effects", "whole game"];

    private static IAudioPlayer? Audio(BlockContext c) => BuiltInBlocksExtra.Audio(c);
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Group => new("group", BlockType.Text, BlockValue.Text(Groups[0]), InputKind.Dropdown, Groups);
    private static float Part(BlockValue percent) => float.IsFinite((float)percent.AsNumber()) ? (float)Math.Clamp(percent.AsNumber() / 100, 0, 1) : 0;
    private static float Seconds(BlockValue v) => (float)Math.Clamp(v.AsNumber(), 0, 3600);
    private static bool Is(BlockValue v, string name) => v.AsText().Equals(name, StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("sound.playAndWait", Sound, BlockShape.Stack, "play sound {sound} until done")
        { Inputs = [SoundName], Code = "yield return PlaySoundUntilDone({sound});", Description = "Plays a sound once and goes on when it is over.",
          Execute = (c, a) => { if (c.Thread is { } t) t.Sound = Audio(c) is { } au && SoundId(c, a[0]) is { } id ? au.Play(id, new AudioPlayOptions(1)) : 0; },
          WaitWhile = (c, _) => c.Thread is { Sound: not 0 } t && c.Game?.Audio?.IsPlaying(t.Sound) == true };
        yield return new("sound.playPitch", Sound, BlockShape.Stack, "play sound {sound} at volume {volume} % and pitch {pitch} %")
        { Inputs = [SoundName, Num("volume", 100), Num("pitch", 100)], Code = "PlaySound({sound}, {volume} / 100f, {pitch} / 100f);",
          Description = "100 is the pitch of the file, 200 is an octave higher and twice as fast. A random pitch between 90 and 110 keeps a sound that comes often from getting boring.",
          Execute = (c, a) =>
          {
              if (Audio(c) is { } au && SoundId(c, a[0]) is { } id)
                  au.Play(id, new AudioPlayOptions(Part(a[1]), double.IsFinite(a[2].AsNumber()) ? (float)Math.Clamp(a[2].AsNumber() / 100, 0.1, 4) : 1));
          } };
        yield return new("sound.stop", Sound, BlockShape.Stack, "stop sound {sound}")
        { Inputs = [SoundName], Code = "Audio.StopClip({sound});", Description = "Stops this sound wherever it is played as a sound effect. Other sounds and the music go on.",
          Execute = (c, a) => { if (Audio(c) is { } au && SoundId(c, a[0]) is { } id) au.StopClip(id); } };
        yield return new("sound.isSoundPlaying", Sound, BlockShape.Boolean, "sound {sound} playing?")
        { Inputs = [SoundName], ReturnType = BlockType.Boolean, Code = "Audio.IsClipPlaying({sound})", Description = "Yes while this sound can be heard as an effect or as music.",
          Evaluate = (c, a) => BlockValue.Boolean(Audio(c) is { } au && SoundId(c, a[0]) is { } id && au.IsClipPlaying(id)) };

        yield return new("sound.playMusic", Sound, BlockShape.Stack, "play music {sound} fading in for {seconds} seconds")
        { Inputs = [SoundName, Num("seconds", 1)], Code = "Music.Play({sound}, {seconds});",
          Description = "Repeats a sound as music. Other music fades out meanwhile. Music goes on when the game goes to another scene, and music that is playing already isn't started again.",
          Execute = (c, a) => { if (Audio(c) is { } au && SoundId(c, a[0]) is { } id) MusicPlayer.For(c.Game!).Play(au, id, Seconds(a[1])); } };
        yield return new("sound.stopMusic", Sound, BlockShape.Stack, "stop the music fading out for {seconds} seconds")
        { Inputs = [Num("seconds", 1)], Code = "Music.Stop({seconds});", Execute = (c, a) => { if (Audio(c) is { } au) MusicPlayer.For(c.Game!).Stop(au, Seconds(a[0])); } };

        yield return new("sound.setGroupVolume", Sound, BlockShape.Stack, "set {group} volume to {volume} %")
        { Inputs = [Group, Num("volume", 100)], Code = "Audio.SetVolume({group}, {volume} / 100f);", Description = "Changes the volume of all music or of all sound effects, for a settings menu.",
          Execute = (c, a) =>
          {
              if (Audio(c) is not { } au) return;
              if (Is(a[0], Groups[2])) au.MasterVolume = Part(a[1]);
              else au.SetChannelVolume(Is(a[0], Groups[1]) ? AudioChannel.Effects : AudioChannel.Music, Part(a[1]));
          } };
        yield return new("sound.groupVolume", Sound, BlockShape.Reporter, "{group} volume %")
        { Inputs = [Group], ReturnType = BlockType.Number, Code = "Audio.GetVolume({group}) * 100",
          Evaluate = (c, a) => BlockValue.Number(Audio(c) is not { } au ? 100 : Math.Round(100.0 * (Is(a[0], Groups[2]) ? au.MasterVolume
              : au.GetChannelVolume(Is(a[0], Groups[1]) ? AudioChannel.Effects : AudioChannel.Music)), 2)) };
    }
}
