using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Validation;

namespace Tessera.Animation;

/// <summary>
/// Plays sprite animation clips (<c>Animations/*.anim.json</c>) on the <see cref="SpriteRenderer"/> of the same object:
/// every frame it sets the renderer's <see cref="SpriteRenderer.Sprite"/> to the clip's texture and
/// <see cref="SpriteRenderer.Frame"/> to the current sprite-sheet cell. Gameplay code switches clips through
/// <see cref="IAnimationPlayer.Play"/>.
/// </summary>
/// <remarks>
/// Clips are resolved through, in order: <see cref="Library"/> (set explicitly, e.g. by tools/tests), the
/// <see cref="AnimationLibrary"/> service registered in <c>Game</c>, or a library loaded lazily from
/// <c>Game.ProjectRoot</c> (then registered as a service so other animators share it). Time advances with the scaled
/// frame delta passed to <see cref="OnUpdate"/> multiplied by <see cref="Speed"/>. Bad data never throws: problems are
/// logged once per animator and playback degrades to doing nothing.
/// </remarks>
[ComponentInfo("SpriteAnimator", Category = "2D",
    Description = "Plays a sprite animation clip (Animations/*.anim.json) on the SpriteRenderer of the same object. Gameplay code switches clips with Play(id).")]
public sealed class SpriteAnimator : Component, IAnimationPlayer
{
    private const string LogCategory = "animation";

    private AnimationClip? _clip;
    private double _time;
    private int _step = -1;
    private bool _playing;
    private bool _finished;
    private bool _once; // an animation that repeats was asked to stop at its end
    private int _raisedStep; // the last step whose events were raised, -1 after a start
    private int _starts;     // tells a handler that started another clip apart from one that did not
    private SpriteRenderer? _renderer;
    private bool _warnedNoRenderer;
    private bool _warnedNoLibrary;
    private HashSet<string>? _warnedIds;

    /// <summary>Clip played when the scene starts (asset id of an animation clip document).</summary>
    [Property("Animation clip to play (id from an Animations/*.anim.json file).", AssetType = AssetType.AnimationClip)]
    public AssetRef Clip { get; set; }

    /// <summary>Whether <see cref="Clip"/> starts playing automatically when the scene starts.</summary>
    [Property("Start playing 'clip' automatically when the scene starts.")]
    public bool PlayOnStart { get; set; } = true;

    /// <summary>Playback speed multiplier: 1 = clip rate, 0 = paused, 2 = double speed. Negative values act as 0.</summary>
    [Property("Playback speed multiplier (1 = normal, 0 = paused, 2 = double speed).", Min = 0)]
    public float Speed { get; set; } = 1f;

    /// <summary>Clip library override. When null, the library is resolved from <c>Game</c> (see remarks). Runtime only.</summary>
    public AnimationLibrary? Library { get; set; }

    /// <summary>Clip currently assigned (playing, stopped or finished), or null.</summary>
    public AnimationClip? CurrentClip => _clip;

    /// <inheritdoc />
    public string? CurrentClipId => _clip?.Id;

    /// <inheritdoc />
    public bool IsPlaying => _playing && _clip is not null;

    /// <summary>True once a non-looping clip reached its end (until another clip is played or it is restarted).</summary>
    public bool IsFinished => _finished;

    /// <summary>Index into the current clip's frame list (0-based playback step), or -1 when no clip is assigned.</summary>
    public int CurrentStep => _clip is null ? -1 : _step;

    /// <summary>Sprite-sheet frame index currently shown (an entry of the clip's "frames"), or -1 when no clip is assigned.</summary>
    public int CurrentFrameIndex => _clip is null || (uint)_step >= (uint)_clip.Frames.Length ? -1 : _clip.Frames[_step];

    /// <summary>Seconds into the current playthrough (wraps for looping clips).</summary>
    public double Time => _time;

    /// <summary>Progress through the current playthrough from 0 to 1 (1 when a non-looping clip finished).</summary>
    public float NormalizedTime
    {
        get
        {
            if (_clip is null) return 0f;
            var d = _clip.Duration;
            return d > 0 ? (float)Math.Clamp(_time / d, 0, 1) : 0f;
        }
    }

    /// <summary>How many times the clip has played to its end since it was started (looping clips keep counting).</summary>
    public int Rounds { get; private set; }

