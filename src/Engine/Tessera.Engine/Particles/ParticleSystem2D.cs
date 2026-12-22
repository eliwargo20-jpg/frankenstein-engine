using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Particles;

/// <summary>
/// Plays a <see cref="ParticleEffect"/> at its object. The effect itself is an asset, so many objects can share one; the
/// sliders here change how it looks for this object only.
/// </summary>
[ComponentInfo("ParticleSystem2D", Category = "Effects", AllowMultiple = true,
    Description = "Plays a particle effect (fire, smoke, sparks, rain…) at this object. Make and change effects in the Effects workspace.")]
public sealed class ParticleSystem2D : Component, ISpriteSource2D
{
    private readonly ParticleTuning _tuning = new();
    private ParticleEffectLibrary? _library;
    private ParticleSimulation? _simulation;
    private int _revision, _plays;
    private EffectValues _controls = EffectValues.None;
    private bool _controlsChanged;
    private Action<string>? _send;

    [Property("The particle effect to play (Effects/*.effect.json).", AssetType = AssetType.ParticleEffect)]
    public AssetRef Effect { get; set; }

    [Property("Start when the scene starts.")]
    public bool PlayOnStart { get; set; } = true;

    [Property("How many particles appear. 1 = as designed, 2 = twice as many.", Min = 0, Max = 100)]
    public float RateFactor { get => _tuning.Rate; set => _tuning.Rate = Number(value); }

    [Property("Size of new particles. 1 = as designed, 2 = twice as big.", Min = 0, Max = 100)]
    public float SizeFactor { get => _tuning.Size; set => _tuning.Size = Number(value); }

    [Property("Start speed of new particles. 1 = as designed, 2 = twice as fast.", Min = 0, Max = 100)]
    public float SpeedFactor { get => _tuning.Speed; set => _tuning.Speed = Number(value); }

    [Property("How long new particles live. 1 = as designed, 2 = twice as long.", Min = 0.01, Max = 100)]
    public float LifetimeFactor { get => _tuning.Lifetime; set => _tuning.Lifetime = MathF.Max(0.01f, Number(value)); }

    [Property("Tints the whole effect. White = as designed.")]
    public Color Tint { get => _tuning.Tint; set => _tuning.Tint = value; }

    [Property("Values for the controls of the effect, for this object only. Controls that are not set stay as the effect was made.")]
    public EffectValues Controls
    {
        get => _controls;
        set
        {
            value ??= EffectValues.None;
            if (value.Equals(_controls)) return;
            (_controls, _controlsChanged) = (value, true);
        }
    }

    [Property("Remove this object from the scene when the effect is over.")]
    public bool RemoveWhenDone { get; set; }

    [Property("Render layer. Higher layers draw in front.")]
    public int Layer { get; set; }

    [Property("Draw order inside the layer. Higher draws in front.")]
    public int Order { get; set; } = 1;

    private static float Number(float v) => float.IsFinite(v) ? Math.Clamp(v, 0, 100) : 1;

    /// <summary>The running effect; null until it first plays.</summary>
    public ParticleSimulation? Simulation => _simulation;
    public int AliveCount => _simulation?.AliveCount ?? 0;
    /// <summary>Making particles, or some are still visible.</summary>
    public bool IsPlaying => _simulation is { IsPaused: false, IsPlaying: true };

    /// <summary>Like <see cref="IsPlaying"/>, but also true while paused.</summary>
    public bool IsActive => _simulation is { IsPlaying: true };

    /// <summary>Turns new particles on or off without starting over.</summary>
    public bool Emitting
    {
        get => _simulation is { IsEmitting: true, IsHeld: false };
        set
        {
            if (value && _simulation is null) Play();
            if (_simulation is not null) _simulation.IsHeld = !value;
        }
    }

    /// <summary>The control with this name or id. Null when the effect has none like that.</summary>
    public EffectControl? FindControl(string control)
    {
        if (Game is { } game) _library = ParticleEffectLibrary.For(game);
        return _library?.Get(Effect.Id)?.FindControl(control);
    }

    /// <summary>
    /// Changes a control of the effect for this object, also while it plays. Numbers stay inside the range of the control.
    /// Returns false when the effect has no such control or it holds something else.
    /// </summary>
    public bool SetControl(string control, EffectValue value)
    {
        if (FindControl(control) is not { } c || c.Accept(value) is not { } v) return false;
        Controls = Controls.With(c.Id, v);
        return true;
    }

