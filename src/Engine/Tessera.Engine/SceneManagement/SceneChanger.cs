namespace Tessera.SceneManagement;

/// <summary>A scene the game can go to.</summary>
public sealed record SceneEntry(string Id, string Name);

/// <summary>
/// The running game's scenes: what they are called, which one is played, and the wish to go to another one. It only keeps the
/// wish and the fade. The runtime loads the scene between two frames, so no script ever sees half of a scene.
/// Blocks and components reach it with <c>Game.Get&lt;SceneChanger&gt;()</c>.
/// </summary>
public sealed class SceneChanger
{
    /// <summary>Longest fade in seconds.</summary>
    public const double MaxFade = 30;

    private enum Phase { None, Darker, Brighter }

    private Phase _phase;
    private double _half, _cover;
    private string? _target;

    public SceneChanger(IEnumerable<SceneEntry> scenes, SceneEntry current)
    {
        // The played scene may be newer than its file: its name counts.
        Scenes = scenes.Where(s => s.Id != current.Id).Append(current).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Current = current;
    }

    public IReadOnlyList<SceneEntry> Scenes { get; }
    /// <summary>The scene that is played now.</summary>
    public SceneEntry Current { get; private set; }
    /// <summary>True from the moment a change is asked for until the other scene is there.</summary>
    public bool IsChanging => _target is not null;
    /// <summary>How much of the picture the fade covers: 0 = nothing, 1 = everything is black.</summary>
    public float Cover => (float)_cover;
    /// <summary>The game asked to be closed.</summary>
    public bool CloseRequested { get; private set; }

    /// <summary>The scene with this name (upper and lower case are the same) or id, or null.</summary>
    public SceneEntry? Find(string? nameOrId)
    {
        var key = nameOrId?.Trim() ?? "";
        if (key.Length == 0) return null;
        return Scenes.FirstOrDefault(s => s.Name.Trim() == key)
            ?? Scenes.FirstOrDefault(s => string.Equals(s.Name.Trim(), key, StringComparison.OrdinalIgnoreCase))
            ?? Scenes.FirstOrDefault(s => s.Id == key);
    }

    /// <summary>
    /// Goes to another scene before the next frame, or after getting dark for half of <paramref name="fadeSeconds"/>. Going to the
    /// current scene starts it again. Asking for the same scene again while it is on its way changes nothing, and asking for another
    /// one replaces it. False when there is no such scene.
    /// </summary>
    public bool Change(string nameOrId, double fadeSeconds = 0)
    {
        if (Find(nameOrId) is not { } scene) return false;
        if (_target == scene.Id) return true;
        bool alreadyGettingDark = _target is not null && _phase == Phase.Darker;
        _target = scene.Id;
        if (alreadyGettingDark) return true;
        _half = double.IsFinite(fadeSeconds) ? Math.Clamp(fadeSeconds, 0, MaxFade) / 2 : 0;
        _phase = Phase.Darker;
        return true;
    }

    /// <summary>Starts the current scene again.</summary>
    public void Restart(double fadeSeconds = 0) => Change(Current.Id, fadeSeconds);

    /// <summary>Closes the game after this frame.</summary>
    public void Close() => CloseRequested = true;

    /// <summary>Called by the runtime before each frame. Returns the id of the scene to load now, or null.</summary>
    public string? Advance(double seconds)
    {
        double step = _half > 0 ? Math.Max(0, seconds) / _half : 1;
        if (_phase == Phase.Brighter)
        {
            _cover = Math.Max(0, _cover - step);
            if (_cover <= 0) _phase = Phase.None;
        }
        else if (_phase == Phase.Darker)
        {
            _cover = _half > 0 ? Math.Min(1, _cover + step) : _cover;
            if (_half <= 0 || _cover >= 1) return _target;
        }
        return null;
    }

    /// <summary>Called by the runtime when the scene from <see cref="Advance"/> is there, or could not be loaded (then the old one goes on).</summary>
    public void Finished(bool loaded)
    {
        if (loaded && Scenes.FirstOrDefault(s => s.Id == _target) is { } arrived) Current = arrived;
        _target = null;
        _phase = _cover > 0 ? Phase.Brighter : Phase.None;
    }
}
