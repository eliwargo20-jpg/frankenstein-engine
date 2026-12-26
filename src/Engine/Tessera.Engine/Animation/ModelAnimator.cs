using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Rendering3D;

namespace Tessera.Animation;

/// <summary>
/// Plays the animations of a 3D model (skeletons and moving parts of a .glb or .gltf file) on the <see cref="MeshRenderer"/> of the same
/// object. A new animation fades in over <see cref="BlendSeconds"/>. The renderers ask for the pose with <see cref="PoseFor"/>.
/// </summary>
[ComponentInfo("ModelAnimator", Category = "3D",
    Description = "Plays the animations of a 3D model (.glb or .gltf) on the MeshRenderer of the same object, such as walking. Blocks switch to another animation with \"play animation\".")]
public sealed class ModelAnimator : Component, IAnimationPlayer
{
    private const string LogCategory = "animation";

    private ModelRig? _rig;
    private Mesh? _mesh;
    private ModelPose? _pose;
    private ModelAnimation? _current;
    private double _time;
    private double _blended;   // seconds since the current animation began to fade in
    private bool _fading;
    private bool _playing;
    private bool _once;
    private bool _changed = true; // the pose is older than the time
    private ModelAnimation? _shown; // what the pose was made from

    /// <summary>An animation that plays on a part of the body.</summary>
    private sealed class Layer
    {
        public required ModelAnimation Animation;
        public required int Part;
        public required bool[] Nodes;
        public bool Once, Ending;
        public double Time;
        public float Share; // it fades in and out
    }

    private readonly List<Layer> _layers = []; // a hand after its arm, so that it wins
    private readonly List<ModelAnimation> _over = [];
    private ModelLayer[] _drawn = [];
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What plays when the scene starts. In the editor the model stands like the start of it.</summary>
    [Property("Animation that plays when the scene starts, such as Idle. Empty = the first one of the model.")]
    public string Animation { get; set; } = "";

    [Property("Start playing 'animation' when the scene starts.")]
    public bool PlayOnStart { get; set; } = true;

    [Property("Playback speed (1 = normal, 0 = paused, 2 = double speed).", Min = 0)]
    public float Speed { get; set; } = 1f;

    [Property("Seconds in which one animation changes into the next. 0 = at once.", Min = 0, Max = 10)]
    public float BlendSeconds { get; set; } = 0.2f;

    public ModelAnimation? Current => _current;
    /// <summary>The model that was last drawn or used.</summary>
    public Mesh? Mesh => _mesh;
    /// <inheritdoc />
    public string? CurrentClipId => _current?.Name;
    /// <inheritdoc />
    public bool IsPlaying => _playing && _current is not null;
    /// <summary>Seconds into the animation.</summary>
    public double Time => _time;
    /// <inheritdoc />
    public int Rounds { get; private set; }
    /// <inheritdoc />
    public float Progress => _current is null ? 0 : _current.Seconds > 0 ? (float)Math.Clamp(_time / _current.Seconds, 0, 1) : Rounds > 0 ? 1 : 0;
    /// <inheritdoc />
    public event Action<IAnimationPlayer>? Ended;
    /// <summary>Raised when an animation that plays once on a part of the body reaches its end.</summary>
    public event Action<ModelAnimation>? PartEnded;

    /// <inheritdoc />
    public bool IsCurrent(string name) => _current?.Matches(name) == true;

    /// <inheritdoc />
    public override void OnStart()
    {
        if (!PlayOnStart || _current is not null || Rig() is not { } rig) return;
        if (Animation.Length > 0) Play(Animation);
        else Begin(rig.Animations[0], once: false);
    }

    /// <inheritdoc />
    public override void OnUpdate(float deltaTime) => Advance(deltaTime);

    /// <summary>Goes on by this time. Called by <see cref="OnUpdate"/>, and by the editor for its preview.</summary>
    public void Advance(float deltaTime)
    {
        if (!(deltaTime > 0) || !float.IsFinite(deltaTime)) return;
        AdvanceLayers(deltaTime);
        if (_current is not { } animation) return;
        if (_fading)
        {
            _blended += deltaTime;
            _changed = true;
            if (_blended >= BlendSeconds) _fading = false;
        }
        float speed = float.IsFinite(Speed) ? Math.Max(0, Speed) : 0;
        if (!_playing || speed == 0) return;
        _changed = true;
        _time += (double)deltaTime * speed;
        if (_time < animation.Seconds) return;
        if (_once)
        {
            _time = animation.Seconds;
            Rounds = 1;
            _playing = false;
            try { Ended?.Invoke(this); }
            catch (Exception ex) { Log.Error(LogCategory, $"What runs after an animation failed: {ex.Message}"); }
            return;
        }
        if (animation.Seconds > 0)
        {
            var rounds = Math.Floor(_time / animation.Seconds);
            _time -= rounds * animation.Seconds;
            Rounds = (int)Math.Min(Rounds + rounds, int.MaxValue);
        }
        else (_time, Rounds) = (0, 1); // a single pose
    }

