using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Audio;

/// <summary>Decoded sound: interleaved 16-bit samples.</summary>
public sealed class AudioClipData
{
    public AudioClipData(int channels, int sampleRate, short[] samples)
    {
        if (channels is < 1 or > 2) throw new ArgumentException("Only mono and stereo sounds are supported.");
        if (sampleRate is < 1000 or > 384000) throw new ArgumentException($"Unsupported sample rate {sampleRate}.");
        Channels = channels;
        SampleRate = sampleRate;
        Samples = samples;
    }

    public int Channels { get; }
    public int SampleRate { get; }
    public short[] Samples { get; }
    /// <summary>Length in seconds.</summary>
    public float Length => Samples.Length / (float)(Channels * SampleRate);
}

/// <summary>
/// Turns sound files into <see cref="AudioClipData"/>. WAV (PCM 8/16/24/32-bit and 32-bit float) is built in; the runtime
/// registers more formats (OGG Vorbis). Sound files are untrusted: sizes are limited and bad files throw
/// <see cref="InvalidDataException"/>.
/// </summary>
public static class AudioDecoders
{
    public const long MaxFileBytes = 128L * 1024 * 1024;
    public const int MaxSeconds = 20 * 60;
    private static readonly Dictionary<string, Func<Stream, AudioClipData>> Decoders = new(StringComparer.OrdinalIgnoreCase) { [".wav"] = Wav };

    public static void Register(string extension, Func<Stream, AudioClipData> decoder)
    {
        lock (Decoders) Decoders[extension] = decoder;
    }

    public static bool CanDecode(string path)
    {
        lock (Decoders) return Decoders.ContainsKey(Path.GetExtension(path));
    }

    public static AudioClipData Decode(string path)
    {
        Func<Stream, AudioClipData>? decoder;
        lock (Decoders) Decoders.TryGetValue(Path.GetExtension(path), out decoder);
        if (decoder is null) throw new InvalidDataException($"'{Path.GetExtension(path)}' sounds are not supported yet. Use .wav or .ogg.");
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes) throw new InvalidDataException($"Sound file is larger than {MaxFileBytes / (1024 * 1024)} MB.");
        using var s = File.OpenRead(path);
        return decoder(s);
    }

    /// <summary>RIFF/WAVE decoder (PCM and IEEE float, mono or stereo; more channels are mixed down to stereo).</summary>
    public static AudioClipData Wav(Stream stream)
    {
        using var r = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        if (new string(r.ReadChars(4)) != "RIFF") throw new InvalidDataException("Not a WAV file (missing RIFF header).");
        r.ReadUInt32();
        if (new string(r.ReadChars(4)) != "WAVE") throw new InvalidDataException("Not a WAV file (missing WAVE id).");
        int format = 0, channels = 0, rate = 0, bits = 0;
        byte[]? data = null;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = new string(r.ReadChars(4));
            long size = r.ReadUInt32();
            long next = stream.Position + size + (size & 1);
            if (id == "fmt ")
            {
                format = r.ReadUInt16(); channels = r.ReadUInt16(); rate = (int)r.ReadUInt32();
                r.ReadUInt32(); r.ReadUInt16(); bits = r.ReadUInt16();
                if (format == 0xFFFE && size >= 26) { r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt32(); format = r.ReadUInt16(); } // WAVE_FORMAT_EXTENSIBLE sub-format
            }
            else if (id == "data")
            {
                if (size > MaxFileBytes || size > stream.Length - stream.Position) size = stream.Length - stream.Position;
                data = r.ReadBytes((int)size);
            }
            if (next > stream.Length) break;
            stream.Position = next;
        }
        if (data is null || channels == 0) throw new InvalidDataException("WAV file has no 'fmt ' or 'data' chunk.");
        if (format is not (1 or 3)) throw new InvalidDataException($"WAV encoding {format} is not supported (use PCM or 32-bit float).");
        int bytesPer = bits / 8;
        if (bytesPer is < 1 or > 4 || (format == 3 && bits != 32)) throw new InvalidDataException($"{bits}-bit WAV is not supported.");
        int frames = data.Length / (bytesPer * channels);
        if (rate > 0 && frames / rate > MaxSeconds) throw new InvalidDataException($"Sound is longer than {MaxSeconds / 60} minutes.");
        int outChannels = Math.Min(channels, 2);
        var samples = new short[frames * outChannels];
        for (int f = 0; f < frames; f++)
            for (int c = 0; c < outChannels; c++)
            {
                int o = (f * channels + c) * bytesPer;
                float v = format == 3 ? BitConverter.ToSingle(data, o) : bytesPer switch
                {
                    1 => (data[o] - 128) / 128f,
                    2 => BitConverter.ToInt16(data, o) / 32768f,
                    3 => ((data[o] << 8 | data[o + 1] << 16 | data[o + 2] << 24) >> 8) / 8388608f,
                    _ => BitConverter.ToInt32(data, o) / 2147483648f,
                };
                samples[f * outChannels + c] = (short)Math.Clamp(MathF.Round(v * 32768f), -32768f, 32767f); // 16-bit sounds stay exactly as they are
            }
        return new AudioClipData(outChannels, rate, samples);
    }

    /// <summary>Writes 16-bit PCM WAV (tests, tools).</summary>
    public static byte[] EncodeWav(AudioClipData clip)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataBytes = clip.Samples.Length * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + dataBytes); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)clip.Channels); w.Write(clip.SampleRate);
        w.Write(clip.SampleRate * clip.Channels * 2); w.Write((short)(clip.Channels * 2)); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(dataBytes);
        foreach (var s in clip.Samples) w.Write(s);
        return ms.ToArray();
    }
}

