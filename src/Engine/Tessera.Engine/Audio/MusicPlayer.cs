using Tessera.SceneManagement;

namespace Tessera.Audio;

/// <summary>
/// The game's music: one sound that repeats, fades in and out, and goes on when the game goes to another scene. A service of the
/// whole game, so it is taken along to the next scene.
/// </summary>
public sealed class MusicPlayer
{
    private sealed class Track
    {
        public required int Handle;
        public required string Clip;
        public float Level, Target = 1;
        /// <summary>How much the level changes in a second.</summary>
        public float Speed;
    }

    private Track? _now;
    private readonly List<Track> _ending = new();

    public static MusicPlayer For(GameServices game)
    {
        if (game.Get<MusicPlayer>() is { } p) return p;
        game.Register(p = new MusicPlayer());
        return p;
    }

    /// <summary>The sound that is played as music, or null.</summary>
    public string? Clip => _now?.Clip;
    /// <summary>What <see cref="IAudioPlayer.Play"/> gave for the music, or 0.</summary>
    public int Handle => _now?.Handle ?? 0;

    /// <summary>Plays a sound as music. Other music fades out meanwhile. Music that is playing already goes on without a break.</summary>
    public void Play(IAudioPlayer audio, string clip, float fadeSeconds)
    {
        if (_now is { } now && now.Clip == clip && audio.IsPlaying(now.Handle)) { Aim(now, 1, fadeSeconds); return; }
        Stop(audio, fadeSeconds);
        bool fades = fadeSeconds > 0;
        int handle = audio.Play(clip, new AudioPlayOptions(fades ? 0 : 1, Loop: true, Channel: AudioChannel.Music));
        if (handle == 0) return;
        _now = new Track { Handle = handle, Clip = clip, Level = fades ? 0 : 1 };
        Aim(_now, 1, fadeSeconds);
    }

    public void Stop(IAudioPlayer audio, float fadeSeconds)
    {
        if (_now is not { } now) return;
        _now = null;
        if (!(fadeSeconds > 0)) { audio.Stop(now.Handle); return; }
        Aim(now, 0, fadeSeconds);
        _ending.Add(now);
    }

    private static void Aim(Track t, float target, float seconds)
    {
        t.Target = target;
        t.Speed = seconds > 0 ? 1 / seconds : float.PositiveInfinity;
    }

    /// <summary>Moves the fades on. <paramref name="dt"/> is real time: music fades just as fast in slow motion.</summary>
    public void Update(IAudioPlayer audio, float dt)
    {
        if (_now is { } now) Fade(audio, now, dt);
        for (int i = _ending.Count - 1; i >= 0; i--)
        {
            Fade(audio, _ending[i], dt);
            if (_ending[i].Level > 0) continue;
            audio.Stop(_ending[i].Handle);
            _ending.RemoveAt(i);
        }
    }

    private static void Fade(IAudioPlayer audio, Track t, float dt)
    {
        if (t.Level == t.Target || !(dt > 0)) return;
        float step = t.Speed * dt;
        t.Level = t.Level < t.Target ? MathF.Min(t.Target, t.Level + step) : MathF.Max(t.Target, t.Level - step);
        audio.SetVolume(t.Handle, t.Level);
    }

    /// <summary>Forgets the music after all sounds were stopped.</summary>
    public void Clear() { _now = null; _ending.Clear(); }

    /// <summary>The scene ends: every sound stops, and the music goes on.</summary>
    public void EndScene(IAudioPlayer audio)
    {
        _ending.Clear();
        audio.StopAll(except: Handle);
    }
}
