using System.Numerics;
using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;

namespace Tessera.SceneManagement;

/// <summary>Frame timing available to components at play time.</summary>
public sealed class GameTime
{
    /// <summary>Scaled seconds since the previous frame (0 while paused).</summary>
    public float DeltaTime { get; set; }
    /// <summary>Real seconds since the previous frame, ignoring <see cref="TimeScale"/>.</summary>
    public float UnscaledDeltaTime { get; set; }
    /// <summary>Fixed simulation step in seconds (physics, OnFixedUpdate).</summary>
    public float FixedDeltaTime { get; set; } = 1f / 60f;
    /// <summary>Multiplier applied to game time (0 = frozen, 0.5 = slow motion).</summary>
    public float TimeScale { get; set; } = 1f;
    /// <summary>Scaled seconds since the scene started.</summary>
    public double Time { get; set; }
    /// <summary>Number of rendered frames since the scene started.</summary>
    public long FrameCount { get; set; }
}

/// <summary>A service that belongs to one scene. It is not taken along to the next one, unless it says what to take instead.</summary>
public interface ISceneService
{
    /// <summary>What the next scene gets under the same type, or null: made again when something needs it.</summary>
    object? ForNextScene() => null;
}

/// <summary>
/// Runtime services for a playing scene: input, time, physics and assets. Available to components through
/// <see cref="Component.Game"/> while the game runs; null in the editor (edit mode).
/// </summary>
public sealed class GameServices
{
    private readonly Dictionary<Type, object> _services = new();

    public GameServices(IInput? input = null) => Input = input ?? NullInput.Instance;

    /// <summary>Keyboard, mouse, gamepad and named actions/axes (Settings/input.json).</summary>
    public IInput Input { get; set; }
    public GameTime Time { get; } = new();
    /// <summary>2D physics world (set by the runtime at play time; null in the editor).</summary>
    public IPhysicsWorld2D? Physics2D { get; set; }
    /// <summary>3D physics world (set by the runtime for 3D scenes; null otherwise).</summary>
    public Physics3D.IPhysicsWorld3D? Physics3D { get; set; }
    /// <summary>Sound playback (OpenAL in the game window, silent bookkeeping headless).</summary>
    public Audio.IAudioPlayer? Audio { get; set; }
    public AssetDatabase? Assets { get; set; }
    /// <summary>Absolute project root (for loading documents such as animation clips).</summary>
    public string? ProjectRoot { get; set; }
    /// <summary>Game window size in pixels (for screen↔world conversion and camera aspect). The runtime updates it on resize.</summary>
    public Vector2 ScreenSize { get; set; } = new(1280, 720);

    /// <summary>Registers an additional service (e.g. an animation clip library).</summary>
    public void Register<T>(T service) where T : class => _services[typeof(T)] = service;

    /// <summary>Gets a service registered with <see cref="Register{T}"/>, or null.</summary>
    public T? Get<T>() where T : class => _services.TryGetValue(typeof(T), out var s) ? (T)s : null;

    /// <summary>
    /// The services for the next scene of the same game: input, sound, files and everything registered, except what belongs to one scene
    /// (<see cref="ISceneService"/>). The clock starts again at normal speed. The caller adds the physics worlds.
    /// </summary>
    public GameServices ForNextScene()
    {
        var next = new GameServices(Input) { Audio = Audio, Assets = Assets, ProjectRoot = ProjectRoot, ScreenSize = ScreenSize };
        next.Time.FixedDeltaTime = Time.FixedDeltaTime;
        foreach (var (type, service) in _services)
            if ((service is ISceneService own ? own.ForNextScene() : service) is { } kept) next._services[type] = kept;
        return next;
    }

    /// <summary>Converts a screen pixel position (origin top-left) to world coordinates through the main camera.</summary>
    public Vector2 ScreenToWorld(Scene scene, Vector2 screen)
    {
        var cam = CameraMath.FindMainCamera(scene);
        if (cam?.GameObject is null || ScreenSize.X <= 0 || ScreenSize.Y <= 0) return screen;
        var vp = CameraMath.View(scene, cam.GameObject) * CameraMath.Projection(cam, ScreenSize.X / ScreenSize.Y);
        if (!Matrix4x4.Invert(vp, out var inv)) return screen;
        var ndc = new Vector3(screen.X / ScreenSize.X * 2 - 1, 1 - screen.Y / ScreenSize.Y * 2, 0);
        var w = Vector3.Transform(ndc, inv);
        return new Vector2(w.X, w.Y);
    }

    /// <summary>The line into the world under a screen pixel (origin top-left), seen through the main camera. Null without a camera.</summary>
    public (Vector3 From, Vector3 Direction)? ScreenRay(Scene scene, Vector2 screen)
    {
        var cam = CameraMath.FindMainCamera(scene);
        if (cam?.GameObject is null || ScreenSize.X <= 0 || ScreenSize.Y <= 0) return null;
        var vp = CameraMath.View(scene, cam.GameObject) * CameraMath.Projection(cam, ScreenSize.X / ScreenSize.Y);
        if (!Matrix4x4.Invert(vp, out var inv)) return null;
        Vector3 At(float depth)
        {
            var p = Vector4.Transform(new Vector4(screen.X / ScreenSize.X * 2 - 1, 1 - screen.Y / ScreenSize.Y * 2, depth, 1), inv);
            return new Vector3(p.X, p.Y, p.Z) / p.W;
        }
        var (near, far) = (At(0), At(1));
        return far - near is var d && d.LengthSquared() > 1e-12f ? (near, Vector3.Normalize(d)) : null;
    }
}
