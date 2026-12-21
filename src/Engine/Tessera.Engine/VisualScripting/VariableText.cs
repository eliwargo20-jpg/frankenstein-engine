using System.Text;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.VisualScripting;

/// <summary>Something with a text that blocks can read and change.</summary>
public interface IHasText
{
    string Text { get; set; }
    /// <summary>The text as shown: with variables filled in while the game runs, otherwise as written.</summary>
    string DisplayText { get; }
}

/// <summary>Lets things on the screen use block variables by name: first one of a script on the object, then a scene or game variable.</summary>
public static class VariableText
{
    /// <summary>Replaces each {name} by the variable's value while the game runs. Unknown names stay, so a typo is easy to spot.</summary>
    public static string Fill(string text, GameObject? obj, GameServices? game)
    {
        if (game is null || !text.Contains('{')) return text;
        var sb = new StringBuilder();
        int pos = 0;
        while (pos < text.Length)
        {
            int close = text.IndexOf('}', pos);
            int open = close < 0 ? -1 : text.LastIndexOf('{', close, close - pos + 1); // names can't contain braces: use the inner pair
            if (close < 0) break;
            if (open < 0) { sb.Append(text, pos, close + 1 - pos); pos = close + 1; continue; }
            sb.Append(text, pos, open - pos);
            if (Find(obj, game, text[(open + 1)..close].Trim()) is { } value) sb.Append(value.AsText());
            else sb.Append(text, open, close + 1 - open);
            pos = close + 1;
        }
        return sb.Append(text, pos, text.Length - pos).ToString();
    }

    /// <summary>The variable's value, or null when the game isn't running or no running script has it.</summary>
    public static BlockValue? Find(GameObject? obj, GameServices? game, string name)
    {
        if (name.Length == 0 || obj is null || game is null) return null;
        foreach (var c in obj.Components)
            if (c is VisualScript script && script.FindObjectVariable(name) is { } own) return own;
        return SharedVariables.For(game).Find(name);
    }

    /// <summary>Changes a variable. Returns false when no running script has it.</summary>
    public static bool Set(GameObject? obj, GameServices? game, string name, BlockValue value)
    {
        if (name.Length == 0 || obj is null || game is null) return false;
        foreach (var c in obj.Components)
            if (c is VisualScript script && script.FindObjectVariable(name) is not null) return script.SetVariable(name, value);
        return SharedVariables.For(game).Set(name, value);
    }
}