    /// <inheritdoc />
    public float Progress => NormalizedTime;

    /// <inheritdoc />
    public bool IsCurrent(string name) => _clip?.Matches(name) == true;

    /// <summary>Raised when playback reaches a frame with an event, with the event's name. Frames that a slow game skips still raise theirs.</summary>
    public event Action<SpriteAnimator, string>? EventReached;

    /// <summary>Raised once when a non-looping clip reaches its end (again after each restart). Never raised by looping clips.</summary>
    public event Action<SpriteAnimator>? Finished;

    /// <inheritdoc />
    public event Action<IAnimationPlayer>? Ended;

    /// <inheritdoc />
    public override void OnStart()
    {
        if (PlayOnStart && _clip is null && !Clip.IsEmpty) Play(Clip.Id);
    }

    /// <inheritdoc />
    public override void OnUpdate(float deltaTime) => Advance(deltaTime);

    /// <summary>
    /// Advances playback by <paramref name="deltaTime"/> seconds (multiplied by <see cref="Speed"/>) and updates the
    /// renderer. Called by <see cref="OnUpdate"/>; tools may call it directly to preview.
    /// </summary>
    public void Advance(float deltaTime)
    {
        var clip = _clip;
        if (clip is null || !_playing) return;
        var renderer = ResolveRenderer();
        if (renderer is null) return;

        float speed = float.IsFinite(Speed) ? Math.Max(0f, Speed) : 0f;
        if (!(deltaTime > 0) || !float.IsFinite(deltaTime) || speed == 0f) { Apply(renderer); return; }

        double duration = clip.Duration;
        if (!(duration > 0)) { Apply(renderer); return; }

        _time += (double)deltaTime * speed;
        if (clip.Loop && !_once)
        {
            int rounds = 0;
            if (_time >= duration)
            {
                var passed = Math.Floor(_time / duration);
                _time -= passed * duration;
                rounds = (int)Math.Min(passed, 1_000_000);
            }
            if (_time >= duration) rounds++; // float guard, like the next line
            if (_time < 0 || _time >= duration) _time = 0;
            _step = clip.GetStepAt(_time);
            Rounds = (int)Math.Min((long)Rounds + rounds, int.MaxValue);
            Apply(renderer);
            RaiseEvents(clip, rounds);
        }
        else if (_time >= duration - 1e-9)
        {
            _time = duration;
            _step = clip.Frames.Length - 1;
            Rounds = 1;
            _playing = false;
            _finished = true;
            Apply(renderer);
            if (RaiseEvents(clip, 0)) RaiseFinished();
        }
        else
        {
            _step = clip.GetStepAt(_time);
            Apply(renderer);
            RaiseEvents(clip, 0);
        }
    }

    /// <summary>Raises the events of all steps since the last call. Returns false when a handler started another clip.</summary>
    private bool RaiseEvents(AnimationClip clip, int rounds)
    {
        int from = _raisedStep, to = _step;
        _raisedStep = to;
        if (clip.Events.Count == 0 || EventReached is null) return true;
        int start = _starts, count = clip.Frames.Length;
        // After a very long frame every event is raised once, not once for every round that was missed.
        long steps = Math.Min((long)rounds * count + to - from, count);
        for (long i = steps - 1; i >= 0; i--)
        {
            int step = (int)(((to - i) % count + count) % count);
            for (int e = 0; e < clip.Events.Count; e++)
            {
                if (clip.Events[e].Frame != step) continue;
                try { EventReached?.Invoke(this, clip.Events[e].Name); }
                catch (Exception ex) { Log.Error(LogCategory, $"SpriteAnimator.EventReached handler threw: {ex.Message}"); }
                if (start != _starts) return false;
            }
        }
        return true;
    }

    /// <inheritdoc />
    public void Play(string? clipId, bool restart = false) => Play(clipId, restart, once: false);

