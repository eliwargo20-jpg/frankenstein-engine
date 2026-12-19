using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Cli.ProjectCommands;

/// <summary>tessera new &lt;Name&gt; [--path dir]</summary>
public static class NewCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var name = a.Positional.FirstOrDefault() ?? throw new UsageException("Usage: tessera new <Name> [--path <dir>] [--template <id>]");
        var parent = a.Get("path") ?? Directory.GetCurrentDirectory();
        var project = ProjectCreator.Create(parent, name, a.Get("template") ?? ProjectTemplates.DefaultId);
        if (a.Flag("json"))
        {
            output.WriteLine(Json.Format(new JsonObject
            {
                ["projectPath"] = project.RootPath,
                ["projectFile"] = project.ProjectFilePath,
                ["startupScene"] = project.Settings.StartupScene,
                ["scenes"] = new JsonArray(project.Scenes.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name, ["path"] = s.RelativePath }).ToArray()),
            }).TrimEnd());
        }
        else
        {
            output.WriteLine($"Created project '{name}' at {project.RootPath}");
            output.WriteLine($"  Project file:  {Path.GetFileName(project.ProjectFilePath)}");
            foreach (var s in project.Scenes) output.WriteLine($"  Scene:         {s.RelativePath} (id {s.Id})");
            output.WriteLine($"Next: tessera validate \"{project.RootPath}\"  |  tessera run \"{project.RootPath}\"");
        }
        return ExitCodes.Ok;
    }
}

/// <summary>tessera import &lt;file&gt; [--project dir] [--folder sub] [--type Texture]</summary>
public static class ImportCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var file = a.Positional.FirstOrDefault() ?? throw new UsageException("Usage: tessera import <file> [--project <dir>] [--folder <subfolder>]");
        var projectArg = a.Get("project") ?? FindProjectUpwards(Directory.GetCurrentDirectory())
            ?? throw new UsageException("No project found in the current directory or its parents. Pass --project <dir>.");
        var (project, issues) = ProjectLoader.Open(projectArg);
        if (project is null)
        {
            foreach (var i in issues.Items) output.WriteLine(i);
            return ExitCodes.ValidationFailed;
        }
        AssetType? type = null;
        if (a.Get("type") is { } t)
            type = Enum.TryParse<AssetType>(t, true, out var parsed) && parsed != AssetType.Any ? parsed
                : throw new UsageException($"Unknown --type '{t}'. Use Texture, Audio, Model, Font or Other.");
        var entry = project.Assets.Import(file, a.Get("folder"), type);
        if (a.Flag("json"))
            output.WriteLine(Json.Format(new JsonObject { ["id"] = entry.Id, ["type"] = entry.Type.ToString(), ["path"] = entry.RelativePath }).TrimEnd());
        else
        {
            output.WriteLine($"Imported {entry.RelativePath} as {entry.Type}");
            output.WriteLine($"  Asset id: {entry.Id}");
            output.WriteLine($"  Reference it from a component, e.g. SpriteRenderer \"sprite\": \"{entry.Id}\"");
        }
        return ExitCodes.Ok;
    }

    private static string? FindProjectUpwards(string dir)
    {
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
            if (d.GetFiles("*" + EngineInfo.ProjectExtension).Length == 1) return d.FullName;
        return null;
    }
}

