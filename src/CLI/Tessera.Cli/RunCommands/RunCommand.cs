using System.Globalization;
using Tessera.Runtime.GameLoop;

namespace Tessera.Cli.RunCommands;

/// <summary>
/// tessera run &lt;project&gt; [--scene id] [--scene-file f] [--frames n] [--screenshot file.png] [--input script]
/// [--debug-physics] [--fixed-dt seconds|--realtime] [--control-stdin [--breakpoints-file f]]
/// </summary>
public static class RunCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        int frames = 0;
        if (a.Get("frames") is { } f && (!int.TryParse(f, NumberStyles.Integer, CultureInfo.InvariantCulture, out frames) || frames < 0))
            throw new UsageException("--frames must be a non-negative whole number.");
        var input = a.Get("input");
        if (input is not null && !Tessera.Input.SimulatedInputScript.TryParse(input, out _, out var scriptError))
            throw new UsageException($"--input: {scriptError} See docs/ai/INPUT.md, section 'Simulated input'.");
        double fixedDt = 0;
        if (a.Get("fixed-dt") is { } fd && (!double.TryParse(fd, NumberStyles.Float, CultureInfo.InvariantCulture, out fixedDt) || !(fixedDt >= 0.001 && fixedDt <= 0.25)))
            throw new UsageException("--fixed-dt must be a number of seconds between 0.001 and 0.25, e.g. 0.016667.");
        if (a.Flag("realtime"))
        {
            if (a.Get("fixed-dt") is not null) throw new UsageException("Use either --fixed-dt or --realtime, not both.");
            fixedDt = -1;
        }
        return GameLauncher.Run(new LaunchOptions
        {
            ProjectPath = CommandLine.ProjectArg(a),
            SceneId = a.Get("scene"),
            SceneFile = a.Get("scene-file"),
            MaxFrames = frames,
            StdinControl = a.Flag("control-stdin"),
            BreakpointsFile = a.Get("breakpoints-file"),
            ScreenshotPath = a.Get("screenshot"),
            InputScript = input,
            DebugPhysics = a.Flag("debug-physics"),
            TrustScripts = a.Flag("trust-scripts"),
            FixedDeltaTime = fixedDt,
        }, output);
    }
}
