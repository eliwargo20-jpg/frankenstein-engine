using Avalonia.Controls;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.VisualScripting;

namespace Tessera.Editor.VisualScriptEditor;

// Renaming, deleting and showing the variables, lists and dictionaries of the open script.
public sealed partial class BlockWorkspace
{
    private static string KindOf(BlockVariable v) => v.Container switch { BlockType.List => "list", BlockType.Dictionary => "dictionary", _ => "variable" };

    private BlockVariable? FindVariable(string name) =>
        _current?.Doc.Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    private void ShowVariableMenu(string name)
    {
        if (FindVariable(name) is not { } v) return;
        var menu = new MenuFlyout();
        foreach (var item in VariableMenuItems(v)) menu.Items.Add(item);
        menu.ShowAt(_palette, true);
    }

    private IEnumerable<MenuItem> VariableMenuItems(BlockVariable v)
    {
        MenuItem Item(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }
        yield return Item($"Rename {KindOf(v)} '{v.Name}'…", () => _ = RenameVariableAsync(v));
        yield return Item(v.Show ? "Don't show on the screen" : "Show on the screen while the game runs", () => ToggleShown(v));
        yield return Item($"Delete {KindOf(v)} '{v.Name}'…", () => _ = DeleteVariableAsync(v));
    }

    /// <summary>The checkbox next to a variable: show its value on the screen while the game runs.</summary>
    private void ToggleShown(BlockVariable v) => Edit(v.Show ? $"Stop showing {v.Name}" : $"Show {v.Name} on the screen", () => v.Show = !v.Show);

    /// <summary>Other scripts that share this scene or game variable (its name is what they share).</summary>
    private List<OpenScript> SharedWith(BlockVariable v) => v.Scope == VariableScope.Object ? [] :
        _scripts.Where(s => s != _current && s.Doc.Variables.Any(o => o.Scope == v.Scope && string.Equals(o.Name, v.Name, StringComparison.OrdinalIgnoreCase))).ToList();

