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
        if (_current is not { } animation || !(deltaTime > 0) || !float.IsFinite(deltaTime)) return;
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

    /// <summary>Forgets what was playing: the model stands like in the editor again. For the editor's preview.</summary>
    public void Reset()
    {
        (_current, _time, _playing, _fading, Rounds) = (null, 0, false, false, 0);
        _changed = true;
    }

    private void Begin(ModelAnimation animation, bool once)
    {
        _fading = _current is not null && BlendSeconds > 0 && _pose is not null;
        if (_fading) { Update(); _pose!.Remember(); }
        (_current, _time, _blended, _playing, _once, Rounds) = (animation, 0, 0, true, once, 0);
        _changed = true;
    }

    private void Update()
    {
        if (!_changed || _pose is null) return;
        _changed = false;
        if (_current is { } a) _pose.Set(a, (float)_time, _fading && BlendSeconds > 0 ? (float)Math.Clamp(_blended / BlendSeconds, 0, 1) : 1);
    }

    /// <summary>How the skeleton stands now, for drawing this mesh. Null when the model has no animations or nothing to show.</summary>
    public ModelPose? PoseFor(Mesh mesh)
    {
        Use(mesh);
        if (_rig is null || _pose is null) return null;
        if (_current is not null) { Update(); return _pose; }
        if (!PlayOnStart) return null;
        // Not started yet: like the first moment of the game.
        if ((Animation.Length > 0 ? _rig.Find(Animation) : _rig.Animations[0]) is not { } first) return null;
        _pose.Set(first, 0);
        _changed = true;
        return _pose;
    }

    private void Use(Mesh mesh)
    {
        if (ReferenceEquals(mesh, _mesh)) return;
        (_mesh, _rig, _changed) = (mesh, mesh.Rig, true);
        _pose = _rig is null ? null : new ModelPose(mesh, _rig);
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
