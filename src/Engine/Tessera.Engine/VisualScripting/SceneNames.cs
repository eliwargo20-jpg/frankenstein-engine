using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>Finds, renames and checks the scene names written in blocks ("change scene to …").</summary>
public static class SceneNames
{
    /// <summary>Every place where a block of the script names a scene, with the name. Names that are worked out while the game runs are not in it.</summary>
    public static IEnumerable<(BlockNode Node, string Input, string Name)> Uses(BlockScriptDocument doc, BlockLibrary? library = null) => Uses(doc, library, BlockSuggestion.Scene);

    /// <summary>The same for the names of something else, such as sounds.</summary>
    internal static IEnumerable<(BlockNode Node, string Input, string Name)> Uses(BlockScriptDocument doc, BlockLibrary? library, BlockSuggestion what)
    {
        foreach (var n in doc.AllNodes())
            foreach (var input in (library ?? BlockLibrary.Default).Get(n.Block)?.Inputs ?? [])
                if (input.Suggest == what && (!n.Inputs.TryGetValue(input.Name, out var a) || a.Literal is not null))
                    yield return (n, input.Name, (a?.Literal ?? input.Default).AsText());
    }

    /// <summary>Writes the new name wherever the script names the scene. Returns how many places changed.</summary>
    public static int Rename(BlockScriptDocument doc, string oldName, string newName, BlockLibrary? library = null)
    {
        var uses = Uses(doc, library).Where(u => Same(u.Name, oldName)).ToList();
        foreach (var u in uses) u.Node.Inputs[u.Input] = new BlockArg(BlockValue.Text(newName));
        return uses.Count;
    }

    internal static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Warns about names no scene of the project has: such a block does nothing.</summary>
    internal static void Validate(GameProject project, BlockScriptDocument doc, BlockLibrary library, IssueList issues)
    {
        foreach (var (node, input, name) in Uses(doc, library))
            if (!project.Scenes.Any(s => Same(s.Name, name) || s.Id == name.Trim()))
                issues.Warning(VisualScriptIssueCodes.UnknownScene, $"There is no scene named '{name}', so this block does nothing.",
                    Serialization.Json.JoinKey(node.Path + ".inputs", input), $"The scenes are: {string.Join(", ", project.Scenes.Select(s => s.Name).Take(20))}.");
    }
}