    /// <inheritdoc />
    public void Play(string? clipId, bool restart, bool once)
    {
        if (string.IsNullOrEmpty(clipId))
        {
            Stop();
            _clip = null;
            _once = false;
            _step = -1;
            _time = 0;
            _finished = false;
            _starts++;
            return;
        }

        var library = _clip?.Id == clipId ? null : ResolveLibrary();
        var clip = _clip?.Id == clipId ? _clip : library?.Find(clipId);
        if (_clip is not null && _clip == clip)
        {
            if (once != _once) restart = true; // the same animation, but now it stops or repeats
            _once = once;
            if (restart) Start(_clip);
            else if (!_finished) _playing = true; // continue uninterrupted (resumes after Stop)
            return;
        }

        if (clip is null)
        {
            _warnedIds ??= new HashSet<string>(StringComparer.Ordinal);
            if (_warnedIds.Add(clipId))
            {
                var where = GameObject is null ? "" : $" on '{GameObject.Name}'";
                Log.Warn(LogCategory, library is null
                    ? $"SpriteAnimator{where}: cannot play clip '{clipId}' because no animation library is available."
                    : $"SpriteAnimator{where}: no animation clip with id or name '{clipId}' exists in Animations/; Play ignored.");
            }
            return;
        }
        _once = once;
        Start(clip);
    }

    /// <summary>Plays a clip object directly (e.g. one built in code), bypassing the library. Same semantics as <see cref="Play(string?, bool)"/>.</summary>
    public void PlayClip(AnimationClip clip, bool restart = false)
    {
        if (clip is null) { Play((string?)null); return; }
        if (ReferenceEquals(clip, _clip))
        {
            if (_once) (restart, _once) = (true, false);
            if (restart) Start(clip);
            else if (!_finished) _playing = true;
            return;
        }
        _once = false;
        Start(clip);
    }

    /// <inheritdoc />
    public void Stop() => _playing = false;

    private void Start(AnimationClip clip)
    {
        _clip = clip;
        _time = 0;
        _step = 0;
        _raisedStep = -1;
        _starts++;
        Rounds = 0;
        _finished = false;
        _playing = clip.Frames.Length > 0;
        if (!_playing)
        {
            Log.Warn(LogCategory, $"SpriteAnimator{(GameObject is null ? "" : $" on '{GameObject.Name}'")}: clip '{clip.Id}' has no frames.");
            return;
        }
        var renderer = ResolveRenderer();
        if (renderer is not null)
        {
            renderer.Sprite = new AssetRef(clip.Texture);
            Apply(renderer);
        }
    }

    private void Apply(SpriteRenderer renderer)
    {
        var clip = _clip;
        if (clip is null || (uint)_step >= (uint)clip.Frames.Length) return;
        if (renderer.Sprite.Id != clip.Texture) renderer.Sprite = new AssetRef(clip.Texture);
        renderer.Frame = clip.Frames[_step];
    }

    private void RaiseFinished()
    {
        try { Finished?.Invoke(this); Ended?.Invoke(this); }
        catch (Exception ex) { Log.Error(LogCategory, $"SpriteAnimator.Finished handler threw: {ex.Message}"); }
    }

    private SpriteRenderer? ResolveRenderer()
    {
        var owner = GameObject;
        if (_renderer is not null && _renderer.GameObject == owner && owner is not null) return _renderer;
        _renderer = owner?.GetComponent<SpriteRenderer>();
        if (_renderer is null && !_warnedNoRenderer)
        {
            _warnedNoRenderer = true;
            Log.Warn(LogCategory, $"SpriteAnimator on '{owner?.Name ?? "(detached)"}' has no SpriteRenderer on the same object, so it has nothing to animate. Add a SpriteRenderer.");
        }
        return _renderer;
    }

    private AnimationLibrary? ResolveLibrary()
    {
        if (Library is not null) return Library;
        var game = Game;
        var lib = game?.Get<AnimationLibrary>();
        if (lib is not null) return lib;
        if (game?.ProjectRoot is { Length: > 0 } root)
        {
            var issues = new IssueList();
            lib = AnimationLibrary.Load(root, issues);
            game.Register(lib);
            if (issues.ErrorCount > 0)
                Log.Warn(LogCategory, $"Loaded {lib.Count} animation clip(s) with {issues.ErrorCount} error(s); run 'tessera validate' for details.");
            return lib;
        }
        if (!_warnedNoLibrary)
        {
            _warnedNoLibrary = true;
            Log.Warn(LogCategory, "SpriteAnimator: no animation library is available (no AnimationLibrary service and no project root).");
        }
        return null;
    }
}
