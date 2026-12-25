namespace Tessera.VisualScripting;

/// <summary>
/// Finds the loops that only calculate. With fast loops switched on they do their turns at once, as in Scratch; every other
/// loop does one turn in each frame. A loop only calculates when nothing outside it can change what it does, and nobody can
/// see its turns: it holds only blocks for variables, lists, dictionaries, vectors, maths, "if" and custom blocks made of these.
/// </summary>
internal sealed class LoopSpeed(BlockScriptDocument doc, BlockLibrary lib)
{
    private readonly Dictionary<BlockFunction, bool> _functions = new();
    private readonly HashSet<BlockFunction> _looking = new();

    private static readonly HashSet<string> Categories =
        [BlockCategories.Logic, BlockCategories.Variables, BlockCategories.Lists, BlockCategories.Dictionaries, BlockCategories.Mathematics, BlockCategories.Vectors, BlockCategories.Functions];
    private static readonly HashSet<string> Outside = ["vectors.goTo", "vectors.moveBy", "vectors.myPosition", "vectors.positionOf"];

    /// <summary>Whether a built-in block only works with values.</summary>
    internal static bool Calculates(BlockDefinition d) =>
        d.Control is not (BlockControl.Forever or BlockControl.Wait or BlockControl.WaitUntil or BlockControl.ShowVariable or BlockControl.HideVariable)
        && Categories.Contains(d.Category) && !Outside.Contains(d.Id) && d.WaitInput is null && d.WaitWhile is null;

    /// <summary>Whether this "repeat", "repeat until" or "for each" can do its turns at once.</summary>
    public bool IsFast(BlockNode loop)
    {
        if (!Pure(loop) || loop.Branches.GetValueOrDefault("body") is not { Count: > 0 } body) return false;
        if (lib.Get(loop.Block)?.Control != BlockControl.RepeatUntil) return true;
        // "Repeat until" only ends by itself when its own blocks change what it asks for. Otherwise it waits for another script.
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in loop.Inputs.Values) Names(a.Node, read, read, []);
        foreach (var n in body) Names(n, null, written, []);
        return read.Overlaps(written);
    }

    private bool Pure(BlockNode node)
    {
        if (lib.Get(node.Block) is not { Calculates: true } def) return false;
        if (def.Control == BlockControl.CallFunction && !(Find(node) is { } f && Pure(f))) return false;
        return node.Inputs.Values.All(a => a.Node is null || Pure(a.Node)) && node.Branches.Values.All(b => b.All(Pure));
    }

    private bool Pure(BlockFunction f)
    {
        if (_functions.TryGetValue(f, out var known)) return known;
        if (!_looking.Add(f)) return true; // calls itself: the rest of its blocks decide
        bool pure = f.Body.All(Pure);
        _looking.Remove(f);
        if (_looking.Count == 0 || !pure) _functions[f] = pure;
        return pure;
    }

    private BlockFunction? Find(BlockNode call) => doc.Functions.FirstOrDefault(f => string.Equals(f.Name, call.Function, StringComparison.OrdinalIgnoreCase));

    /// <summary>Collects the names of the variables, lists and dictionaries that blocks read and write.</summary>
    private void Names(BlockNode? node, HashSet<string>? read, HashSet<string> written, HashSet<BlockFunction> seen)
    {
        if (node is null || lib.Get(node.Block) is not { } def) return;
        foreach (var input in def.Inputs)
        {
            if (input.Kind is not (InputKind.Variable or InputKind.List or InputKind.Dictionary) || node.Inputs.GetValueOrDefault(input.Name)?.Literal is not { } name) continue;
            if (def.IsStatement) written.Add(name.AsText());
            else read?.Add(name.AsText());
        }
        foreach (var a in node.Inputs.Values) Names(a.Node, read, written, seen);
        foreach (var n in node.Branches.Values.SelectMany(b => b)) Names(n, read, written, seen);
        if (def.Control == BlockControl.CallFunction && Find(node) is { } f && seen.Add(f))
            foreach (var n in f.Body) Names(n, read, written, seen);
    }
}
