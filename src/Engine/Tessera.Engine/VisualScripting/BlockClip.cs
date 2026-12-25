using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>
/// Copied blocks as they travel over the clipboard to the same or another script. The variables and custom blocks they use come
/// along, and are added where a script doesn't have them.
/// </summary>
public sealed class BlockClip
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private readonly string _content;
    private readonly string? _function;

    private BlockClip(string content, string? function) => (_content, _function) = (content, function);

    /// <summary>What was added to a script.</summary>
    /// <param name="First">The first pasted block, or null for a custom block.</param>
    /// <param name="Added">Names of the variables and custom blocks that came along.</param>
    public sealed record Pasted(BlockNode? First, IReadOnlyList<string> Added);

    // ------------------------------------------------------------------------------------------------ copying

    /// <summary>Writes blocks that follow each other, or a whole script when <paramref name="hat"/> is given. Null when nothing readable is left.</summary>
    public static string? Write(BlockScriptDocument from, BlockNode? hat, IEnumerable<BlockNode> blocks)
    {
        var stack = new BlockStack { Event = hat?.Clone() };
        stack.Body.AddRange(blocks.Select(b => b.Clone()));
        var clip = new BlockScriptDocument { Name = from.Name };
        clip.Scripts.Add(stack);
        // Inside a custom block, its own variables hide those of the script with the same name.
        var inside = (hat ?? blocks.FirstOrDefault()) is { } first ? from.Functions.FirstOrDefault(f => Holds(f, first)) : null;
        return Write(from, clip, null, inside?.Locals.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? []);
    }

    /// <summary>True when these blocks have parts that could not be read. Copies are made without them.</summary>
    public static bool HasDamage(IEnumerable<BlockNode> blocks)
    {
        var only = new BlockScriptDocument();
        only.Scripts.Add(new BlockStack { Event = null });
        only.Scripts[0].Body.AddRange(blocks);
        return only.HasDamage;
    }

    /// <summary>Writes a custom block with everything in it.</summary>
    public static string? Write(BlockScriptDocument from, BlockFunction function)
    {
        var clip = new BlockScriptDocument { Name = from.Name };
        clip.Functions.Add(function);
        return Write(from, clip, function.Name, []);
    }

    private static string? Write(BlockScriptDocument from, BlockScriptDocument clip, string? function, HashSet<string> hidden)
    {
        while (Calls(clip).Select(c => FindFunction(from, c.Function)).FirstOrDefault(f => f is not null && !clip.Functions.Contains(f)) is { } needed)
            clip.Functions.Add(needed);
        clip.Variables.AddRange(from.Variables.Where(v => Mentions(clip, v.Name, hidden.Contains(v.Name))));
        // Another object, so that leaving out damaged parts doesn't change the script the blocks are copied from.
        if (BlockScriptDocument.Deserialize(clip.Serialize(), new IssueList()) is not { } copy) return null;
        copy.RemoveDamage();
        if (function is null && copy.Scripts.All(s => s.Event is null && s.Body.Count == 0)) return null;
        return ClipText.Write(ClipKind.Blocks, new JsonObject { ["customBlock"] = function, ["content"] = copy.ToJson() });
    }

    private static bool Holds(BlockFunction f, BlockNode node)
    {
        var only = new BlockScriptDocument();
        only.Functions.Add(f);
        return only.AllNodes().Contains(node);
    }

    private static IEnumerable<BlockNode> Calls(BlockScriptDocument doc) => doc.AllNodes().Where(n => n.Block == "functions.call" && n.Function is not null);

    private static BlockFunction? FindFunction(BlockScriptDocument doc, string? name) => doc.Functions.FirstOrDefault(f => string.Equals(f.Name, name, IgnoreCase));

    /// <summary>True when a block uses the variable, or shows it with {name} in a text.</summary>
    private static bool Mentions(BlockScriptDocument doc, string name, bool onlyInFunctions)
    {
        if (onlyInFunctions)
        {
            var functions = new BlockScriptDocument();
            functions.Functions.AddRange(doc.Functions);
            doc = functions;
        }
        return VariableTools.Uses(doc, name).Count > 0
            || doc.AllNodes().Any(n => n.Block is "text.set" or "text.setOf" && n.Inputs.TryGetValue("text", out var a) && a.Literal is { Type: BlockType.Text } text
                && VariableTools.RenameInText(text.AsText(), name, "") != text.AsText());
    }

    // ------------------------------------------------------------------------------------------------ pasting

    /// <summary>Reads a clipboard text, or returns null when it holds no blocks (or blocks of a newer version of the program).</summary>
    public static BlockClip? Read(string? text)
    {
        if (ClipText.Read(text, ClipKind.Blocks) is not { } root || root["content"] is not JsonObject content) return null;
        if (BlockScriptDocument.Deserialize(Json.Format(content), new IssueList()) is not { } doc) return null;
        doc.RemoveDamage();
        var function = root["customBlock"] is JsonValue v && v.TryGetValue<string>(out var name) ? name : null;
        if (function is not null ? FindFunction(doc, function) is null : doc.Scripts.Count != 1 || doc.Scripts[0] is { Event: null, Body.Count: 0 }) return null;
        return new(doc.Serialize(), function);
    }

    private BlockScriptDocument Content() => BlockScriptDocument.Deserialize(_content, new IssueList())!;

    /// <summary>Why the blocks don't fit into the script, in plain words, or null when they do.</summary>
    public string? WhyNot(BlockScriptDocument into)
    {
        var clip = Content();
        if (into.Scripts.Count + clip.Scripts.Count > BlockScriptDocument.MaxScripts || into.AllNodes().Count() + clip.AllNodes().Count() > BlockScriptDocument.MaxBlocks)
            return "This script is full: it can't hold that many more blocks. Make another script for them.";
        return null;
    }

    /// <summary>
    /// Adds the blocks to a script. A variable or custom block that is there already is used; one with the same name that is
    /// something else (a list instead of a number, other inputs) stays, and the pasted one gets another name. Check <see cref="WhyNot"/> first.
    /// </summary>
    public Pasted AddTo(BlockScriptDocument into, Vector2 at)
    {
        var clip = Content();
        var copied = _function is null ? null : FindFunction(clip, _function);
        var added = new List<string>();
        foreach (var f in clip.Functions.ToList())
        {
            if (FindFunction(into, f.Name) is not { } there) continue;
            if (f != copied && there.Returns == f.Returns && there.Parameters.Select(p => (p.Name, p.Type)).SequenceEqual(f.Parameters.Select(p => (p.Name, p.Type))))
            {
                clip.Functions.Remove(f);
                continue;
            }
            var name = NewName(f.Name, n => FindFunction(into, n) is null && FindFunction(clip, n) is null);
            foreach (var call in Calls(clip).Where(c => string.Equals(c.Function, f.Name, IgnoreCase)).ToList()) call.Function = name;
            f.Name = name;
        }
        foreach (var v in clip.Variables.Where(v => Mentions(clip, v.Name, false)).ToList())
        {
            if (into.Variables.FirstOrDefault(t => string.Equals(t.Name, v.Name, IgnoreCase)) is { } there)
            {
                if (there.Container == v.Container) continue;
                VariableTools.Rename(clip, v, NewName(v.Name, n => into.Variables.All(t => !string.Equals(t.Name, n, IgnoreCase)) && VariableTools.WhyNot(clip, v, n) is null));
            }
            into.Variables.Add(v);
            added.Add(v.Name);
        }
        float x = at.X;
        foreach (var f in clip.Functions)
        {
            if (f == copied) f.Position = at;
            else
            {
                f.Position = new(x += 420, at.Y); // to the right of the pasted blocks
                added.Add(f.Name);
            }
            into.Functions.Add(f);
        }
        foreach (var s in clip.Scripts)
        {
            s.Id = Ids.New();
            s.Position = at;
            into.Scripts.Add(s);
        }
        var script = copied is null ? clip.Scripts[0] : null;
        return new(script?.Event ?? script?.Body.FirstOrDefault(), added);
    }

    /// <summary>"name 2", or the next number that is free.</summary>
    private static string NewName(string name, Func<string, bool> free)
    {
        name = name.Replace("{", "").Replace("}", ""); // a name with them is never free
        for (int i = 2; ; i++)
        {
            var end = $" {i}";
            var next = (name.Length + end.Length > 64 ? name[..(64 - end.Length)].TrimEnd() : name) + end;
            if (free(next)) return next;
        }
    }
}