    /// <inheritdoc />
    public void Play(string? clipId, bool restart = false) => Play(clipId, restart, once: false);

    /// <inheritdoc />
    public void Play(string? clipId, bool restart, bool once)
    {
        if (string.IsNullOrEmpty(clipId)) { Stop(); return; }
        if (_current?.Matches(clipId) == true && !restart && once == _once)
        {
            if (!once || Rounds == 0) _playing = true; // goes on after "stop"
            return;
        }
        if (Rig() is not { } rig) return;
        if (rig.Find(clipId) is { } animation) { Begin(animation, once); return; }
        if (_warned.Add(clipId))
            Log.Warn(LogCategory, $"The model of '{GameObject?.Name}' has no animation '{clipId}'. It has: {string.Join(", ", rig.Animations.Select(a => a.Name))}.");
    }

    /// <inheritdoc />
    public void Stop() => _playing = false;

    /// <summary>
    /// Plays an animation on a part of the body and everything that hangs on it, while the rest goes on: waving with an arm while walking.
    /// Each part has one such animation. It has its own time and always plays at normal speed. Does nothing when it is already playing there.
    /// </summary>
    public void PlayOn(string bodyPart, string animation, bool once)
    {
        if (Rig() is not { } rig) return;
        int part = rig.FindPart(bodyPart);
        if (part < 0)
        {
            if (_warned.Add("part:" + bodyPart)) Log.Warn(LogCategory, $"The model of '{GameObject?.Name}' has no body part '{bodyPart}'. It has: {string.Join(", ", rig.BodyParts)}.");
            return;
        }
        if (rig.Find(animation) is not { } found)
        {
            if (_warned.Add(animation)) Log.Warn(LogCategory, $"The model of '{GameObject?.Name}' has no animation '{animation}'. It has: {string.Join(", ", rig.Animations.Select(a => a.Name))}.");
            return;
        }
        foreach (var l in _layers) if (l.Part == part && !l.Ending && l.Animation == found && l.Once == once) return;
        StopOn(part);
        int at = _layers.FindLastIndex(l => l.Part <= part) + 1;
        _layers.Insert(at, new Layer { Animation = found, Part = part, Nodes = rig.From(part), Once = once, Share = BlendSeconds > 0 ? 0 : 1 });
        _changed = true;
    }

    /// <summary>Ends the animation on this part of the body. It then follows the whole body again. Empty: on every part.</summary>
    public void StopOn(string bodyPart)
    {
        if (string.IsNullOrEmpty(bodyPart)) { foreach (var l in _layers) l.Ending = true; Clear(); }
        else if (_rig?.FindPart(bodyPart) is { } part and >= 0) StopOn(part);
    }

    private void StopOn(int part)
    {
        foreach (var l in _layers) if (l.Part == part) l.Ending = true;
        Clear();
    }

    /// <summary>Forgets what ends and can't be seen any more.</summary>
    private void Clear()
    {
        if (_layers.RemoveAll(l => l.Ending && (l.Share <= 0 || !(BlendSeconds > 0))) > 0) _changed = true;
    }

    /// <summary>True while an animation plays on this part of the body. Empty: on any part.</summary>
    public bool IsPlayingOn(string bodyPart)
    {
        int part = string.IsNullOrEmpty(bodyPart) ? -1 : _rig?.FindPart(bodyPart) ?? -2;
        foreach (var l in _layers) if (!l.Ending && (l.Part == part || string.IsNullOrEmpty(bodyPart))) return true;
        return false;
    }

    private void AdvanceLayers(float deltaTime)
    {
        if (_layers.Count == 0) return;
        _changed = true;
        float step = BlendSeconds > 0 ? deltaTime / BlendSeconds : 1;
        foreach (var l in _layers)
        {
            l.Share = Math.Clamp(l.Share + (l.Ending ? -step : step), 0, 1);
            l.Time += deltaTime;
            if (l.Time < l.Animation.Seconds) continue;
            if (!l.Once && !l.Ending) { l.Time = l.Animation.Seconds > 0 ? l.Time % l.Animation.Seconds : 0; continue; }
            l.Time = l.Animation.Seconds;
            if (l.Ending) continue;
            l.Ending = true;
            _over.Add(l.Animation);
        }
        Clear();
        if (_over.Count == 0) return;
        var over = _over.ToArray(); // what runs now may play something again
        _over.Clear();
        foreach (var a in over)
            try { PartEnded?.Invoke(a); }
            catch (Exception ex) { Log.Error(LogCategory, $"What runs after an animation failed: {ex.Message}"); }
    }