/// <summary>Sounds with a volume of their own, so that a game can turn its music down and keep its effects.</summary>
public enum AudioChannel { Effects, Music }

/// <summary>Options for playing a sound.</summary>
public readonly record struct AudioPlayOptions(float Volume = 1, float Pitch = 1, bool Loop = false, Vector3? Position = null, float MaxDistance = 30, AudioChannel Channel = AudioChannel.Effects)
{
    /// <summary>Normal volume and pitch. Without this, <c>new AudioPlayOptions()</c> would be all zeros, which is silence.</summary>
    public AudioPlayOptions() : this(1) { }
}

/// <summary>
/// Plays sounds at game time (<see cref="GameServices.Audio"/>). The runtime uses OpenAL; headless runs and tests use
/// <see cref="NullAudioPlayer"/>, which tracks what would be playing.
/// </summary>
public interface IAudioPlayer
{
    /// <summary>Starts a sound asset; returns a handle (0 when it could not play).</summary>
    int Play(string clipId, AudioPlayOptions options);
    void Stop(int handle);
    /// <summary>Stops every sound, but for the one with this handle.</summary>
    void StopAll(int except = 0);
    /// <summary>Stops every sound effect that plays this sound asset. Music goes on.</summary>
    void StopClip(string clipId);
    /// <summary>Whether this sound asset can be heard, as an effect or as music.</summary>
    bool IsClipPlaying(string clipId);
    /// <summary>0..1 multiplier applied to every sound of a channel, also to those that are playing.</summary>
    void SetChannelVolume(AudioChannel channel, float volume);
    float GetChannelVolume(AudioChannel channel);
    bool IsPlaying(int handle);
    void SetVolume(int handle, float volume);
    void SetPosition(int handle, Vector3 position);
    /// <summary>Length of a sound asset in seconds (0 when unknown).</summary>
    float GetLength(string clipId);
    /// <summary>0..1 multiplier applied to every sound.</summary>
    float MasterVolume { get; set; }
    Vector3 ListenerPosition { get; set; }
    /// <summary>Called once per frame by the runtime (frees finished voices).</summary>
    void Update(float deltaTime);
}

/// <summary>Silent player: keeps the same bookkeeping as a real one (used headless, in tests, and when no audio device exists).</summary>
public sealed class NullAudioPlayer(AssetDatabase? assets = null) : IAudioPlayer
{
    private readonly Dictionary<int, (string Clip, double Remaining, bool Loop, AudioChannel Channel, float Volume)> _voices = new();
    private readonly float[] _channels = [1, 1];
    private readonly Dictionary<string, float> _lengths = new(StringComparer.Ordinal);
    private int _next = 1;

    /// <summary>Every Play call (clip id, options), for tests.</summary>
    public List<(string Clip, AudioPlayOptions Options)> Played { get; } = new();
    public float MasterVolume { get; set; } = 1;
    public Vector3 ListenerPosition { get; set; }

    public int Play(string clipId, AudioPlayOptions options)
    {
        Played.Add((clipId, options));
        int h = _next++;
        _voices[h] = (clipId, GetLength(clipId) / Math.Max(0.01f, options.Pitch), options.Loop, options.Channel, options.Volume);
        return h;
    }

    public void Stop(int handle) => _voices.Remove(handle);
    public void StopAll(int except = 0) { foreach (var h in _voices.Keys.Where(h => h != except).ToList()) _voices.Remove(h); }
    public void StopClip(string clipId) { foreach (var h in _voices.Where(v => v.Value.Clip == clipId && v.Value.Channel != AudioChannel.Music).Select(v => v.Key).ToList()) _voices.Remove(h); }
    public bool IsPlaying(int handle) => _voices.ContainsKey(handle);
    public bool IsClipPlaying(string clipId) => _voices.Values.Any(v => v.Clip == clipId);
    public void SetVolume(int handle, float volume) { if (_voices.TryGetValue(handle, out var v)) _voices[handle] = v with { Volume = volume }; }
    public void SetChannelVolume(AudioChannel channel, float volume) => _channels[(int)channel] = Math.Clamp(volume, 0, 1);
    public float GetChannelVolume(AudioChannel channel) => _channels[(int)channel];
    /// <summary>What can be heard: the sound, how loud (0..1, without distance), and its channel. For tests.</summary>
    public IEnumerable<(string Clip, float Volume, AudioChannel Channel)> Playing => _voices.Values.Select(v => (v.Clip, v.Volume * _channels[(int)v.Channel] * MasterVolume, v.Channel));
    public void SetPosition(int handle, Vector3 position) { }

