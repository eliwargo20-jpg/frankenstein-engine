using System.Text.Json.Nodes;
using Tessera.Runtime.GameLoop;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Cli.Validation;

/// <summary>tessera validate &lt;project&gt; [--json]. Never modifies the project.</summary>
public static class ValidateCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var report = ProjectValidator.Validate(CommandLine.ProjectArg(a));
        if (a.Flag("json")) output.WriteLine(Json.Format(ToJson(report)).TrimEnd());
        else WriteText(report, output);
        return report.IsValid ? ExitCodes.Ok : ExitCodes.ValidationFailed;
    }

    public static JsonObject ToJson(ValidationReport r) => new()
    {
        ["valid"] = r.IsValid,
        ["project"] = r.ProjectName,
        ["path"] = r.ProjectPath,
        ["errors"] = r.ErrorCount,
        ["warnings"] = r.WarningCount,
        ["scenes"] = r.SceneCount,
        ["objects"] = r.ObjectCount,
        ["assets"] = r.AssetCount,
        ["issues"] = new JsonArray(r.Issues.Select(i => (JsonNode)new JsonObject
        {
            ["severity"] = i.Severity.ToString().ToLowerInvariant(),
            ["code"] = i.Code,
            ["file"] = i.File,
            ["path"] = i.JsonPath,
            ["message"] = i.Message,
            ["hint"] = i.Hint,
        }).ToArray()),
    };

    public static void WriteText(ValidationReport r, TextWriter output)
    {
        foreach (var i in r.Issues.OrderByDescending(i => i.Severity)) output.WriteLine(i.ToString());
        if (r.Issues.Count > 0) output.WriteLine();
        var label = r.ProjectName is null ? r.ProjectPath : $"'{r.ProjectName}'";
        output.WriteLine(r.IsValid
            ? $"Project {label} is valid: {r.SceneCount} scene(s), {r.ObjectCount} object(s), {r.AssetCount} asset(s), {r.WarningCount} warning(s)."
            : $"Project {label} has {r.ErrorCount} error(s) and {r.WarningCount} warning(s).");
    }
}
