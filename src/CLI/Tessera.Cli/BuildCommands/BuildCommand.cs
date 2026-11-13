using Tessera.Runtime.BuildSystem;
using Tessera.Runtime.GameLoop;

namespace Tessera.Cli.BuildCommands;

/// <summary>tessera build &lt;project&gt; [--output dir]</summary>
public static class BuildCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var hostExe = Path.GetFileName(Environment.ProcessPath ?? "tessera.exe");
        // When run in-process from tests, ProcessPath is the test host; fall back to the CLI's own apphost name.
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, hostExe)))
            hostExe = OperatingSystem.IsWindows() ? "tessera.exe" : "tessera";
        var result = GameBuilder.Build(CommandLine.ProjectArg(a), AppContext.BaseDirectory, hostExe, a.Get("output"), output);
        if (!result.Success)
        {
            foreach (var i in result.Issues.Where(i => i.Severity == Tessera.Validation.IssueSeverity.Error)) output.WriteLine(i);
            return ExitCodes.ValidationFailed;
        }
        output.WriteLine($"Run it with: \"{result.Executable}\"");
        return ExitCodes.Ok;
    }
}
