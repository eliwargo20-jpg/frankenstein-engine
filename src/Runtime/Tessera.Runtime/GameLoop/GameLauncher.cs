using Tessera.Core;
using Tessera.Debugging;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Runtime.GameLoop;

/// <summary>Options for launching a game.</summary>
public sealed class LaunchOptions
{
    /// <summary>Project folder or .gameproj file.</summary>
    public required string ProjectPath { get; init; }
    /// <summary>Scene id to start instead of the project's startupScene.</summary>
    public string? SceneId { get; init; }
    /// <summary>A scene file to load instead (used by the editor to play unsaved changes). With <see cref="SceneId"/> the game starts in
    /// that scene, and this file is used when the game goes to the scene it holds. Must be inside the project's
    /// internal folder or a temp folder; it is parsed with the same validation as project scenes.</summary>
    public string? SceneFile { get; init; }
    /// <summary>Accept "pause", "resume", "stop" commands on standard input (editor play mode).</summary>
    public bool StdinControl { get; init; }
    /// <summary>With <see cref="StdinControl"/>: a file of block breakpoints to set before the first frame (<c>[["scriptId","path"], ...]</c>).</summary>
    public string? BreakpointsFile { get; init; }
    /// <summary>Quit after this many frames (automated tests / smoke runs). 0 = run until closed.</summary>
    public int MaxFrames { get; init; }
    /// <summary>Save a PNG of the last rendered frame here, then exit (after <see cref="MaxFrames"/>, default 30 frames).</summary>
    public string? ScreenshotPath { get; init; }
    /// <summary>Print frame statistics every N seconds (0 = never).</summary>
    public double StatsIntervalSeconds { get; init; } = 5;
    /// <summary>Simulated input script for automated runs (see docs/ai/INPUT.md), e.g. "Right@0-90; Space@20-24". Null = none.</summary>
    public string? InputScript { get; init; }
    /// <summary>Start with the 2D physics debug overlay (collider outlines) visible; F2 toggles it at run time.</summary>
    public bool DebugPhysics { get; init; }
    /// <summary>Run the project's C# scripts even if the project is not in the user's trusted list (<c>--trust-scripts</c>).</summary>
    public bool TrustScripts { get; init; }
    /// <summary>A built game's precompiled scripts (GameScripts.dll); when set, scripts are loaded from it, if it exists, instead of compiled.</summary>
    public string? PrecompiledScripts { get; init; }
    /// <summary>
    /// Seconds of game time simulated per rendered frame, instead of the measured wall-clock time. 0 = automatic:
    /// real time for normal play, and the project's physics fixedTimestep whenever the run is bounded or scripted
    /// (<see cref="MaxFrames"/>, <see cref="ScreenshotPath"/> or <see cref="InputScript"/>), so those runs give the same
    /// result on every machine. A negative value forces real time.
    /// </summary>
    public double FixedDeltaTime { get; init; }

    /// <summary>The per-frame time step to simulate for this run, or 0 to use measured real time.</summary>
    public double ResolveFrameStep(double projectFixedTimestep)
    {
        if (FixedDeltaTime > 0 && double.IsFinite(FixedDeltaTime)) return Math.Min(FixedDeltaTime, 0.25);
        if (FixedDeltaTime < 0) return 0;
        return MaxFrames > 0 || ScreenshotPath is not null || InputScript is not null ? projectFixedTimestep : 0;
    }
}

/// <summary>Exit codes returned by the runtime (and the CLI 'run' command).</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int ValidationFailed = 1;
    public const int Usage = 2;
    public const int RuntimeError = 3;
}

/// <summary>Prepared game: a validated project and the scene to start.</summary>
public sealed record PreparedGame(GameProject Project, Scene Scene)
{
    /// <summary>The scene the editor plays with its unsaved changes, by id. It is used instead of the file whenever the game goes to that scene.</summary>
    public (string Id, string Json)? Unsaved { get; init; }

    /// <summary>Reads a scene from the beginning and checks it. Null or errors in <paramref name="issues"/> mean that it can't be played.</summary>
    public Scene? LoadScene(string id, IssueList issues)
    {
        Scene? scene;
        string file;
        if (Unsaved is { } own && own.Id == id)
        {
            issues.CurrentFile = file = id + EngineInfo.SceneExtension;
            scene = new Serialization.SceneSerializer(null, Project.ScriptComponentNames).Deserialize(own.Json, issues);
            if (scene is not null) Project.UpdatePrefabCopies(scene, issues);
        }
        else
        {
            scene = Project.LoadScene(id, issues);
            file = Project.FindScene(id)?.RelativePath ?? id;
        }
        if (scene is not null) ProjectValidator.ValidateSceneContent(scene, file, Project.Assets, issues);
        return scene;
    }
}

/// <summary>
/// Validates and loads a project for playing, then hands it to the windowed <see cref="GameWindowHost"/>. Loading is
/// separate from the window so it can be tested and so errors are reported before any window opens.
/// </summary>
public static class GameLauncher
{
    /// <summary>File placed next to a built game's executable; its presence makes the executable run the game.</summary>
    public const string ManifestFileName = "game.manifest.json";