    private async Task RenameVariableAsync(BlockVariable v)
    {
        if (_current is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var title = $"Rename {KindOf(v)}";
        var name = (await MainWindow.Dialogs.Prompt(owner, title, "New name", v.Name))?.Trim();
        if (string.IsNullOrEmpty(name) || name == v.Name) return;
        if (VariableTools.WhyNot(_current.Doc, v, name) is { } why)
        {
            await MainWindow.Dialogs.Ask(owner, title, why, "OK");
            return;
        }
        bool everywhere = false;
        if (SharedWith(v) is { Count: > 0 } others)
        {
            const string All = "Rename everywhere", Here = "Only in this script";
            var answer = await MainWindow.Dialogs.Ask(owner, title,
                $"These scripts share '{v.Name}' too: {string.Join(", ", others.Select(s => s.Doc.Name))}.\n\nIf you rename it only in this script, the two are no longer the same {KindOf(v)}.", All, Here, "Cancel");
            if (answer is not (All or Here)) return;
            everywhere = answer == All;
        }
        if (RenameVariable(v.Name, name, everywhere) is { } problem) await MainWindow.Dialogs.Ask(owner, title, problem, "OK");
    }

    /// <summary>
    /// Renames a variable, list or dictionary of the open script with every block that uses it, and {name} in the texts of
    /// the open scene. <paramref name="everywhere"/> does the same in the other scripts that share it.
    /// Returns null, or why nothing was changed.
    /// </summary>
    public string? RenameVariable(string oldName, string newName, bool everywhere)
    {
        if (_current is null || FindVariable(oldName) is not { } v) return $"There is no '{oldName}' in this script.";
        oldName = v.Name;
        var others = SharedWith(v);
        var also = (everywhere ? others : []).Select(s => (Script: s, Variable: s.Doc.Variables.First(o => string.Equals(o.Name, oldName, StringComparison.OrdinalIgnoreCase)))).ToList();
        if (VariableTools.WhyNot(_current.Doc, v, newName) is { } why) return why;
        foreach (var (script, variable) in also)
            if (VariableTools.WhyNot(script.Doc, variable, newName) is { } reason) return $"In the script '{script.Doc.Name}': {reason}";

        var step = $"Rename {oldName} to {newName}";
        foreach (var (script, variable) in also)
        {
            var before = script.Doc.Serialize();
            VariableTools.Rename(script.Doc, variable, newName);
            var after = script.Doc.Serialize();
            script.Undo.Push(new UndoStep<string>(step, before, after, null), null);
            script.Changed = after != script.Saved;
        }
        Edit(step, () => VariableTools.Rename(_current.Doc, v, newName));
        // While other scripts keep the old name, texts that show it still mean something.
        int texts = everywhere || others.Count == 0 ? RenameInSceneTexts(v.Scope, oldName, newName) : 0;
        Log.Info("blocks", $"Renamed '{oldName}' to '{newName}'" + (also.Count > 0 ? $" in {also.Count + 1} scripts" : "") + (texts > 0 ? $" and in {texts} place{(texts == 1 ? "" : "s")} of this scene" : "") + ".");
        return null;
    }

    /// <summary>What in the open scene uses the variable: texts and screen elements that show it as {name}, and bars, sliders, text boxes and grids that are connected to it. Each action renames one.</summary>
    private List<Action> SceneUses(VariableScope scope, string name, string newName)
    {
        var found = new List<Action>();
        bool Same(string other) => string.Equals(other.Trim(), name, StringComparison.OrdinalIgnoreCase);
        if (_session is null || _current is null) return found;
        foreach (var o in _session.Scene.Objects)
        {
            var scripts = o.GetComponents<VisualScript>().Select(c => _scripts.FirstOrDefault(s => s.Doc.Id == c.Script.Id)).OfType<OpenScript>().ToList();
            // A text shows its own object's variable first, and only then a scene or game variable.
            bool means = scope == VariableScope.Object
                ? scripts.Contains(_current)
                : !scripts.Any(s => s.Doc.Variables.Any(v => v.Scope == VariableScope.Object && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)));
            if (!means) continue;
            foreach (var c in o.GetComponents<Component>())
            {
                if (c is IHasText t && VariableTools.RenameInText(t.Text, name, newName) != t.Text) found.Add(() => t.Text = VariableTools.RenameInText(t.Text, name, newName));
                if (c is UI.UiValueElement v && Same(v.Variable)) found.Add(() => v.Variable = newName);
                if (c is UI.UiTextBox b && Same(b.Variable)) found.Add(() => b.Variable = newName);
                if (c is UI.UiGrid g && Same(g.List)) found.Add(() => g.List = newName);
            }
        }
        return found;
    }

    private int RenameInSceneTexts(VariableScope scope, string oldName, string newName)
    {
        var uses = SceneUses(scope, oldName, newName);
        if (uses.Count > 0)
            _session!.Execute($"Rename {oldName} in texts", () => { foreach (var rename in uses) rename(); });
        return uses.Count;
    }

    private async Task DeleteVariableAsync(BlockVariable v)
    {
        if (_current is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        int uses = VariableTools.Uses(_current.Doc, v.Name).Count;
        var message = uses == 0 ? $"Delete the {KindOf(v)} '{v.Name}'? No block uses it."
            : $"{(uses == 1 ? "1 block still uses" : $"{uses} blocks still use")} '{v.Name}'. If you delete it, those blocks stay where they are, but this script won't run until you choose something else in them or remove them.";
        if (await MainWindow.Dialogs.Ask(owner, $"Delete {KindOf(v)}", message, "Delete", "Cancel") == "Delete") DeleteVariable(v.Name);
    }

    /// <summary>Deletes a variable, list or dictionary of the open script (undoable). Blocks that use it stay and are listed as problems.</summary>
    public void DeleteVariable(string name)
    {
        if (FindVariable(name) is { } v) Edit($"Delete {KindOf(v)} {v.Name}", () => _current!.Doc.Variables.Remove(v));
    }
}
