using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.MainWindow;
using Tessera.Editor.ProjectManager;
using Tessera.VisualScripting;

namespace Tessera.Editor.Inspector;

/// <summary>For block scripts: the start values of the script's variables on the selected objects.</summary>
public sealed partial class InspectorPanel
{
    /// <summary>Finds a block script by id, with unsaved changes. Set by the main window.</summary>
    public Func<string, BlockScriptDocument?>? FindScript { get; set; }

    private void AddStartValues(StackPanel stack, IReadOnlyList<VisualScript> scripts)
    {
        if (scripts.Any(x => x.Script != scripts[0].Script) || scripts[0].Script.Id is not { } scriptId || FindScript?.Invoke(scriptId) is not { } doc) return;
        var s = _session!;
        var variables = doc.Variables.Where(v => v.Scope == VariableScope.Object).ToList();
        var unknown = scripts.SelectMany(x => x.StartValues.Items.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => !variables.Any(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (variables.Count == 0 && unknown.Count == 0) return;

        void Change(string what, Func<ScriptValues, ScriptValues> to) =>
            s.Execute(what, () => { foreach (var x in scripts) x.StartValues = to(x.StartValues); }, ChangeSource.Inspector);

        stack.Children.Add(new TextBlock { Text = "Start values", FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
        stack.Children.Add(new TextBlock
        {
            Text = scripts.Count == 1 ? "What this object's variables are when the game starts." : $"For these {scripts.Count} objects. Changing one gives it to all of them.",
            Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap,
        });
        var grid = Grid2();
        int row = 0;
        foreach (var variable in variables)
        {
            var name = variable.Name;
            BlockValue Shown(VisualScript x) => x.StartValues.Get(name) is { } own && ScriptValues.Fits(variable, own) ? own : variable.Default;
            var reset = new Button { Classes = { "tool" }, Content = Icons.Make(Icons.Restart, 11), Padding = new Thickness(4), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            var box = new TextBox { Classes = { "field" }, AcceptsReturn = variable.Container != BlockType.None, MaxHeight = 140, TextWrapping = TextWrapping.Wrap };
            void Show()
            {
                bool same = scripts.All(x => StartValueText.Write(Shown(x)) == StartValueText.Write(Shown(scripts[0])));
                box.Text = same ? StartValueText.Write(Shown(scripts[0])) : "";
                box.Watermark = !same ? Mixed : variable.IsList ? "one item on each line" : variable.IsDictionary ? "key = value, one on each line" : null;
                reset.IsEnabled = scripts.Any(x => x.StartValues.Get(name) is not null);
            }
            Show();
            AutomationProperties.SetName(box, name);
            void Apply()
            {
                var text = box.Text ?? "";
                if (box.Watermark == Mixed && text.Length == 0) return; // nothing typed: keep the different values
                if (scripts.All(x => StartValueText.Write(Shown(x)) == text)) return;
                var value = StartValueText.Read(text, variable.Container);
                Change($"Change {name}", v => v.With(name, value));
                Show();
            }
            box.LostFocus += (_, _) => Apply();
            if (!box.AcceptsReturn) box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { Apply(); e.Handled = true; } };
            AutomationProperties.SetName(reset, $"Reset {name}");
            ToolTip.SetTip(reset, "Use the value of the script again");
            reset.Click += (_, _) => { Change($"Reset {name}", v => v.Without(name)); Show(); };
            DockPanel.SetDock(reset, Dock.Right);
            AddRow(grid, row++, name, new DockPanel { Children = { reset, box } }, variable.IsList ? "A list: one item on each line." : variable.IsDictionary ? "A dictionary: key = value, one on each line." : null);
        }
        stack.Children.Add(grid);
        foreach (var name in unknown)
            stack.Children.Add(Warning($"There is a start value for \"{name}\", but the script has no such variable for this object only.", "Remove it", () => Change($"Remove {name}", v => v.Without(name))));
    }
}

/// <summary>Start values as people type them: a number, true or false, a text; lists and dictionaries with one entry on each line.</summary>
internal static class StartValueText
{
    public static string Write(BlockValue v) =>
        v.AsList() is { } list ? string.Join("\n", list.Items.Select(i => i.AsText()))
        : v.AsDictionary() is { } dict ? string.Join("\n", dict.Items.Select(e => $"{e.Key} = {e.Value.AsText()}"))
        : v.AsText();

    public static BlockValue Read(string text, BlockType container)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0);
        switch (container)
        {
            case BlockType.List:
                var list = new BlockList();
                foreach (var line in lines) list.Add(Single(line.Trim()));
                return BlockValue.List(list);
            case BlockType.Dictionary:
                var dict = new BlockDictionary();
                foreach (var line in lines)
                {
                    int at = line.IndexOf('=');
                    var key = (at < 0 ? line : line[..at]).Trim();
                    if (key.Length > 0) dict.Set(key, at < 0 ? BlockValue.EmptyText : Single(line[(at + 1)..].Trim()));
                }
                return BlockValue.Dictionary(dict);
            default: return Single(text);
        }
    }

    private static BlockValue Single(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? BlockValue.Number(n)
        : text is "true" or "false" ? BlockValue.Boolean(text == "true")
        : BlockValue.Text(text);
}