    /// <summary>
    /// Loads the project and start scene. Returns null on errors, which are written to <paramref name="issues"/>.
    /// The whole project is validated so the game never starts with broken data.
    /// </summary>
    public static PreparedGame? Prepare(LaunchOptions options, IssueList issues)
    {
        Scripting.ScriptingModule.Initialize();
        // C# scripts first: scenes can only be read with the script component types registered.
        var (preOpen, _) = ProjectLoader.Open(options.ProjectPath);
        if (preOpen is not null)
        {
            if (options.PrecompiledScripts is { } dll)
            {
                if (File.Exists(dll)) Scripting.ScriptHost.Load(File.ReadAllBytes(dll), null, "precompiled", issues);
            }
            else Scripting.ScriptHost.CompileAndLoad(preOpen.RootPath, options.TrustScripts, issues);
        }
        ValidationReport report;
        // A built game runs its precompiled scripts; compiling the copied sources again would only slow the start.
        Scripting.ScriptingModule.SkipValidationCompile = options.PrecompiledScripts is not null;
        try { report = ProjectValidator.Validate(options.ProjectPath); }
        finally { Scripting.ScriptingModule.SkipValidationCompile = false; }
        // When playing an unsaved editor scene, errors in the on-disk copy of that same scene are irrelevant.
        // Compiler results were already reported above.
        var relevant = report.Issues.Where(i => i.Code is not (Scripting.ScriptIssueCodes.CompileError or Scripting.ScriptIssueCodes.CompileWarning)).ToList();
        issues.AddRange(relevant.Where(i => i.Severity != IssueSeverity.Error));
        var errors = relevant.Where(i => i.Severity == IssueSeverity.Error).ToList();

        var (project, openIssues) = ProjectLoader.Open(options.ProjectPath);
        if (project is null) { issues.AddRange(openIssues.Items.Where(i => i.Severity == IssueSeverity.Error)); return null; }

        Scene? scene;
        (string, string)? unsaved = null;
        if (options.SceneFile is not null)
        {
            var sceneIssues = new IssueList { CurrentFile = Path.GetFileName(options.SceneFile) };
            scene = new Serialization.SceneSerializer(null, project.ScriptComponentNames).Deserialize(SafeFile.ReadAllTextLimited(options.SceneFile), sceneIssues);
            if (scene is not null)
            {
                unsaved = (scene.Id, SafeFile.ReadAllTextLimited(options.SceneFile));
                project.UpdatePrefabCopies(scene, sceneIssues);
                ProjectValidator.ValidateSceneContent(scene, Path.GetFileName(options.SceneFile), project.Assets, sceneIssues);
                // Only the played scene matters here (it may be unsaved or newer than its file). Problems in scene files
                // on disk and the startupScene setting are reported as warnings instead of blocking play.
                bool Irrelevant(ValidationIssue e) =>
                    e.Code is IssueCodes.StartupSceneMissing or IssueCodes.NoScenes or IssueCodes.DuplicateSceneId
                    || (e.File?.StartsWith(GameProject.ScenesFolder + "/", StringComparison.Ordinal) ?? false);
                issues.AddRange(errors.Where(Irrelevant).Select(e => e with { Severity = IssueSeverity.Warning }));
                errors.RemoveAll(Irrelevant);
            }
            issues.AddRange(sceneIssues.Items);
            if (scene is not null && options.SceneId is { } first && first != scene.Id)
            {
                var firstIssues = new IssueList();
                scene = new PreparedGame(project, scene).LoadScene(first, firstIssues);
                issues.AddRange(firstIssues.Items);
            }
        }
        else
        {
            var sceneId = options.SceneId ?? project.Settings.StartupScene;
            if (options.SceneId is not null) errors.RemoveAll(e => e.Code == IssueCodes.StartupSceneMissing);
            scene = sceneId is null ? null : project.LoadScene(sceneId, new IssueList());
            if (scene is null && options.SceneId is not null)
                issues.Error(IssueCodes.StartupSceneMissing, $"No scene with id '{options.SceneId}'.",
                    hint: $"Available: {string.Join(", ", project.Scenes.Select(s => s.Id))}.");
        }

        if (options.InputScript is not null && !Input.SimulatedInputScript.TryParse(options.InputScript, out _, out var scriptError))
            issues.Error(Input.InputIssueCodes.InvalidSimulationScript, scriptError!, "--input", "Fix the script syntax; see docs/ai/INPUT.md, section 'Simulated input'.");

        issues.AddRange(errors);
        if (issues.HasErrors || scene is null) return null;
        return new PreparedGame(project, scene) { Unsaved = unsaved };
    }

    /// <summary>
    /// Builds the play-time services for a scene: named input (Settings/input.json over <paramref name="inputState"/>),
    /// the 2D physics world with the project's gravity and fixed timestep, the animation clip library, the asset
    /// database and the screen size from the window settings. The window host and headless runs (tests, tools) share
    /// this method, so a scene behaves the same in both. Problems in input.json or clip files are logged and defaults
    /// are used; this method never throws for bad project data.
    /// </summary>
    public static GameServices CreateServices(GameProject project, Scene scene, Input.InputState inputState)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(inputState);
        var settings = project.Settings;
        var services = new GameServices
        {
            Assets = project.Assets,
            ProjectRoot = project.RootPath,
            ScreenSize = new System.Numerics.Vector2(settings.Window.Width, settings.Window.Height),
        };
        services.Time.FixedDeltaTime = settings.Physics.FixedTimestep;

