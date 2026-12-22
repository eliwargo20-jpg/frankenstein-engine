using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Runtime.SceneRuntime;

/// <summary>
/// Drives a loaded scene at play time. Per frame:
/// 1. OnStart for components that haven't started (checked again before every later pass, so a component activated
/// mid-frame starts before its first callback);
/// 2. zero or more fixed steps: OnFixedUpdate on every component, then <c>Physics2D.Step</c> (which fires collision callbacks);
/// 3. OnUpdate; 4. OnLateUpdate.
/// Independent of windowing so it can run headless in tests. Exceptions in components are logged, never fatal.
/// </summary>
public sealed class SceneRunner
{
    private readonly HashSet<Component> _started = [];
    private readonly List<Component> _active = new(256);
    private double _accumulator;

    public SceneRunner(Scene scene, GameServices? services = null)
    {
        Scene = scene;
        Services = services ?? new GameServices();
        scene.Services = Services;
    }

    public Scene Scene { get; }
    public GameServices Services { get; }
    public bool Paused { get; set; }
    /// <summary>Seconds of unpaused game time since the scene started.</summary>
    public double GameTime => Services.Time.Time;
    public long UpdateCount { get; private set; }
    /// <summary>Fixed steps executed so far.</summary>
    public long FixedStepCount { get; private set; }

    /// <summary>
    /// Maximum fixed steps per frame at <c>TimeScale</c> 1 (prevents a "spiral of death" after a long stall). The limit
    /// grows with <c>TimeScale</c> above 1 so fast-forward stays consistent. When a frame would need more steps, the
    /// frame's delta time is shortened to what the fixed steps cover, so game time, <c>OnUpdate</c> and physics never
    /// drift apart (a warning is logged once).
    /// </summary>
    public int MaxFixedStepsPerFrame { get; set; } = 8;

    private bool _warnedDroppedTime;

    /// <summary>Advances the scene by <paramref name="deltaTime"/> real seconds unless paused.</summary>
    public void Update(float deltaTime)
    {
        var time = Services.Time;
        time.UnscaledDeltaTime = deltaTime;
        if (Paused) { time.DeltaTime = 0; return; }
        if (!float.IsFinite(deltaTime)) deltaTime = 0f;
        var scale = float.IsFinite(time.TimeScale) ? Math.Max(0f, time.TimeScale) : 1f;
        deltaTime = Math.Clamp(deltaTime, 0f, 0.25f) * scale;

        // Keep frame time and fixed-step time consistent: never advance more game time than the allowed steps cover.
        var step = Math.Max(1e-4f, time.FixedDeltaTime);
        int maxSteps = Math.Max(1, MaxFixedStepsPerFrame) * (int)Math.Clamp(MathF.Ceiling(scale), 1f, 64f);
        var budget = (float)Math.Max(0.0, (double)step * maxSteps - _accumulator);
        if (deltaTime > budget)
        {
            if (!_warnedDroppedTime)
            {
                _warnedDroppedTime = true;
                Log.Warn("runtime", $"A frame needed more than {maxSteps} fixed steps; game time was slowed for that frame so physics and frame updates stay in sync.");
            }
            deltaTime = budget;
        }
        time.DeltaTime = deltaTime;

        StartPending();

        _accumulator += deltaTime;
        while (_accumulator >= step)
        {
            StartPending();
            foreach (var c in _active) Safe(c, static (x, dt) => x.OnFixedUpdate(dt), step, "OnFixedUpdate");
            try { Services.Physics2D?.Step(step); }
            catch (Exception ex) { Log.Error("physics", $"Physics step failed: {ex.Message}"); }
            try { Services.Physics3D?.Step(step); }
            catch (Exception ex) { Log.Error("physics", $"3D physics step failed: {ex.Message}"); }
            _accumulator -= step;
            FixedStepCount++;
        }

        StartPending();
        foreach (var c in _active) Safe(c, static (x, dt) => x.OnUpdate(dt), deltaTime, "OnUpdate");
        StartPending();
        foreach (var c in _active) Safe(c, static (x, dt) => x.OnLateUpdate(dt), deltaTime, "OnLateUpdate");

        if (Services.Audio is { } audio)
        {
            try { Tessera.Audio.AudioFrame.Update(Scene, audio, deltaTime); }
            catch (Exception ex) { Log.Error("audio", $"Audio update failed: {ex.Message}"); }
        }
        CleanUpRemoved();
        Services.Get<Tessera.Saving.SaveStore>()?.Update(time.UnscaledDeltaTime);
        time.Time += deltaTime;
        time.FrameCount++;
        UpdateCount++;
    }

    private long _removals;

    /// <summary>OnDestroy for components that were removed, or whose object was, so nothing keeps listening or uses memory for them.</summary>
    private void CleanUpRemoved()
    {
        if (Scene.Removals == _removals) return;
        _removals = Scene.Removals;
        List<Component>? gone = null;
        foreach (var c in _started) if (c.GameObject?.Scene is null) (gone ??= []).Add(c);
        if (gone is null) return;
        foreach (var c in gone)
        {
            _started.Remove(c);
            Destroy(c);
        }
    }

    private static void Destroy(Component c)
    {
        try { c.OnDestroy(); }
        catch (Exception ex) { Log.Error("runtime", $"{c.TypeName}.OnDestroy threw: {ex.Message}"); }
    }

    /// <summary>
    /// Collects the active components and runs OnStart for any that have not started yet, so a component activated or
    /// spawned during a fixed step, a physics callback or OnUpdate always gets OnStart before its next callback.
    /// </summary>
    private void StartPending()
    {
        CollectActive();
        foreach (var c in _active)
            if (_started.Add(c)) Safe(c, static (x, _) => x.OnStart(), 0f, "OnStart");
    }

    /// <summary>Snapshot of components on active objects (components may add/remove objects during callbacks).</summary>
    private void CollectActive()
    {
        _active.Clear();
        foreach (var o in Scene.Objects)
        {
            if (!Scene.IsActiveInHierarchy(o)) continue;
            foreach (var c in o.Components) _active.Add(c);
        }
    }

    private static void Safe(Component c, Action<Component, float> call, float dt, string what)
    {
        if (c.GameObject?.Scene is null) return; // destroyed during this frame
        try { call(c, dt); }
        catch (Exception ex) { Log.Error("runtime", $"{c.TypeName}.{what} on '{c.GameObject?.Name}' threw: {ex.Message}"); }
    }

    /// <summary>Calls OnDestroy on every started component and detaches services.</summary>
    public void Shutdown()
    {
        foreach (var c in _started)
            Destroy(c);
        _started.Clear();
        Services.Get<Tessera.Saving.SaveStore>()?.Flush();
        try { Services.Audio?.StopAll(); } catch (Exception ex) { Log.Error("audio", ex.Message); }
        Scene.Services = null;
    }
}
