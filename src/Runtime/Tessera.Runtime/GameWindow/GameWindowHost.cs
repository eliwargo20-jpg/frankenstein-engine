using System.Collections.Concurrent;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;
using Tessera.Debugging;
using Tessera.Rendering.Rendering2D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;

namespace Tessera.Runtime;

/// <summary>
/// Owns the game window (Silk.NET / OpenGL 3.3), the render loop and the scene runner. Supports pause/resume/stop
/// commands on standard input when launched by the editor.
/// <para>
/// Frame order: window events (keyboard/mouse are written into the input state), then
/// <c>SilkInputAdapter.BeginFrame</c> (gamepads + simulated input script), <c>SceneRunner.Update</c> (fixed steps
/// with physics, OnUpdate, OnLateUpdate), <c>SilkInputAdapter.EndFrame</c> (clears pressed/released edges), render.
/// </para>
/// <para>
/// Keys: F2 toggles the physics debug overlay (collider outlines), F3 logs frame statistics.
/// </para>
/// <para>
/// Deterministic runs: when <see cref="LaunchOptions.ResolveFrameStep"/> returns a step (bounded or scripted runs),
/// every frame simulates exactly that many seconds instead of the measured frame time, so the same project, input
/// script and frame count always produce the same game state and screenshot.
/// </para>
/// </summary>
public sealed class GameWindowHost : IDisposable
{
    private readonly PreparedGame _game;
    private readonly LaunchOptions _options;
    private readonly IWindow _window;
    private readonly ConcurrentQueue<string> _commands = new();
    private readonly FrameStats _stats = new();
    private readonly SceneRunner _runner;
    private GL? _gl;
    private IInputContext? _input;
    private SceneRenderer2D? _renderer;
    private Rendering.Rendering3D.SceneRenderer3D? _renderer3D;
    private Audio.OpenALAudioPlayer? _audio;
    private string _baseTitle;
    private readonly Input.InputState _inputState = new();
    private readonly SilkInputAdapter _inputAdapter;
    private readonly double _frameStep;
    private bool _debugPhysics;
    private bool _closed;