        var inputIssues = new IssueList();
        var inputMap = Input.InputMap.LoadForProject(project.RootPath, inputIssues);
        LogIssues("input", inputIssues);
        services.Input = new Input.ActionInput(inputState, inputMap);

        services.Register(Saving.SaveStore.ForGame(settings.Name, settings.Id)); // for the Saving blocks

        services.Register<Rendering2D.IImagePixels>(new Tessera.Rendering.Rendering2D.ImagePixelCache(project.Assets)); // for "touching color?"

        CreateWorlds(services, project, scene);

        var animationIssues = new IssueList();
        Animation.AnimationModule.RegisterRuntimeServices(services, project.RootPath, animationIssues);
        LogIssues("animation", animationIssues);

        Audio.OggDecoder.Register();
        services.Audio = new Tessera.Audio.NullAudioPlayer(project.Assets); // the window host swaps in OpenAL when a device exists
        var materialIssues = new IssueList();
        services.Register(Rendering3D.MaterialLibrary.Load(project.RootPath, materialIssues));
        services.Register(new Rendering3D.MeshLibrary());
        LogIssues("material", materialIssues);

        var effectIssues = new IssueList();
        services.Register(Particles.ParticleEffectLibrary.Load(project.RootPath, effectIssues));
        LogIssues("effect", effectIssues);

        var scriptIssues = new IssueList();
        services.Register(VisualScripting.VisualScriptLibrary.Load(project.RootPath, scriptIssues, settings.FastLoops));
        LogIssues("script", scriptIssues);
        return services;
    }

    /// <summary>Gives a scene its own physics worlds.</summary>
    internal static void CreateWorlds(GameServices services, GameProject project, Scene scene)
    {
        var g = project.Settings.Physics.Gravity;
        // Always present at play time: objects with physics can be spawned later, and gameplay code may raycast.
        services.Physics2D = new Physics2D.PhysicsWorld2D(scene, g);
        if (scene.Dimension != SceneDimension.ThreeD) return;
        var g3 = new System.Numerics.Vector3(g.X, g.Y, 0);
        services.Physics3D = project.Settings.Physics.Realistic3D ? new Physics3D.RigidWorld3D(scene, g3) : new Physics3D.PhysicsWorld3D(scene, g3);
    }

    private static void LogIssues(string category, IssueList issues)
    {
        foreach (var i in issues.Items)
            Log.Write(i.Severity switch { IssueSeverity.Error => LogLevel.Error, IssueSeverity.Warning => LogLevel.Warning, _ => LogLevel.Info }, category, i.ToString());
    }

    /// <summary>Validates, loads and runs a game in a window. Blocks until the window closes. Returns an exit code.</summary>
    public static int Run(LaunchOptions options, TextWriter output)
    {
        void Sink(LogEntry e) { lock (output) output.WriteLine($"[{e.Level.ToString().ToLowerInvariant()}] {e.Category}: {e.Message}"); }
        Log.Logged += Sink;
        try
        {
            var issues = new IssueList();
            var game = Prepare(options, issues);
            foreach (var i in issues.Items) output.WriteLine(i.ToString());
            if (game is null)
            {
                output.WriteLine($"Cannot start the game: {issues.ErrorCount} error(s). Run 'tessera validate' for details.");
                return ExitCodes.ValidationFailed;
            }
            try
            {
                using var host = new GameWindowHost(game, options);
                host.Run();
                return ExitCodes.Ok;
            }
            catch (Exception ex)
            {
                output.WriteLine($"[error] runtime: {ex.GetType().Name}: {ex.Message}");
                return ExitCodes.RuntimeError;
            }
        }
        finally { Log.Logged -= Sink; output.Flush(); }
    }

    /// <summary>
    /// If a built-game manifest sits next to the executable, runs that game and returns its exit code; otherwise
    /// returns null. Called first thing by every host executable so a renamed copy of it acts as the game player.
    /// </summary>
    public static int? TryRunPackagedGame(string[] args)
    {
        if (args.Length > 0) return null;
        var manifest = Path.Combine(AppContext.BaseDirectory, ManifestFileName);
        if (!File.Exists(manifest)) return null;
        var gameDir = BuildSystem.GameBuilder.ReadManifestGameFolder(manifest);
        if (gameDir is null) return ExitCodes.Usage;
        var scripts = Path.Combine(gameDir, BuildSystem.GameBuilder.ScriptsAssemblyName);
        return Run(new LaunchOptions
        {
            ProjectPath = gameDir,
            StatsIntervalSeconds = 0,
            PrecompiledScripts = scripts, // also when there are none: a game never compiles, and doesn't have the compiler
        }, Console.Out);
    }
}
