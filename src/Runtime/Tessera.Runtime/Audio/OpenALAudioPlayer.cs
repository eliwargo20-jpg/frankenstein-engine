using System.Numerics;
using Silk.NET.OpenAL;
using Tessera.AssetManagement;
using Tessera.Audio;
using Tessera.Debugging;

namespace Tessera.Runtime.Audio;

/// <summary>
/// Plays sounds through OpenAL Soft. Clips are decoded once and kept as OpenAL buffers; up to <see cref="MaxVoices"/> sounds
/// play at once (the oldest non-looping one is replaced when full). Spatial sounds use OpenAL's distance model with the
/// listener at <see cref="ListenerPosition"/>; other sounds play at the listener.
/// </summary>
public sealed unsafe class OpenALAudioPlayer : IAudioPlayer, IDisposable
{
    public const int MaxVoices = 32;

    private readonly ALContext _alc;
    private readonly AL _al;
    private readonly Device* _device;
    private readonly Context* _context;
    private readonly AssetDatabase? _assets;
    private readonly Dictionary<string, (uint Buffer, float Length)?> _buffers = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (uint Source, bool Loop, float Volume, long Started, string Clip, AudioChannel Channel)> _voices = new();
    private readonly float[] _channels = [1, 1];
    private int _next = 1;
    private long _clock;
    private float _master = 1;
    private Vector3 _listener;

    private OpenALAudioPlayer(ALContext alc, AL al, Device* device, Context* context, AssetDatabase? assets)
    {
        _alc = alc; _al = al; _device = device; _context = context; _assets = assets;
        _al.DistanceModel(DistanceModel.LinearDistanceClamped);
    }

    /// <summary>Opens the default audio device. Returns null (and logs why) when there is none.</summary>
    public static OpenALAudioPlayer? TryCreate(AssetDatabase? assets)
    {
        try
        {
            var alc = ALContext.GetApi(soft: true);
            var al = AL.GetApi(soft: true);
            var device = alc.OpenDevice("");
            if (device == null) { Log.Warn("audio", "No audio output device; sounds are silent."); return null; }
            var context = alc.CreateContext(device, null);
            if (context == null) { alc.CloseDevice(device); Log.Warn("audio", "Could not create an audio context; sounds are silent."); return null; }
            alc.MakeContextCurrent(context);
            Log.Info("audio", "Audio device opened (OpenAL Soft).");
            return new OpenALAudioPlayer(alc, al, device, context, assets);
        }
        catch (Exception ex) when (ex is DllNotFoundException or FileNotFoundException or EntryPointNotFoundException or InvalidOperationException or BadImageFormatException)
        {
            Log.Warn("audio", $"Audio is unavailable ({ex.Message}); sounds are silent.");
            return null;
        }
    }

    public float MasterVolume
    {
        get => _master;
        set { _master = Math.Clamp(value, 0, 1); _al.SetListenerProperty(ListenerFloat.Gain, _master); }
    }

    public Vector3 ListenerPosition
    {
        get => _listener;
        set { _listener = value; _al.SetListenerProperty(ListenerVector3.Position, value.X, value.Y, value.Z); }
    }

