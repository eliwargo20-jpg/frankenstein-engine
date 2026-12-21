using Tessera.Cli.BuildCommands;
using Tessera.Cli.ProjectCommands;
using Tessera.Cli.RunCommands;
using Tessera.Cli.Validation;
using Tessera.Core;
using Tessera.Runtime.GameLoop;

namespace Tessera.Cli;

/// <summary>Parsed arguments: positional values plus --options (flags have value "true").</summary>
public sealed class ParsedArgs
{
    public List<string> Positional { get; } = [];
    public Dictionary<string, string> Options { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Flag(string name) => Options.TryGetValue(name, out var v) && v != "false";
    public string? Get(string name) => Options.GetValueOrDefault(name);

    /// <summary>Options that take a value; everything else starting with -- is a boolean flag.</summary>
    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
        { "path", "project", "folder", "scene", "scene-file", "frames", "output", "type", "screenshot", "input", "fixed-dt", "script", "category", "template", "language", "from", "breakpoints-file" };

    public static ParsedArgs Parse(IEnumerable<string> args)
    {
        var p = new ParsedArgs();
        var list = args.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var a = list[i];
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                var key = a[2..];
                string value = "true";
                var eq = key.IndexOf('=');
                if (eq >= 0) { value = key[(eq + 1)..]; key = key[..eq]; }
                else if (ValueOptions.Contains(key))
                {
                    if (i + 1 >= list.Count) throw new UsageException($"Option --{key} needs a value.");
                    value = list[++i];
                }
                p.Options[key] = value;
            }
            else p.Positional.Add(a);
        }
        return p;
    }
}

/// <summary>Thrown for invalid command usage (exit code 2).</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>Entry point for all CLI commands. Usable in-process (tests) via <see cref="Execute"/>.</summary>
public static class CommandLine
{
    public const string HelpText = """
        Frankenstein Engine CLI {VERSION}

        Usage: tessera <command> [arguments] [options]

        Commands:
          new <Name> [--path <dir>] [--template <id>]
                                                  Create a new project folder <dir>/<Name> (default: current dir)
          templates [--json]                      List the project templates
          pack <project> [--output <file>]        Save the whole editable project as one .frankpack file
          unpack <file> [--path <dir>]            Import a .frankpack into a new folder (never overwrites)
          validate <project> [--json]             Check every project file; exit code 1 if there are errors
          inspect <project> [--json]              Summarize scenes, objects, components and assets
          run <project> [--scene <id>] [--frames <n>] [--screenshot <file.png>] [--input "<script>"]
                        [--debug-physics] [--fixed-dt <seconds> | --realtime] [--trust-scripts]
                                                  Validate and run the game in a window. --frames quits after n
                                                  frames; --screenshot saves the last frame as PNG and quits
                                                  (after 30 frames unless --frames is given); --input plays
                                                  scripted input by frame, e.g. "Right@0-90; Space@20-24";
                                                  --debug-physics draws collider outlines (F2 toggles them).
                                                  Runs with --frames, --screenshot or --input simulate one physics
                                                  fixedTimestep per frame, so results are reproducible;
                                                  --fixed-dt sets another step, --realtime uses the real clock.
                                                  C# scripts only run in trusted projects; --trust-scripts
                                                  runs them this once (they have full access to your computer)
          compile <project> [--json]              Compile Scripts/*.cs (never runs them) and list errors
          trust <project> [--revoke]              Allow (or stop) running this project's C# scripts
          build <project> [--output <dir>]        Validate and package a runnable game into Builds/<Name>
          import <file> [--project <dir>] [--folder <sub>] [--json]
                                                  Copy a file into Assets/ and create its .meta (prints the asset id)
          components [--json]                     List component types and their properties
          blocks [--json] [--category <name>] [--project <dir>]
                                                  List visual-script blocks (ids, inputs, types, shapes);
                                                  with --project, also the C# blocks of a trusted project
          code <project> --script <id> [--language blocks|csharp]
                                                  Show a block script as code: "blocks" is the block language
                                                  that can be edited, "csharp" (default) a read-only C# view
          code <project> --script <id> --from <file>
                                                  Read block code from a file into the script. Nothing is
                                                  written if the code has errors
          version                                 Print the engine version
          help                                    Show this help

        <project> is a project folder or its .gameproj file. Use --json for machine-readable output.
        Exit codes: 0 success, 1 validation errors, 2 usage error, 3 runtime error.
        Docs for AI agents: AI_DEVELOPMENT_GUIDE.md and docs/ai/ (INPUT.md describes --input scripts)
        """;

    public static int Execute(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(HelpText.Replace("{VERSION}", EngineInfo.Version));
            return args.Length == 0 ? ExitCodes.Usage : ExitCodes.Ok;
        }

        ParsedArgs parsed;
        try { parsed = ParsedArgs.Parse(args.Skip(1)); }
        catch (UsageException ex) { error.WriteLine($"error: {ex.Message}"); return ExitCodes.Usage; }

        Scripting.ScriptingModule.Initialize();
        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "new" => NewCommand.Run(parsed, output),
                "templates" => TemplatesCommand.Run(parsed, output),
                "pack" => PackageCommands.Pack(parsed, output),
                "unpack" => PackageCommands.Unpack(parsed, output),
                "validate" => ValidateCommand.Run(parsed, output),
                "inspect" => InspectCommand.Run(parsed, output),
                "run" => RunCommand.Run(parsed, output),
                "build" => BuildCommand.Run(parsed, output),
                "import" => ImportCommand.Run(parsed, output),
                "components" => ComponentsCommand.Run(parsed, output),
                "blocks" => BlocksCommand.Run(parsed, output),
                "code" => CodeCommand.Run(parsed, output),
                "compile" => ScriptCommands.Compile(parsed, output),
                "trust" => ScriptCommands.Trust(parsed, output),
                "version" or "--version" => Print(output, EngineInfo.Version),
                _ => throw new UsageException($"Unknown command '{args[0]}'. Run 'tessera help'."),
            };
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return ExitCodes.Usage;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            error.WriteLine($"error: {ex.Message}");
            return ExitCodes.ValidationFailed;
        }
    }

    private static int Print(TextWriter w, string s) { w.WriteLine(s); return ExitCodes.Ok; }

    /// <summary>The project argument: first positional, else --project, else the current directory.</summary>
    public static string ProjectArg(ParsedArgs a) => a.Positional.FirstOrDefault() ?? a.Get("project") ?? Directory.GetCurrentDirectory();
}
