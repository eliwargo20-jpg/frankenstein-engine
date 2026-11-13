using System.Text.Json.Nodes;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Cli.ProjectCommands;

/// <summary>tessera blocks [--json] [--category name]: the block catalog from the live registry.</summary>
public static class BlocksCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var category = a.Get("category");
        if (a.Get("project") is { } projectPath)
        {
            var (project, _) = ProjectLoader.Open(projectPath);
            if (project is null) throw new UsageException($"'{projectPath}' is not a Tessera project.");
            var issues = new IssueList();
            if (!Scripting.ScriptHost.CompileAndLoad(project.RootPath, trusted: false, issues))
                foreach (var i in issues.Items.Where(i => i.Severity == IssueSeverity.Error)) output.WriteLine(i.ToString());
        }
        var blocks = BlockLibrary.Default.All
            .Where(b => category is null || string.Equals(b.Category, category, StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => BlockCategories.Order.ToList().IndexOf(b.Category) is var i && i < 0 ? int.MaxValue : i)
            .ToList();
        if (a.Flag("json"))
        {
            var arr = new JsonArray(blocks.Select(b => (JsonNode)new JsonObject
            {
                ["id"] = b.Id,
                ["category"] = b.Category,
                ["color"] = BlockCategories.ColorOf(b.Category),
                ["shape"] = b.Shape.ToString(),
                ["label"] = b.Label,
                ["inputs"] = new JsonArray(b.Inputs.Select(i =>
                {
                    var o = new JsonObject { ["name"] = i.Name, ["type"] = i.Type.ToString().ToLowerInvariant(), ["kind"] = i.Kind.ToString(), ["default"] = Literal(i.Default) };
                    if (i.Options is { Count: > 0 } opts && opts.Count <= 40) o["options"] = new JsonArray(opts.Select(x => (JsonNode)x).ToArray());
                    return (JsonNode)o;
                }).ToArray()),
                ["branches"] = new JsonArray(b.Branches.Select(x => (JsonNode)x).ToArray()),
                ["returns"] = b.ReturnType.ToString().ToLowerInvariant(),
                ["description"] = b.Description,
            }).ToArray());
            output.WriteLine(Json.Format(arr).TrimEnd());
            return ExitCodes.Ok;
        }
        string? current = null;
        foreach (var b in blocks)
        {
            if (b.Category != current) { if (current is not null) output.WriteLine(); output.WriteLine($"{b.Category}:"); current = b.Category; }
            var ins = b.Inputs.Count == 0 ? "" : "  inputs: " + string.Join(", ", b.Inputs.Select(i => $"{i.Name} ({i.Type.ToString().ToLowerInvariant()}, default {i.Default.AsText()})"));
            var br = b.Branches.Count == 0 ? "" : "  branches: " + string.Join(", ", b.Branches);
            output.WriteLine($"  {b.Id,-28} {b.Shape,-8} \"{b.Label}\"{ins}{br}");
        }
        return ExitCodes.Ok;
    }

    private static JsonNode? Literal(BlockValue v) => v.Type switch
    {
        BlockType.Number => v.AsNumber(),
        BlockType.Boolean => v.AsBool(),
        _ => v.AsText(),
    };
}

/// <summary>tessera code &lt;project&gt; --script &lt;id&gt;: the C# view of a block script.</summary>
public static class CodeCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var id = a.Get("script") ?? throw new UsageException("Usage: tessera code <project> --script <id>");
        var (project, issues) = ProjectLoader.Open(CommandLine.ProjectArg(a));
        if (project is null) { foreach (var i in issues.Items) output.WriteLine(i); return ExitCodes.ValidationFailed; }
        var lib = VisualScriptLibrary.Load(project.RootPath, new IssueList());
        var doc = lib.Get(id);
        if (doc is null)
        {
            output.WriteLine($"No block script with id '{id}'. Available: {string.Join(", ", lib.All.Select(d => d.Id))}");
            return ExitCodes.ValidationFailed;
        }
        output.Write(BlockCodeGenerator.Generate(doc));
        return ExitCodes.Ok;
    }
}