    public bool SetControl(string control, float value) => SetControl(control, EffectValue.Of(value));
    public bool SetControl(string control, Color value) => SetControl(control, EffectValue.Of(value));
    public bool SetControl(string control, bool value) => SetControl(control, EffectValue.Of(value));

    /// <summary>The value a control has for this object. Null when the effect has no such control.</summary>
    public EffectValue? GetControl(string control) => FindControl(control) is { } c ? c.Accept(Controls.Get(c.Id)) ?? c.Accept(c.Value) : null;

    /// <summary>Plays an effect (by name or id) once at a place. The object it makes removes itself. Returns null when there is no such effect.</summary>
    public static ParticleSystem2D? Spawn(Scene scene, string effect, float x, float y, EffectValues? controls = null)
    {
        if (scene.Services is null || !float.IsFinite(x) || !float.IsFinite(y) || FindEffect(scene, effect) is not { } found) return null;
        var o = scene.CreateObject(found.Name);
        o.Transform!.Position = new System.Numerics.Vector3(x, y, 0);
        var system = new ParticleSystem2D { Effect = new AssetRef(found.Id), PlayOnStart = false, RemoveWhenDone = true, Order = 100, Controls = controls ?? EffectValues.None };
        o.AddComponent(system);
        system.Play();
        return system;
    }