    /// <summary>Forgets what was playing: the model stands like in the editor again. For the editor's preview.</summary>
    public void Reset()
    {
        (_current, _time, _playing, _fading, Rounds) = (null, 0, false, false, 0);
        _layers.Clear();
        _changed = true;
    }

    private void Begin(ModelAnimation animation, bool once)
    {
        _fading = _current is not null && BlendSeconds > 0 && _pose is not null;
        if (_fading) { Update(); _pose!.Remember(); }
        (_current, _time, _blended, _playing, _once, Rounds) = (animation, 0, 0, true, once, 0);
        _changed = true;
    }

    private void Update() => Update(_current);

    private void Update(ModelAnimation? shown)
    {
        if (_pose is null || !_changed && ReferenceEquals(shown, _shown)) return;
        (_changed, _shown) = (false, shown);
        if (_drawn.Length < _layers.Count) _drawn = new ModelLayer[_layers.Count];
        for (int i = 0; i < _layers.Count; i++) _drawn[i] = new ModelLayer(_layers[i].Animation, (float)_layers[i].Time, _layers[i].Share, _layers[i].Nodes);
        _pose.Set(shown, _current is null ? 0 : (float)_time, _fading && BlendSeconds > 0 ? (float)Math.Clamp(_blended / BlendSeconds, 0, 1) : 1, _drawn.AsSpan(0, _layers.Count));
    }

    /// <summary>How the skeleton stands now, for drawing this mesh. Null when the model has no animations or nothing to show.</summary>
    public ModelPose? PoseFor(Mesh mesh)
    {
        Use(mesh);
        if (_rig is null || _pose is null) return null;
        // Not started yet: like the first moment of the game.
        var shown = _current ?? (!PlayOnStart ? null : Animation.Length > 0 ? _rig.Find(Animation) : _rig.Animations[0]);
        if (shown is null && _layers.Count == 0) return null;
        Update(shown);
        return _pose;
    }

    private void Use(Mesh mesh)
    {
        if (ReferenceEquals(mesh, _mesh)) return;
        (_mesh, _rig, _changed) = (mesh, mesh.Rig, true);
        _pose = _rig is null ? null : new ModelPose(mesh, _rig);
        _layers.Clear();
        // Another model, or its file changed: the animation of the same name goes on.
        if (_current is null) return;
        _current = _rig?.Find(_current.Name);
        _fading = false;
        if (_current is null) (_time, _playing) = (0, false);
    }

    /// <summary>Warns about animators that can't show anything, or not what they should start with.</summary>
    public static void ValidateScene(SceneManagement.Scene scene, Validation.IssueList issues, AssetManagement.AssetDatabase assets)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int j = 0; j < o.Components.Count; j++)
            {
                if (o.Components[j] is not ModelAnimator animator) continue;
                var path = Serialization.JsonPaths.Component(scene, i, j);
                if (o.GetComponent<MeshRenderer>() is not { Model.IsEmpty: false } renderer)
                {
                    issues.Warning(Model3DIssueCodes.NothingToAnimate, $"ModelAnimator on '{o.Name}' has no 3D model on the same object, so it has nothing to animate.", path,
                        "Add a MeshRenderer and choose a .glb or .gltf model with animations, or remove the ModelAnimator.");
                    continue;
                }
                if (MeshLibrary.Shared(assets).Get(assets, renderer.Model.Id) is not { } mesh) continue; // the missing model is reported elsewhere
                if (mesh.Rig is not { } rig)
                    issues.Warning(Model3DIssueCodes.NothingToAnimate, $"The model of '{o.Name}' has no animations, so its ModelAnimator does nothing.", path, "Choose a model with animations, or remove the ModelAnimator.");
                else if (animator.Animation.Length > 0 && rig.Find(animator.Animation) is null)
                    issues.Warning(Model3DIssueCodes.UnknownAnimation, $"The model of '{o.Name}' has no animation '{animator.Animation}'.", path + ".animation", $"Use one of: {string.Join(", ", rig.Animations.Select(a => a.Name))}.");
            }
        }
    }

    /// <summary>The skeleton of the model on this object. Says once what is missing.</summary>
    private ModelRig? Rig()
    {
        var renderer = GameObject?.GetComponent<MeshRenderer>();
        if (renderer is { Model.IsEmpty: false } && Game?.Assets is { } assets && MeshLibrary.For(Game).Get(assets, renderer.Model.Id) is { } mesh) Use(mesh);
        if (_rig is not null) return _rig;
        if (_warned.Add("")) Log.Warn(LogCategory, renderer is null || renderer.Model.IsEmpty
            ? $"'{GameObject?.Name}' has a ModelAnimator but no 3D model. Choose a model with animations in its MeshRenderer."
            : $"The model of '{GameObject?.Name}' has no animations, so its ModelAnimator does nothing.");
        return null;
    }
}
