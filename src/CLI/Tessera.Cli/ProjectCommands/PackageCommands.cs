using System.Text.Json.Nodes;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Serialization;

namespace Tessera.Cli.ProjectCommands;

/// <summary>tessera templates [--json]</summary>
public static class TemplatesCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        if (a.Flag("json"))
            output.WriteLine(Json.Format(new JsonObject
            {
                ["templates"] = new JsonArray(ProjectTemplates.All.Select(t => (JsonNode)new JsonObject
                {
                    ["id"] = t.Id, ["name"] = t.Name, ["description"] = t.Description, ["howToPlay"] = t.HowToPlay,
                }).ToArray()),
            }).TrimEnd());
        else
            foreach (var t in ProjectTemplates.All) output.WriteLine($"{t.Id,-12} {t.Name}: {t.Description}");
        return ExitCodes.Ok;
    }
}

/// <summary>tessera pack / tessera unpack: portable project packages.</summary>
public static class PackageCommands
{
    public static int Pack(ParsedArgs a, TextWriter output)
    {
        var (project, issues) = ProjectLoader.Open(CommandLine.ProjectArg(a));
        if (project is null)
        {
            foreach (var i in issues.Items) output.WriteLine(i);
            return ExitCodes.ValidationFailed;
        }
        var target = Path.GetFullPath(a.Get("output") ?? GameProject.SafeFileName(project.Name) + ProjectPackage.Extension);
        var count = ProjectPackage.Export(project, target);
        output.WriteLine($"Packed {count} files into {target}");
        return ExitCodes.Ok;
    }

    public static int Unpack(ParsedArgs a, TextWriter output)
    {
        if (a.Positional.Count != 1) throw new UsageException("Usage: tessera unpack <file.frankpack> [--path <dir>]");
        var file = a.Positional[0];
        var project = ProjectPackage.Import(file, a.Get("path") ?? Directory.GetCurrentDirectory());
        output.WriteLine($"Imported '{project.Name}' to {project.RootPath}");
        return ExitCodes.Ok;
    }
}
