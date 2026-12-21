using System.Text.RegularExpressions;

namespace Tessera.VisualScripting;

/// <summary>Finds, renames and checks the uses of a script's variables, lists and dictionaries.</summary>
public static class VariableTools
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>One place where a block names a variable.</summary>
    public readonly record struct Use(BlockNode Node, string Input);

    /// <summary>
    /// Every place that names this variable of the script. Inside a custom block that has its own local variable of the
    /// same name, the name means the local one, so those places are left out.
    /// </summary>
    public static List<Use> Uses(BlockScriptDocument doc, string name, BlockLibrary? library = null)
    {
        var uses = new List<Use>();
        foreach (var n in Nodes(doc, name))
            if ((library ?? BlockLibrary.Default).Get(n.Block) is { } def)
                foreach (var input in def.Inputs)
                    if (input.Kind is InputKind.Variable or InputKind.List or InputKind.Dictionary
                        && n.Inputs.TryGetValue(input.Name, out var a) && a.Literal is { } lit && string.Equals(lit.AsText(), name, IgnoreCase))
                        uses.Add(new Use(n, input.Name));
        return uses;
    }

    /// <summary>Why the variable can't get this name, in plain words, or null when it can.</summary>
    public static string? WhyNot(BlockScriptDocument doc, BlockVariable variable, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return "The name can't be empty.";
        if (newName.Length > 64) return "The name can have at most 64 characters.";
        if (newName.Contains('{') || newName.Contains('}')) return "The name can't contain { or }.";
        if (doc.Variables.Any(v => v != variable && string.Equals(v.Name, newName, IgnoreCase)))
            return $"A variable, list or dictionary named '{newName}' already exists in this script.";
        // Renamed blocks inside such a custom block would suddenly mean its local variable.
        if (doc.Functions.FirstOrDefault(f => f.Locals.Any(l => string.Equals(l.Name, newName, IgnoreCase))) is { } hides)
            return $"The custom block '{hides.Name}' has its own variable named '{newName}'.";
        return null;
    }

    /// <summary>
    /// Renames a variable of the script, every block that names it, and {name} in the texts the script writes on
    /// objects. Returns how many places changed. Check <see cref="WhyNot"/> first.
    /// </summary>
    public static int Rename(BlockScriptDocument doc, BlockVariable variable, string newName, BlockLibrary? library = null)
    {
        if (WhyNot(doc, variable, newName) is { } why) throw new ArgumentException(why, nameof(newName));
        var oldName = variable.Name;
        var uses = Uses(doc, oldName, library);
        foreach (var u in uses) u.Node.Inputs[u.Input] = new BlockArg(BlockValue.Text(newName));
        int changed = uses.Count;
        // Only these texts fill in {name}, and they never see a custom block's local variables.
        foreach (var n in doc.AllNodes().Where(n => n.Block is "text.set" or "text.setOf"))
            if (n.Inputs.TryGetValue("text", out var a) && a.Literal is { Type: BlockType.Text } lit && RenameInText(lit.AsText(), oldName, newName) is var text && text != lit.AsText())
            {
                n.Inputs["text"] = new BlockArg(BlockValue.Text(text));
                changed++;
            }
        variable.Name = newName;
        return changed;
    }

    /// <summary>Replaces {old} by {new} in a text that shows variables.</summary>
    public static string RenameInText(string text, string oldName, string newName) =>
        !text.Contains('{') ? text : Regex.Replace(text, @"\{\s*" + Regex.Escape(oldName) + @"\s*\}", _ => "{" + newName + "}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static IEnumerable<BlockNode> Nodes(BlockScriptDocument doc, string name)
    {
        var hidden = new HashSet<BlockNode>(ReferenceEqualityComparer.Instance);
        foreach (var f in doc.Functions.Where(f => f.Locals.Any(l => string.Equals(l.Name, name, IgnoreCase))))
        {
            var only = new BlockScriptDocument();
            only.Functions.Add(f);
            hidden.UnionWith(only.AllNodes());
        }
        return doc.AllNodes().Where(n => !hidden.Contains(n));
    }
}
