using Avalonia;
using Tessera.Runtime;
using Tessera.Runtime.GameLoop;

namespace Tessera.Editor;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // A renamed copy of this executable inside a game build runs the game directly.
        if (GameLauncher.TryRunPackagedGame(args) is { } packaged) return packaged;

        // Play mode: the editor re-launches itself as an isolated game process.
        if (args.Length >= 2 && args[0] == "--run-game") return RunGame(args);

        NativeLibraries.PreloadIfPathTooLong();
        Scripting.ScriptingModule.Initialize();
        App.Snapshot = VisualScriptEditor.BlockSnapshot.Parse(args);
        var projectToOpen = App.Snapshot is not null ? null : args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        App.StartupProject = projectToOpen;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static int RunGame(string[] args)
    {
        string? sceneFile = null, sceneId = null, inputScript = null, breakpoints = null;
        for (int i = 2; i < args.Length - 1; i++)
        {
            if (args[i] == "--scene-file") sceneFile = args[i + 1];
            else if (args[i] == "--scene") sceneId = args[i + 1];
            else if (args[i] == "--input") inputScript = args[i + 1];
            else if (args[i] == "--breakpoints-file") breakpoints = args[i + 1];
        }
        return GameLauncher.Run(new LaunchOptions
        {
            ProjectPath = args[1],
            SceneFile = sceneFile,
            SceneId = sceneId,
            StdinControl = args.Contains("--control-stdin"),
            InputScript = inputScript,
            BreakpointsFile = breakpoints,
            DebugPhysics = args.Contains("--debug-physics"),
            TrustScripts = args.Contains("--trust-scripts"),
        }, Console.Out);
    }
}