    private (uint Buffer, float Length)? Buffer(string clipId)
    {
        if (_buffers.TryGetValue(clipId, out var b)) return b;
        b = null;
        var entry = _assets?.Get(clipId);
        if (entry is null || entry.Type != AssetType.Audio) Log.Warn("audio", $"Sound asset '{clipId}' not found.");
        else
        {
            try
            {
                var clip = AudioDecoders.Decode(entry.FullPath);
                uint buf = _al.GenBuffer();
                _al.BufferData(buf, clip.Channels == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16, clip.Samples, clip.SampleRate);
                b = (buf, clip.Length);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            {
                Log.Error("audio", $"Cannot play '{entry.RelativePath}': {ex.Message}");
            }
        }
        _buffers[clipId] = b;
        return b;
    }

    private const string LooseClip = ":loose";

    /// <summary>Plays a sound that is not a file of the project, such as one that is being edited. It replaces the one before.</summary>
    public int Play(AudioClipData clip, bool loop = false)
    {
        StopClip(LooseClip);
        if (_buffers.Remove(LooseClip, out var old) && old is { } o) _al.DeleteBuffer(o.Buffer);
        uint buf = _al.GenBuffer();
        _al.BufferData(buf, clip.Channels == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16, clip.Samples, clip.SampleRate);
        _buffers[LooseClip] = (buf, clip.Length);
        return Play(LooseClip, new AudioPlayOptions(Loop: loop));
    }

    /// <summary>How far a playing sound is, in seconds.</summary>
    public float PositionOf(int handle)
    {
        if (!_voices.TryGetValue(handle, out var v)) return 0;
        _al.GetSourceProperty(v.Source, SourceFloat.SecOffset, out float seconds);
        return seconds;
    }

    public int Play(string clipId, AudioPlayOptions options)
    {
        if (Buffer(clipId) is not { } buf) return 0;
        if (_voices.Count >= MaxVoices)
        {
            var oldest = _voices.Where(v => !v.Value.Loop).OrderBy(v => v.Value.Started).Select(v => v.Key).FirstOrDefault();
            if (oldest == 0) return 0;
            Stop(oldest);
        }
        uint src = _al.GenSource();
        _al.SetSourceProperty(src, SourceInteger.Buffer, (int)buf.Buffer);
        _al.SetSourceProperty(src, SourceFloat.Gain, Gain(options.Volume, options.Channel));
        _al.SetSourceProperty(src, SourceFloat.Pitch, Math.Clamp(options.Pitch, 0.1f, 4f));
        _al.SetSourceProperty(src, SourceBoolean.Looping, options.Loop);
        if (options.Position is { } p)
        {
            _al.SetSourceProperty(src, SourceBoolean.SourceRelative, false);
            _al.SetSourceProperty(src, SourceVector3.Position, p.X, p.Y, p.Z);
            _al.SetSourceProperty(src, SourceFloat.ReferenceDistance, 1f);
            _al.SetSourceProperty(src, SourceFloat.MaxDistance, Math.Max(1.01f, options.MaxDistance));
            _al.SetSourceProperty(src, SourceFloat.RolloffFactor, 1f);
        }
        else
        {
            _al.SetSourceProperty(src, SourceBoolean.SourceRelative, true);
            _al.SetSourceProperty(src, SourceVector3.Position, 0f, 0f, 0f);
        }
        _al.SourcePlay(src);
        int h = _next++;
        _voices[h] = (src, options.Loop, options.Volume, _clock++, clipId, options.Channel);
        return h;
    }

    public void Stop(int handle)
    {
        if (!_voices.Remove(handle, out var v)) return;
        _al.SourceStop(v.Source);
        _al.DeleteSource(v.Source);
    }

    public void StopAll(int except = 0)
    {
        foreach (var h in _voices.Keys.Where(h => h != except).ToList()) Stop(h);
    }

    public void StopClip(string clipId)
    {
        foreach (var h in _voices.Where(v => v.Value.Clip == clipId && v.Value.Channel != AudioChannel.Music).Select(v => v.Key).ToList()) Stop(h);
    }

    public bool IsClipPlaying(string clipId) => _voices.Any(v => v.Value.Clip == clipId && IsPlaying(v.Key));

    private float Gain(float volume, AudioChannel channel) => Math.Clamp(volume, 0, 1) * _channels[(int)channel];

    public float GetChannelVolume(AudioChannel channel) => _channels[(int)channel];

    public void SetChannelVolume(AudioChannel channel, float volume)
    {
        _channels[(int)channel] = Math.Clamp(volume, 0, 1);
        foreach (var v in _voices.Values)
            if (v.Channel == channel) _al.SetSourceProperty(v.Source, SourceFloat.Gain, Gain(v.Volume, channel));
    }

    public bool IsPlaying(int handle)
    {
        if (!_voices.TryGetValue(handle, out var v)) return false;
        _al.GetSourceProperty(v.Source, GetSourceInteger.SourceState, out int state);
        return state == (int)SourceState.Playing;
    }

    public void SetVolume(int handle, float volume)
    {
        if (!_voices.TryGetValue(handle, out var v)) return;
        _voices[handle] = v with { Volume = volume };
        _al.SetSourceProperty(v.Source, SourceFloat.Gain, Gain(volume, v.Channel));
    }

    public void SetPosition(int handle, Vector3 position)
    {
        if (_voices.TryGetValue(handle, out var v)) _al.SetSourceProperty(v.Source, SourceVector3.Position, position.X, position.Y, position.Z);
    }

    public float GetLength(string clipId) => Buffer(clipId)?.Length ?? 0;

    public void Update(float deltaTime)
    {
        foreach (var h in _voices.Keys.ToList())
            if (!_voices[h].Loop && !IsPlaying(h)) Stop(h);
    }

    public void Dispose()
    {
        StopAll();
        foreach (var b in _buffers.Values) if (b is { } x) _al.DeleteBuffer(x.Buffer);
        _buffers.Clear();
        _alc.MakeContextCurrent(null);
        _alc.DestroyContext(_context);
        _alc.CloseDevice(_device);
        _al.Dispose();
        _alc.Dispose();
    }
}

/// <summary>OGG Vorbis decoding (NVorbis) for <see cref="AudioDecoders"/>.</summary>
public static class OggDecoder
{
    private static int _registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 0) AudioDecoders.Register(".ogg", Decode);
    }

    public static AudioClipData Decode(Stream stream)
    {
        try
        {
            using var reader = new NVorbis.VorbisReader(stream, closeOnDispose: false);
            int channels = reader.Channels, rate = reader.SampleRate;
            if (reader.TotalTime.TotalSeconds > AudioDecoders.MaxSeconds) throw new InvalidDataException($"Sound is longer than {AudioDecoders.MaxSeconds / 60} minutes.");
            int outChannels = Math.Min(channels, 2);
            var samples = new List<short>((int)Math.Min(reader.TotalSamples * outChannels, 50_000_000));
            var buffer = new float[4096 * channels];
            int read;
            while ((read = reader.ReadSamples(buffer, 0, buffer.Length)) > 0)
                for (int i = 0; i + channels <= read; i += channels)
                    for (int c = 0; c < outChannels; c++)
                        samples.Add((short)Math.Clamp(buffer[i + c] * 32767f, -32768f, 32767f));
            return new AudioClipData(outChannels, rate, samples.ToArray());
        }
        catch (Exception ex) when (ex is not InvalidDataException and not OutOfMemoryException)
        {
            throw new InvalidDataException($"Invalid OGG file: {ex.Message}");
        }
    }
}
