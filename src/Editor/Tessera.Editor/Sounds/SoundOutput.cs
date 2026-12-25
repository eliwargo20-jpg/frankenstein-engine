using Tessera.Audio;
using Tessera.Runtime.Audio;

namespace Tessera.Editor.Sounds;

/// <summary>Plays one sound at a time in the editor.</summary>
public interface ISoundOutput
{
    /// <summary>False when this computer has no sound output.</summary>
    bool Play(AudioClipData clip, bool repeat);
    void Stop();
    bool IsPlaying { get; }
    /// <summary>How far the sound is, in seconds.</summary>
    double Position { get; }
}

/// <summary>The computer's sound output. It is opened when the first sound is played.</summary>
public sealed class OpenAlOutput : ISoundOutput
{
    private OpenALAudioPlayer? _player;
    private int _handle;

    public bool Play(AudioClipData clip, bool repeat)
    {
        _player ??= OpenALAudioPlayer.TryCreate(null);
        _handle = _player?.Play(clip, repeat) ?? 0;
        return _handle != 0;
    }

    public void Stop() { if (_handle != 0) _player!.Stop(_handle); _handle = 0; }
    public bool IsPlaying => _handle != 0 && _player!.IsPlaying(_handle);
    public double Position => _handle != 0 ? _player!.PositionOf(_handle) : 0;
}

/// <summary>Reads the project's sound files in the editor.</summary>
public static class SoundFiles
{
    /// <exception cref="InvalidDataException">The file is damaged or of a kind that can't be played.</exception>
    public static AudioClipData Read(string path)
    {
        OggDecoder.Register();
        var clip = AudioDecoders.Decode(path);
        return clip.Frames() > 0 ? clip : throw new InvalidDataException("This sound is empty.");
    }
}