    public float GetLength(string clipId)
    {
        if (_lengths.TryGetValue(clipId, out var l)) return l;
        l = 0;
        if (assets?.Get(clipId) is { Type: AssetType.Audio } entry)
            try { l = AudioDecoders.Decode(entry.FullPath).Length; } catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { }
        _lengths[clipId] = l;
        return l;
    }

    public void Update(float deltaTime)
    {
        foreach (var (h, v) in _voices.ToList())
        {
            if (v.Loop) continue;
            var remaining = v.Remaining - deltaTime;
            if (remaining <= 0) _voices.Remove(h); else _voices[h] = v with { Remaining = remaining };
        }
    }
}

/// <summary>Plays a sound asset from this object (sound effects, music). 3D sounds get quieter with distance from the listener.</summary>
[ComponentInfo("AudioSource", Category = "Audio",
    Description = "Plays a sound (.wav or .ogg asset). 'spatial' sounds fade with distance from the AudioListener (or the main camera).")]
public sealed class AudioSource : Component
{
    private int _handle;

    [Property("Sound asset id (.wav or .ogg in Assets/).", AssetType = AssetType.Audio)]
    public AssetRef Clip { get; set; }

    [Property("Loudness 0..1.", Min = 0, Max = 1)]
    public float Volume { get; set; } = 1f;

    [Property("Playback speed and pitch (1 = normal, 2 = an octave higher).", Min = 0.1, Max = 4)]
    public float Pitch { get; set; } = 1f;

    [Property("Repeat until stopped (music, engine hum).")]
    public bool Loop { get; set; }

    [Property("Start playing when the scene starts.")]
    public bool PlayOnStart { get; set; }

    [Property("Which volume it follows: that of the sound effects or that of the music.")]
    public AudioChannel Channel { get; set; }

    [Property("Fade with distance from the listener (3D position).")]
    public bool Spatial { get; set; }

    [Property("Distance at which a spatial sound becomes silent.", Min = 0.1)]
    public float MaxDistance { get; set; } = 30f;

    public bool IsPlaying => _handle != 0 && Game?.Audio is { } a && a.IsPlaying(_handle);

    public override void OnStart()
    {
        if (PlayOnStart) Play();
    }

    /// <summary>Starts (or restarts) the clip.</summary>
    public void Play()
    {
        if (Game?.Audio is not { } audio || Clip.IsEmpty) return;
        if (_handle != 0) audio.Stop(_handle);
        _audio = audio;
        _handle = audio.Play(Clip.Id!, new AudioPlayOptions(Volume, Pitch, Loop, Spatial ? WorldPosition : null, MaxDistance, Channel));
    }

    private IAudioPlayer? _audio;

    public void Stop()
    {
        if (_handle != 0) Game?.Audio?.Stop(_handle);
        _handle = 0;
    }

    public override void OnUpdate(float deltaTime)
    {
        if (_handle != 0 && Spatial && Game?.Audio is { } audio) audio.SetPosition(_handle, WorldPosition);
    }

    /// <summary>A loop ends with its object; a short sound, such as that of a coin that was just taken, is played to its end.</summary>
    public override void OnDestroy()
    {
        if (_handle != 0 && Loop) _audio?.Stop(_handle); // not through Game: a removed object isn't in the scene any more
        _handle = 0;
    }

    private Vector3 WorldPosition => GameObject?.Scene is { } s ? s.GetWorldMatrix(GameObject).Translation : Vector3.Zero;
}

/// <summary>Where the player "hears" from. Without one, the main camera is the listener.</summary>
[ComponentInfo("AudioListener", Category = "Audio", Description = "Spatial sounds are heard from this object's position (default: the main camera).")]
public sealed class AudioListener : Component
{
    [Property("Overall volume 0..1 for the whole game.", Min = 0, Max = 1)]
    public float MasterVolume { get; set; } = 1f;

    /// <summary>The volume the game got from here. It is set again only when it changes, so "set game volume" works in the same scene.</summary>
    internal float? Applied;
}

/// <summary>Updates the listener position each frame (called by the runtime).</summary>
public static class AudioFrame
{
    public static void Update(Scene scene, IAudioPlayer audio, float deltaTime)
    {
        GameObject? listener = null;
        foreach (var o in scene.Objects)
            if (scene.IsActiveInHierarchy(o) && o.GetComponent<AudioListener>() is { } l)
            {
                listener = o;
                if (l.Applied != l.MasterVolume) l.Applied = audio.MasterVolume = l.MasterVolume;
                break;
            }
        listener ??= CameraMath.FindMainCamera(scene)?.GameObject;
        if (listener is not null) audio.ListenerPosition = scene.GetWorldMatrix(listener).Translation;
        if (scene.Services is { } game) game.Get<MusicPlayer>()?.Update(audio, (float)game.Time.UnscaledDeltaTime);
        audio.Update(deltaTime);
    }
}