/// <summary>tessera inspect &lt;project&gt; [--json]</summary>
public static class InspectCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var (project, issues) = ProjectLoader.Open(CommandLine.ProjectArg(a));
        if (project is null)
        {
            foreach (var i in issues.Items) output.WriteLine(i);
            return ExitCodes.ValidationFailed;
        }

        var scenes = new JsonArray();
        foreach (var info in project.Scenes)
        {
            var sceneIssues = new IssueList();
            var scene = project.LoadSceneFile(info.RelativePath, sceneIssues);
            var sj = new JsonObject
            {
                ["id"] = info.Id,
                ["name"] = info.Name,
                ["path"] = info.RelativePath,
                ["startup"] = info.Id == project.Settings.StartupScene,
                ["errors"] = sceneIssues.ErrorCount,
            };
            if (scene is not null)
            {
                sj["dimension"] = scene.Dimension == SceneManagement.SceneDimension.TwoD ? "2D" : "3D";
                var objs = new JsonArray();
                void Walk(string? parent, int depth)
                {
                    foreach (var o in scene.GetChildren(parent))
                    {
                        objs.Add(new JsonObject
                        {
                            ["id"] = o.Id,
                            ["name"] = o.Name,
                            ["parent"] = o.ParentId,
                            ["depth"] = depth,
                            ["active"] = o.Active,
                            ["components"] = new JsonArray(o.Components.Select(c => (JsonNode)c.TypeName).ToArray()),
                        });
                        if (depth < 64) Walk(o.Id, depth + 1);
                    }
                }
                Walk(null, 0);
                sj["objects"] = objs;
            }
            scenes.Add(sj);
        }

        var assets = new JsonArray(project.Assets.Assets.OrderBy(x => x.RelativePath)
            .Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["type"] = x.Type.ToString(), ["path"] = x.RelativePath }).ToArray());

        var root = new JsonObject
        {
            ["name"] = project.Name,
            ["id"] = project.Settings.Id,
            ["path"] = project.RootPath,
            ["engineVersion"] = project.Settings.EngineVersion,
            ["startupScene"] = project.Settings.StartupScene,
            ["window"] = new JsonObject { ["title"] = project.Settings.Window.Title, ["width"] = project.Settings.Window.Width, ["height"] = project.Settings.Window.Height },
            ["scenes"] = scenes,
            ["assets"] = assets,
        };

        if (a.Flag("json")) { output.WriteLine(Json.Format(root).TrimEnd()); return ExitCodes.Ok; }

        output.WriteLine($"Project  {project.Name}  (id {project.Settings.Id})");
        output.WriteLine($"Path     {project.RootPath}");
        output.WriteLine($"Window   {project.Settings.Window.Title} {project.Settings.Window.Width}x{project.Settings.Window.Height}");
        output.WriteLine();
        output.WriteLine($"Scenes ({project.Scenes.Count}):");
        foreach (var s in scenes.OfType<JsonObject>())
        {
            var star = s["startup"]!.GetValue<bool>() ? " [startup]" : "";
            output.WriteLine($"  {s["name"]} ({s["dimension"] ?? "?"})  id={s["id"]}  {s["path"]}{star}");
            if (s["objects"] is JsonArray objs)
                foreach (var o in objs.OfType<JsonObject>())
                {
                    var indent = new string(' ', 4 + 2 * o["depth"]!.GetValue<int>());
                    var comps = string.Join(", ", o["components"]!.AsArray().Select(c => c!.ToString()));
                    var inactive = o["active"]!.GetValue<bool>() ? "" : " (inactive)";
                    output.WriteLine($"{indent}{o["name"]}{inactive}  [{comps}]  id={o["id"]}");
                }
            if (s["errors"]!.GetValue<int>() > 0) output.WriteLine($"    ! {s["errors"]} error(s): run 'tessera validate'");
        }
        output.WriteLine();
        output.WriteLine($"Assets ({assets.Count}):");
        foreach (var x in assets.OfType<JsonObject>()) output.WriteLine($"  {x["type"],-8} {x["path"]}  id={x["id"]}");
        return ExitCodes.Ok;
    }
}

/// <summary>tessera components [--json]: component reference generated from the live registry.</summary>
public static class ComponentsCommand
{
    public static int Run(ParsedArgs a, TextWriter output)
    {
        var all = ComponentRegistry.Default.All;
        if (a.Flag("json"))
        {
            var arr = new JsonArray(all.Select(d => (JsonNode)new JsonObject
            {
                ["type"] = d.Name,
                ["category"] = d.Category,
                ["description"] = d.Description,
                ["allowMultiple"] = d.AllowMultiple,
                ["required"] = d.Required,
                ["properties"] = new JsonArray(d.Properties.Select(p => (JsonNode)PropertyJson(d, p)).ToArray()),
            }).ToArray());
            output.WriteLine(Json.Format(arr).TrimEnd());
            return ExitCodes.Ok;
        }
        foreach (var d in all)
        {
            output.WriteLine($"{d.Name}  ({d.Category}){(d.Required ? " required" : "")}");
            output.WriteLine($"  {d.Description}");
            foreach (var p in d.Properties)
                output.WriteLine($"    {p.Name,-18} {KindLabel(p),-26} default {Json.WriteValue(p, p.GetValue(d.Create()))?.ToJsonString() ?? "null"}  {p.Description}");
            output.WriteLine();
        }
        return ExitCodes.Ok;
    }

    private static JsonObject PropertyJson(ComponentDescriptor d, PropertyDescriptor p)
    {
        var o = new JsonObject
        {
            ["name"] = p.Name,
            ["kind"] = p.Kind.ToString(),
            ["default"] = Json.WriteValue(p, p.GetValue(d.Create())),
            ["description"] = p.Description,
        };
        if (p.Kind == PropertyKind.Enum) o["values"] = new JsonArray(p.EnumNames.Select(n => (JsonNode)n).ToArray());
        if (p.Kind == PropertyKind.Asset) o["assetType"] = p.AssetType.ToString();
        if (p.Min is { } min) o["min"] = min;
        if (p.Max is { } max) o["max"] = max;
        return o;
    }

    private static string KindLabel(PropertyDescriptor p) => p.Kind switch
    {
        PropertyKind.Enum => string.Join("|", p.EnumNames),
        PropertyKind.Asset => $"asset id ({p.AssetType})",
        PropertyKind.Entity => "object id",
        _ => p.Kind.ToString(),
    };
}
