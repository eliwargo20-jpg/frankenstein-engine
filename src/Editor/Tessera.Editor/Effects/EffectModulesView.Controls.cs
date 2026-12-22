using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.Editor.Inspector;
using Tessera.Editor.MainWindow;
using Tessera.Particles;

namespace Tessera.Editor.Effects;

/// <summary>The part of the settings about controls: the card at the top, what a setting is connected to, and controls of added effects.</summary>
public sealed partial class EffectModulesView
{
    private readonly HashSet<string> _opened = new(StringComparer.Ordinal); // controls whose name and range are shown
    private readonly Dictionary<string, Control> _places = new(StringComparer.Ordinal); // cards, to scroll to them

    private Control ControlsCard(ParticleEffect effect)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock { Text = "Simple controls", FontWeight = FontWeight.SemiBold });
        body.Children.Add(Note(effect.Controls.Count == 0
            ? "Pick what should be easy to change, such as color, size or speed. Every object can then have its own values, and blocks can change them."
            : "Every object that uses this effect can have its own values. Blocks can change them while the game runs."));
        foreach (var c in effect.Controls) body.Children.Add(ControlRow(effect, c));

        var row = new WrapPanel();
        if (effect.Controls.Count == 0)
        {
            var simple = new Button { Content = "Add Color, Size and Speed", FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
            ToolTip.SetTip(simple, "Adds three controls for this effect and its layers. It looks the same until you move them.");
            simple.Click += (_, _) => _store.AddSimpleControls(effect.Id);
            row.Children.Add(simple);
        }
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => FillAddMenu(menu);
        var add = new Button { Content = "Add Control", FontSize = 12, Flyout = menu };
        ToolTip.SetTip(add, "Makes a control for a setting, or an empty one that you connect yourself");
        row.Children.Add(add);
        body.Children.Add(row);

        if (effect.Calculations.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = "Calculations", FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
            foreach (var c in effect.Calculations) body.Children.Add(CalculationRow(effect, c));
        }
        return _places["controls"] = new Border { Classes = { "card" }, Child = body };
    }

    private static TextBlock Note(string text) => new() { Text = text, Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap };

    private void FillAddMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        if (_store.Get(_id) is not { } effect) return;
        bool full = effect.Controls.Count >= ParticleEffect.MaxControls;
        var setting = new MenuItem { Header = "For a Setting", IsEnabled = !full };
        foreach (var m in effect.Modules)
        {
            var key = m.Key;
            var group = new MenuItem { Header = m.Title };
            var sockets = EffectSetting.Of(m.GetType()).Where(s => s.IsShown(m) && !m.Links.ContainsKey(s.Key)).Select(s => EffectSocket.Of(s, e => e.Modules.FirstOrDefault(x => x.Key == key)));
            if (!m.Links.ContainsKey(EffectModule.EnabledKey)) sockets = sockets.Prepend(EffectSocket.SwitchOf(m));
            foreach (var s in sockets.OfType<EffectSocket>()) group.Items.Add(EffectSocket.Item(s.Name, s.Help, () => EditAndRebuild($"Show {s.Name} as a control", e => s.Expose(e))));
            if (group.Items.Count > 0) setting.Items.Add(group);
        }
        menu.Items.Add(setting);
        menu.Items.Add(new Separator());
        foreach (var item in NewControlItems((what, edit) => EditAndRebuild(what, edit))) { item.IsEnabled = !full; menu.Items.Add(item); }
        var sum = new MenuItem { Header = "Calculation" };
        foreach (var kind in Enum.GetValues<EffectMath>()) sum.Items.Add(EffectSocket.Item(Words(kind.ToString()), null, () => EditAndRebuild("Add calculation", e => AddCalculation(e, kind))));
        sum.IsEnabled = effect.Calculations.Count < ParticleEffect.MaxCalculations;
        menu.Items.Add(sum);
    }

    /// <summary>Menu entries that make a control that is not connected to anything yet.</summary>
    internal static IEnumerable<MenuItem> NewControlItems(Action<string, Action<ParticleEffect>> edit, Action<ParticleEffect, string>? made = null)
    {
        foreach (var (name, value) in new[] { ("Number", EffectValue.Of(1)), ("Color", EffectValue.Of(Core.Color.White)), ("Switch", EffectValue.Of(true)) })
            yield return EffectSocket.Item(name, $"A new control that holds {EffectConnections.Words(value.Type)}. Connect it to one or more settings.", () => edit("Add control", e =>
            {
                if (e.Controls.Count >= ParticleEffect.MaxControls) return;
                var free = name;
                for (int n = 2; e.FindControl(free) is not null; n++) free = $"{name} {n}";
                var id = EffectIds.New(e, free);
                e.Controls.Add(new EffectControl { Id = id, Name = free, Value = value });
                made?.Invoke(e, id);
            }));
    }

    internal static EffectCalculation? AddCalculation(ParticleEffect e, EffectMath kind)
    {
        if (e.Calculations.Count >= ParticleEffect.MaxCalculations) return null;
        var c = new EffectCalculation { Id = EffectIds.New(e, Words(kind.ToString())), Kind = kind };
        e.Calculations.Add(c);
        return c;
    }

    private void EditAndRebuild(string what, Action<ParticleEffect> edit) { Edit(what, edit); Rebuild(); }

    private Control ControlRow(ParticleEffect effect, EffectControl control)
    {
        var id = control.Id;
        EffectControl? Now(ParticleEffect e) => e.Controls.FirstOrDefault(c => c.Id == id);
        bool open = _opened.Contains(id);
        var head = new DockPanel();
        var remove = Tool(Icons.Make(Icons.Close, 11), $"Remove control {control.Name}", "Removes this control. What it was connected to gets its own value back.");
        remove.Click += (_, _) => EditAndRebuild($"Remove control {control.Name}", e => e.RemoveSource(id));
        var more = Tool(new TextBlock { Text = open ? "▾" : "▸", FontSize = 11 }, $"Settings of control {control.Name}", "Name, hint and range of this control, and what it changes");
        more.Click += (_, _) => { if (!_opened.Remove(id)) _opened.Add(id); Rebuild(); };
        DockPanel.SetDock(remove, Dock.Right);
        DockPanel.SetDock(more, Dock.Right);
        var name = new TextBlock { Text = control.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (control.Help.Length > 0) ToolTip.SetTip(name, control.Help);
        head.Children.AddRange([remove, more, Dot(control.Type), name]);
        var rows = new StackPanel { Children = { head, EffectControlEditor.Make(control, () => _store.Get(_id) is { } e && Now(e) is { } c ? c.Value : control.Value, v => Edit($"Change {control.Name}", e => { if (Now(e) is { } c) c.Value = v; }, "control:" + id), _refresh) } };
        if (open)
        {
            var details = new StackPanel { Margin = new Thickness(8, 2, 0, 2) };
            AddSettings(details, control, Now, "control:" + id, s => control.Type == EffectValueType.Number || s.Key is not ("min" or "max"));
            var goes = Uses(effect, id).ToList();
            details.Children.Add(Note(goes.Count == 0 ? "Not connected yet. Right-click the name of a setting below and choose \"Connect to\"." : $"Changes: {string.Join(", ", goes)}."));
            rows.Children.Add(details);
        }
        return _places["control:" + id] = Boxed(rows);
    }

    private Control CalculationRow(ParticleEffect effect, EffectCalculation calculation)
    {
        var id = calculation.Id;
        var name = EffectSocket.Title(effect, calculation);
        var remove = Tool(Icons.Make(Icons.Close, 11), $"Remove calculation {name}", "Removes this calculation. What it was connected to gets its own value back.");
        remove.Click += (_, _) => EditAndRebuild($"Remove calculation {name}", e => e.RemoveSource(id));
        DockPanel.SetDock(remove, Dock.Right);
        var rows = new StackPanel { Children = { new DockPanel { Children = { remove, Dot(calculation.Type), new TextBlock { Text = name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center } } } } };
        AddSettings(rows, calculation, e => e.Calculations.FirstOrDefault(c => c.Id == id), "calculation:" + id);
        var goes = Uses(effect, id).ToList();
        rows.Children.Add(Note(goes.Count == 0 ? "Its result is not used yet." : $"Changes: {string.Join(", ", goes)}."));
        return _places["control:" + id] = Boxed(rows);
    }

    private static Border Boxed(Control child) => new() { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 3), Child = child };

    private static Control Dot(EffectValueType type) => new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(type == EffectValueType.Number ? 4 : 1), BorderBrush = EffectSocket.Brush(type), BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };

    private static Button Tool(Control content, string name, string tip)
    {
        var b = new Button { Classes = { "tool" }, Padding = new Thickness(4), Content = content };
        AutomationProperties.SetName(b, name);
        ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>What a control or calculation is connected to, in words.</summary>
    private IEnumerable<string> Uses(ParticleEffect effect, string id)
    {
        foreach (var (part, _) in effect.Parts())
        {
            var place = part switch
            {
                EffectModule m => m.Title,
                ParticleBurst b => $"Burst {effect.Emission.Bursts.IndexOf(b) + 1}",
                SubEffect s => _store.Get(s.Effect.Id)?.Name ?? "Added effect",
                EffectCalculation c => EffectSocket.Title(effect, c),
                _ => "",
            };
            foreach (var (key, link) in part.Links)
                if (link.From == id) yield return key == EffectModule.EnabledKey ? $"{place} on or off" : $"{place} ▸ {EffectSetting.Of(part.GetType()).FirstOrDefault(s => s.Key == key)?.Info.Label ?? key}";
            if (part is SubEffect added)
                foreach (var (key, from) in added.ControlLinks)
                    if (from == id) yield return $"{place} ▸ {_store.Get(added.Effect.Id)?.Controls.FirstOrDefault(c => c.Id == key)?.Name ?? key}";
        }
    }

    // ------------------------------------------------------------------------------------------------ connected settings

    /// <summary>Shows what a setting is connected to. Its own editor stays only when the connection still uses that value.</summary>
    private Control WithLink(Control editor, EffectSocket socket)
    {
        if (_store.Get(_id) is not { } effect || socket.From(effect) is not { } from) return editor;
        var name = EffectSocket.SourceName(effect, from);
        var cut = Tool(Icons.Make(Icons.Close, 10), $"Disconnect {socket.Name}", $"Disconnect it from {name}. It gets its own value back.");
        cut.Click += (_, _) => EditAndRebuild($"Disconnect {socket.Name}", socket.Disconnect);
        DockPanel.SetDock(cut, Dock.Right);
        var how = socket.How(effect);
        var text = new TextBlock { Text = how switch { EffectLinkHow.Set => name, EffectLinkHow.Multiply => $"× {name}", _ => $"colored by {name}" }, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var chip = new Border
        {
            BorderBrush = EffectSocket.Brush(effect.TypeOf(from) ?? socket.Type), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 0, 1),
            Child = new DockPanel { Children = { cut, text } }, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(chip, $"{socket.Name} follows {name}");
        ToolTip.SetTip(chip, $"{socket.Name} follows {name}. Right-click \"{socket.Name}\" to change this.");
        if (how == EffectLinkHow.Set) return chip;
        chip.Margin = new Thickness(0, 2, 0, 0);
        return new StackPanel { Children = { editor, chip } };
    }

    /// <summary>Adds the entries for connections to the menu of a label. They are made when it opens, so they are never out of date.</summary>
    private void AddLinkMenu(ContextMenu menu, EffectSocket socket)
    {
        int own = menu.Items.Count;
        menu.Opening += (_, _) =>
        {
            while (menu.Items.Count > own) menu.Items.RemoveAt(own);
            if (_store.Get(_id) is not { } effect) return;
            menu.Items.Add(new Separator());
            foreach (var item in socket.Menu(effect, EditAndRebuild)) menu.Items.Add(item);
        };
    }

    /// <summary>The controls of an added effect, with the values it has here.</summary>
    private void AddAddedControls(StackPanel body, SubEffect added, FindPart find, string path)
    {
        if (_store.Get(added.Effect.Id) is not { Controls.Count: > 0 } other) return;
        body.Children.Add(Note($"Controls of {other.Name}, for this place only"));
        var grid = InspectorPanel.Grid2();
        grid.ColumnDefinitions[0].Width = new GridLength(104);
        int row = 0;
        foreach (var control in other.Controls)
        {
            var id = control.Id;
            SubEffect? Now() => _store.Get(_id) is { } e ? find(e) as SubEffect : null;
            var socket = EffectSocket.Of(control, other.Name, find);
            Control editor = _store.Get(_id) is { } effect && socket.From(effect) is not null ? WithLink(new Panel(), socket)
                : EffectControlEditor.Make(control, () => control.Accept(Now()?.ControlValues.Get(id)) ?? control.Value, v => Edit($"Change {control.Name}", e => { if (find(e) is SubEffect s) s.ControlValues = s.ControlValues.With(id, v); }, $"{path}.controls.{id}"), _refresh);
            var label = InspectorPanel.AddRow(grid, row++, control.Name, editor, control.Help + "\n\nRight-click to reset or connect it.");
            label.Background = Brushes.Transparent;
            var menu = new ContextMenu { Items = { EffectSocket.Item($"Reset \"{control.Name}\"", $"Use the value that {other.Name} has", () => EditAndRebuild($"Reset {control.Name}", e => { if (find(e) is SubEffect s) { s.ControlValues = s.ControlValues.Without(id); s.ControlLinks.Remove(id); } })) } };
            AddLinkMenu(menu, socket);
            label.ContextMenu = menu;
        }
        body.Children.Add(grid);
    }

    // ------------------------------------------------------------------------------------------------ from the Connect view

    /// <summary>Opens the card of a piece of the Connect view and scrolls to it: a module key, "control:" and an id, or "layer:" and a number.</summary>
    public void Reveal(string place)
    {
        if (_store.Get(_id) is not { } effect) return;
        if (place.StartsWith("layer:", StringComparison.Ordinal))
        {
            var layer = int.TryParse(place.AsSpan(6), out var at) ? effect.SubEffects.Effects.ElementAtOrDefault(at) : null;
            if (layer is { When: SubEffectWhen.Together }) { _adjusted.Add(layer.Effect.Id ?? ""); place = "layers"; }
            else place = "subEffects";
        }
        if (effect.Modules.Any(m => m.Key == place)) Unfolded.Add(place);
        if (_search.Text is { Length: > 0 }) _search.Text = "";
        Rebuild();
        if (_places.TryGetValue(place, out var card)) Dispatcher.UIThread.Post(card.BringIntoView, DispatcherPriority.Background);
    }
}