    public GameWindowHost(PreparedGame game, LaunchOptions options)
    {
        NativeLibraries.PreloadIfPathTooLong();
        _game = game;
        _options = options;
        // Input, physics and animation services (shared with headless runs through GameLauncher.CreateServices).
        var services = GameLauncher.CreateServices(game.Project, game.Scene, _inputState);
        // Prepare() already rejected invalid scripts; TryParse keeps a direct caller with a bad script from crashing.
        Input.SimulatedInputScript? script = null;
        if (options.InputScript is not null && !Input.SimulatedInputScript.TryParse(options.InputScript, out script, out var scriptError))
            Log.Error("input", $"Ignoring the simulated input script: {scriptError}");
        _inputAdapter = new SilkInputAdapter(_inputState, script);
        _frameStep = options.ResolveFrameStep(game.Project.Settings.Physics.FixedTimestep);
        _debugPhysics = options.DebugPhysics;
        ConfigureServices?.Invoke(game, services);
        _runner = new SceneRunner(game.Scene, services);
        var ws = game.Project.Settings.Window;
        _baseTitle = string.IsNullOrWhiteSpace(ws.Title) ? game.Project.Name : ws.Title;
        var wo = WindowOptions.Default with
        {
            Title = _baseTitle,
            Size = new Vector2D<int>(ws.Width, ws.Height),
            VSync = ws.VSync,
            WindowBorder = ws.Resizable ? WindowBorder.Resizable : WindowBorder.Fixed,
            API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3)),
        };
        try { _window = Window.Create(wo); }
        catch (PlatformNotSupportedException ex)
        {
            throw new PlatformNotSupportedException($"{ex.Message} Detail: {DiagnoseGlfw()}", ex);
        }
        _window.Load += OnLoad;
        _window.Update += OnUpdate;
        _window.Render += OnRender;
        _window.Closing += OnClosing;
    }

    /// <summary>
    /// Optional hook to add or replace services before the scene starts (input, physics and animation are already set
    /// up when it is called). Set before constructing hosts.
    /// </summary>
    public static Action<PreparedGame, SceneManagement.GameServices>? ConfigureServices { get; set; }

    /// <summary>Explains why GLFW (the window backend) could not start.</summary>
    private static string DiagnoseGlfw()
    {
        try
        {
            var glfw = Silk.NET.GLFW.Glfw.GetApi();
            return glfw.Init() ? "GLFW loaded and initialized; the window could not be created." : "glfwInit() failed (no desktop session or display?).";
        }
        catch (Exception e)
        {
            var msg = e.Message;
            for (var inner = e.InnerException; inner is not null; inner = inner.InnerException) msg += " -> " + inner.Message;
            return $"loading glfw3 failed: {msg}";
        }
    }

    /// <summary>Runs until the window is closed (or a stop command / frame limit is reached).</summary>
    public void Run()
    {
        if (_options.StdinControl) StartStdinReader();
        Log.Info("runtime", $"Starting '{_game.Project.Name}', scene '{_game.Scene.Name}' ({_game.Scene.Objects.Count} objects).");
        _window.Run();
    }

    private void StartStdinReader()
    {
        var t = new Thread(() =>
        {
            try
            {
                string? line;
                while ((line = Console.In.ReadLine()) is not null) _commands.Enqueue(line.Trim().ToLowerInvariant());
                _commands.Enqueue("stop"); // parent closed the pipe: shut down
            }
            catch (IOException) { _commands.Enqueue("stop"); }
        }) { IsBackground = true, Name = "stdin-commands" };
        t.Start();
    }

    private void OnLoad()
    {
        _gl = GL.GetApi(_window);
        _input = _window.CreateInput();
        foreach (var kb in _input.Keyboards)
            kb.KeyDown += (_, key, _) =>
            {
                if (key == Key.F3) Log.Info("stats", _stats.ToString());
                else if (key == Key.F2)
                {
                    _debugPhysics = !_debugPhysics;
                    Log.Info("physics", _debugPhysics ? "Physics debug overlay on." : "Physics debug overlay off.");
                }
            };
        _inputAdapter.Attach(_input);
        // A scripted run must not depend on whether the window happens to have focus, so only live play releases
        // held keys on focus loss.
        if (_inputAdapter.Script is null)
            _window.FocusChanged += focused => { if (!focused) _inputAdapter.OnFocusLost(); };
        UpdateScreenSize(_window.Size);
        _window.Resize += UpdateScreenSize;
        _renderer = new SceneRenderer2D(_gl, _game.Project.Assets);
        _audio = Audio.OpenALAudioPlayer.TryCreate(_game.Project.Assets);
        if (_audio is not null) _runner.Services.Audio = _audio;
        _renderer.DebugOverlay = (scene, queue) =>
        {
            if (_debugPhysics) Physics2D.PhysicsDebugDraw.AddColliders(scene, queue, _runner.Services.Physics2D);
        };
        if (_game.Scene.Dimension == SceneManagement.SceneDimension.ThreeD)
            _renderer3D = new Rendering.Rendering3D.SceneRenderer3D(_gl, _game.Project.Assets);
        if (_frameStep > 0)
            Log.Info("runtime", $"Deterministic run: each frame simulates {_frameStep.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)} s.");
        if (_inputAdapter.Script is { } simulated)
            Log.Info("input", $"Simulated input: {simulated} (last scripted frame {simulated.LastFrame}).");
        Log.Info("runtime", $"OpenGL {_gl.GetStringS(StringName.Version)} on {_gl.GetStringS(StringName.Renderer)}");
        Console.Out.WriteLine("[ready]");
        Console.Out.Flush();
    }

    /// <summary>Keeps <c>GameServices.ScreenSize</c> equal to the window's client size (the space mouse positions use).</summary>
    private void UpdateScreenSize(Vector2D<int> size)
    {
        if (size.X > 0 && size.Y > 0) _runner.Services.ScreenSize = new System.Numerics.Vector2(size.X, size.Y);
    }

    private void OnUpdate(double dt)
    {
        while (_commands.TryDequeue(out var cmd))
        {
            switch (cmd)
            {
                case "pause": _runner.Paused = true; _window.Title = _baseTitle + " (Paused)"; Log.Info("runtime", "Paused."); break;
                case "resume": _runner.Paused = false; _window.Title = _baseTitle; Log.Info("runtime", "Resumed."); break;
                case "stop": Log.Info("runtime", "Stop requested."); _window.Close(); return;
                case "": break;
                default: Log.Warn("runtime", $"Unknown command '{cmd}'. Use pause, resume or stop."); break;
            }
        }
        _inputAdapter.BeginFrame();   // gamepads polled and the simulated script applied for this frame
        _runner.Update((float)(_frameStep > 0 ? _frameStep : dt)); // components read Game.Input
        _inputAdapter.EndFrame();     // clears pressed/released edges and scroll, advances the script frame
    }

    private void OnRender(double dt)
    {
        _stats.Record(dt);
        if (_renderer3D is not null)
        {
            _renderer3D.Render(_game.Scene, _window.FramebufferSize.X, _window.FramebufferSize.Y,
                Tessera.Rendering3D.MeshLibrary.For(_runner.Services), Tessera.Rendering3D.MaterialLibrary.For(_runner.Services));
            _renderer!.RenderOverlay(_game.Scene, _window.FramebufferSize.X, _window.FramebufferSize.Y);
        }
        else
            _renderer!.Render(_game.Scene, _window.FramebufferSize.X, _window.FramebufferSize.Y);
        if (_options.StatsIntervalSeconds > 0 && _stats.ShouldReport(TimeSpan.FromSeconds(_options.StatsIntervalSeconds)))
            Log.Info("stats", $"{_stats} | {_renderer.LastSpriteCount} sprites, {_renderer.LastDrawCalls} draw calls");
        var maxFrames = _options.MaxFrames > 0 ? _options.MaxFrames : _options.ScreenshotPath is not null ? 30 : 0;
        if (maxFrames > 0 && _stats.FrameCount >= maxFrames)
        {
            if (_options.ScreenshotPath is { } shot)
            {
                Rendering.FrameCapture.SavePng(_gl!, _window.FramebufferSize.X, _window.FramebufferSize.Y, shot);
                Log.Info("runtime", $"Screenshot saved to {Path.GetFullPath(shot)}");
            }
            Log.Info("runtime", $"Simulated {_runner.UpdateCount} updates, {_runner.FixedStepCount} fixed steps, {_runner.GameTime.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} s of game time.");
            Log.Info("runtime", _renderer3D is not null
                ? $"Rendered {_stats.FrameCount} frames ({_renderer3D.LastTriangles} triangles, {_renderer3D.LastDrawCalls} draw calls in last frame). Exiting (--frames)."
                : $"Rendered {_stats.FrameCount} frames ({_renderer.LastSpriteCount} sprites, {_renderer.LastDrawCalls} draw calls in last frame). Exiting (--frames).");
            _window.Close();
        }
    }

    private void OnClosing()
    {
        if (_closed) return;
        _closed = true;
        _runner.Shutdown();
        _renderer?.Dispose();
        _renderer = null;
        _renderer3D?.Dispose();
        _renderer3D = null;
        _audio?.Dispose();
        _audio = null;
        _inputAdapter.Dispose();
        _input?.Dispose();
        Log.Info("runtime", "Game closed.");
    }

    public void Dispose() => _window.Dispose();
}