    /// <summary>The project's effect with this id or name.</summary>
    public static ParticleEffect? FindEffect(Scene scene, string effect)
    {
        if (scene.Services is not { } game) return null;
        var library = ParticleEffectLibrary.For(game);
        return library.Get(effect) ?? library.All.FirstOrDefault(e => string.Equals(e.Name, effect, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Puts the object at a place in the world.</summary>
    public void MoveTo(float x, float y)
    {
        if (GameObject is not { Scene: { } scene, Transform: { } t } o || !float.IsFinite(x) || !float.IsFinite(y)) return;
        var at = new System.Numerics.Vector3(x, y, scene.GetWorldMatrix(o).M43);
        if (scene.Find(o.ParentId) is { } parent && System.Numerics.Matrix4x4.Invert(scene.GetWorldMatrix(parent), out var inverse)) at = System.Numerics.Vector3.Transform(at, inverse);
        t.Position = at;
    }

    /// <summary>Starts the effect, or goes on after <see cref="Pause"/>.</summary>
    public void Play()
    {
        if (_simulation is { IsPaused: true }) { _simulation.IsPaused = false; return; }
        if (!Ensure()) return;
        _simulation!.Play();
    }

    /// <summary>Stops making particles. The existing ones finish, or disappear at once with <paramref name="clear"/>.</summary>
    public void Stop(bool clear = false)
    {
        if (_simulation is null) return;
        _simulation.IsPaused = false;
        _simulation.Stop(clear);
    }

    public void Pause() { if (_simulation is not null) _simulation.IsPaused = true; }

    /// <summary>Clears all particles and plays from the beginning.</summary>
    public void Restart()
    {
        if (Ensure()) _simulation!.Restart(NextSeed());
    }

    /// <summary>Makes particles now, also when the effect is not playing.</summary>
    public void Emit(int count)
    {
        if (count > 0 && Ensure()) _simulation!.Burst(Math.Min(count, ParticleEffect.MaxParticles), Pose());
    }

    public override void OnStart()
    {
        if (PlayOnStart) Play();
    }

    public override void OnLateUpdate(float deltaTime) // after the object moved
    {
        if (Game is not { } game || _simulation is null) return;
        ApplyControls();
        ParticleBudget.For(game).Track(_simulation, game.Time.FrameCount);
        _simulation.Advance(deltaTime, Pose());
        _simulation.TakeMessages(_send ??= message => VisualScripting.BlockMessageBus.For(game).Broadcast(message));
        if (RemoveWhenDone && !_simulation.IsPlaying && GameObject is { Scene: { } scene } o) scene.Remove(o.Id);
    }

    public override void OnDestroy() => _simulation = null;

    /// <summary>Runs the effect in the editor's scene view, with the editor's version of the effects.</summary>
    public void Preview(ParticleEffectLibrary library, float deltaTime)
    {
        if (Game is not null) return;
        bool changed = !ReferenceEquals(library, _library) || _simulation is null || _revision != library.Revision || _simulation.Program.Effect.Id != Effect.Id;
        _library = library;
        if (changed && (!Ensure() || !_simulation!.IsPlaying)) _simulation?.Play();
        if (_simulation is null) return;
        ApplyControls();
        _simulation.Advance(deltaTime, Pose());
        if (!_simulation.IsPlaying) _simulation.Restart(NextSeed()); // one-time effects repeat while the object is selected
    }

    /// <summary>Ends <see cref="Preview"/>.</summary>
    public void EndPreview()
    {
        if (Game is null) _simulation = null;
    }

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue) => _simulation?.Draw(queue, Layer, Order, owner);

    private EmitterPose Pose()
    {
        var o = GameObject;
        return o?.Scene is { } scene ? new EmitterPose(EmitterPose.From(scene.GetWorldMatrix(o)), Game?.Physics2D, o) : new EmitterPose(System.Numerics.Matrix3x2.Identity);
    }

    /// <summary>Lets the running effect follow <see cref="Controls"/>. However often they were set, this happens once per frame.</summary>
    private void ApplyControls()
    {
        if (!_controlsChanged || _simulation is null || _library is null) return;
        _controlsChanged = false;
        if (_library.ProgramOf(_simulation.Program.Effect.Id, _controls) is { } program) _simulation.Change(program);
    }

    /// <summary>Makes the simulation if there is none yet, or if the effect was changed or swapped.</summary>
    private bool Ensure()
    {
        if (Game is { } game) _library = ParticleEffectLibrary.For(game);
        if (_library is null) return false;
        if (_simulation is not null && _revision == _library.Revision && _simulation.Program.Effect.Id == Effect.Id)
        {
            ApplyControls();
            return true;
        }
        _simulation?.Stop(clear: true);
        _simulation = null;
        _revision = _library.Revision;
        if (_library.ProgramOf(Effect.Id, _controls) is not { } program) return false;
        _controlsChanged = false;
        var budget = Game is { } g ? ParticleBudget.For(g) : null;
        _simulation = new ParticleSimulation(program, NextSeed(), _tuning, budget);
        budget?.Track(_simulation);
        return true;
    }

    private int NextSeed()
    {
        if (_library?.Get(Effect.Id)?.Main.Seed is { } fixedSeed and not 0) return fixedSeed;
        int h = 17;
        foreach (var ch in GameObject?.Id ?? "") h = unchecked(h * 31 + ch);
        foreach (var ch in Id) h = unchecked(h * 31 + ch);
        return unchecked(h + 104729 * ++_plays);
    }

    /// <summary>Reports particle systems without an effect, and values for controls the effect does not have. Missing effects are found by the general asset check.</summary>
    public static void Validate(Scene scene, IssueList issues, AssetDatabase? assets = null)
    {
        var effects = new Dictionary<string, ParticleEffect?>();
        for (int i = 0; i < scene.Objects.Count; i++)
            for (int j = 0; j < scene.Objects[i].Components.Count; j++)
            {
                if (scene.Objects[i].Components[j] is not ParticleSystem2D system) continue;
                var (name, path) = (scene.Objects[i].Name, Serialization.JsonPaths.Component(scene, i, j));
                if (system.Effect.Id is not { } id)
                    issues.Warning(ParticleIssueCodes.NoEffect, $"The particle system on '{name}' has no effect, so it shows nothing.", path + ".effect", "Pick an effect in the Inspector.");
                else if (system.Controls.Count > 0)
                {
                    if (!effects.TryGetValue(id, out var effect)) effects[id] = effect = Read(assets?.Get(id));
                    if (effect is null) continue;
                    foreach (var (control, value) in system.Controls)
                        if (effect.Controls.FirstOrDefault(c => c.Id == control)?.Type != value.Type)
                            issues.Warning(ParticleIssueCodes.UnknownControl, $"'{name}' sets \"{control}\" to {value}, but the effect '{effect.Name}' has no such control.", $"{path}.controls.{control}", "Remove it, or add the control to the effect.");
                }
            }

        static ParticleEffect? Read(AssetEntry? entry)
        {
            if (entry is not { Type: AssetType.ParticleEffect }) return null;
            try { return ParticleEffect.Deserialize(File.ReadAllText(entry.FullPath), new IssueList()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }
}
