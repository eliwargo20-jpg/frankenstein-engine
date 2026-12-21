using Tessera.Rendering2D;

namespace Tessera.VisualScripting;

/// <summary>Turns variables into the lines of the boxes that show them on the screen while the game runs.</summary>
internal static class VariableMonitors
{
    /// <summary>Items of a list or dictionary shown at most; the box says how many more there are.</summary>
    public const int MaxItems = 8;

    public static void Add(RenderQueue2D queue, string label, BlockValue value)
    {
        if (value.AsList() is { } list)
            queue.AddMonitor(label, list.Items.Take(MaxItems).Select((v, i) => $"{i + 1}  {Short(v.AsText())}"), list.Count, MaxItems);
        else if (value.AsDictionary() is { } dictionary)
            queue.AddMonitor(label, dictionary.Items.Take(MaxItems).Select(e => $"{Short(e.Key)}: {Short(e.Value.AsText())}"), dictionary.Count, MaxItems);
        else queue.AddMonitor(label, Short(value.AsText()));
    }

    private static string Short(string s) => RenderQueue2D.OneLine(s, 32);
}

/// <summary>"show variable" and "hide variable" (also for lists and dictionaries).</summary>
internal sealed class CShowVar(VarRef v, bool show) : CStmt
{
    public override void Exec(BlockContext c)
    {
        Count(c);
        if (v.Scope == VariableScope.Object) c.ObjectShown[v.Slot] = show;
        else SharedVariables.For(c.Game).Show(v.Scope, v.Name, show);
    }
}
