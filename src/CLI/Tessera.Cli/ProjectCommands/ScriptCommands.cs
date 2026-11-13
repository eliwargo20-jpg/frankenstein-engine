using System.Text.Json.Nodes;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Scripting;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Cli.ProjectCommands;

/// <summary>tessera compile / tessera trust: C# script commands.</summary>
public static class ScriptCommands
{
    /// <summary>tessera compile &lt;project&gt; [--json]: compiles Scripts/*.cs without running anything.</summary>
    public static int Compile(ParsedArgs a, TextWriter output)
    {
        var project = Open(a);
        var c = ScriptCompiler.Compile(project.RootPath);
        var components = ScriptDeclarations.ComponentNames(project.RootPath).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var trusted = ScriptTrust.IsTrusted(project.RootPath);
        if (a.Flag("json"))
        {
            output.WriteLine(Json.Format(new JsonObject
            {
                ["success"] = c.Success || !c.HasScripts,
                ["files"] = new JsonArray(c.Files.Select(f => (JsonNode)f).ToArray()),
                ["components"] = new JsonArray(components.Select(n => (JsonNode)n).ToArray()),
                ["trusted"] = trusted,
                ["issues"] = new JsonArray(c.Issues.Select(i => (JsonNode)new JsonObject
                {
                    ["severity"] = i.Severity.ToString().ToLowerInvariant(),
                    ["code"] = i.Code,
                    ["file"] = i.File,
                    ["line"] = ScriptCompiler.ParseLocation(i.JsonPath).Line,
                    ["column"] = ScriptCompiler.ParseLocation(i.JsonPath).Column,
                    ["message"] = i.Message,
                    ["hint"] = i.Hint,
                }).ToArray()),
            }).TrimEnd());
        }
        else
        {
            foreach (var i in c.Issues) output.WriteLine(i.ToString());
            if (!c.HasScripts) output.WriteLine("No C# scripts (Scripts/*.cs).");
            else
            {
                output.WriteLine(c.Success
                    ? $"Compiled {c.Files.Count} file(s): {c.Issues.Count(i => i.Severity == IssueSeverity.Warning)} warning(s). Components: {(components.Count == 0 ? "none" : string.Join(", ", components))}."
                    : $"Compilation failed: {c.Issues.Count(i => i.Severity == IssueSeverity.Error)} error(s).");
                output.WriteLine(trusted ? "The project is trusted: its scripts run in 'tessera run' and the editor." : "The project is not trusted: its scripts do not run until 'tessera trust <project>' (or 'tessera run --trust-scripts').");
            }
        }
        return c.Success || !c.HasScripts ? ExitCodes.Ok : ExitCodes.ValidationFailed;
    }

    /// <summary>tessera trust &lt;project&gt; [--revoke]</summary>
    public static int Trust(ParsedArgs a, TextWriter output)
    {
        var project = Open(a);
        if (a.Flag("revoke"))
        {
            ScriptTrust.Revoke(project.RootPath);
            output.WriteLine($"'{project.Name}' is no longer trusted: its C# scripts will not run.");
        }
        else
        {
            ScriptTrust.Trust(project.RootPath);
            output.WriteLine($"'{project.Name}' is now trusted: its C# scripts run in 'tessera run', builds and the editor.");
            output.WriteLine(ScriptTrust.Explanation);
        }
        return ExitCodes.Ok;
    }

    private static GameProject Open(ParsedArgs a)
    {
        var path = CommandLine.ProjectArg(a);
        var (project, issues) = ProjectLoader.Open(path);
        return project ?? throw new UsageException($"Cannot open project '{path}': {string.Join("; ", issues.Items.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message))}");
    }
}
