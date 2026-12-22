using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.MainWindow;
using Tessera.Particles;

namespace Tessera.Editor.Effects;

/// <summary>
/// The "Layers" card: the effects that play together with one effect, from front to back. Layers are the entries of "More effects"
/// with "Together", so there is no second list to keep in step. All edits go through <see cref="EffectStore"/>.
/// </summary>
internal static class EffectLayers
{
    /// <param name="store">The project's effects.</param>
    /// <param name="effect">The effect whose layers are shown.</param>
    /// <param name="open">Shows another effect.</param>
    /// <param name="stacked">Called after a layer was added.</param>
    /// <param name="settings">The settings of a layer, or null while they are closed.</param>
    /// <param name="adjust">Opens or closes the settings of a layer.</param>
    public static Control Card(EffectStore store, ParticleEffect effect, Action<string> open, Action stacked, Func<SubEffect, Control?> settings, Action<SubEffect> adjust)
    {
        var id = effect.Id;
        var body = new StackPanel { Spacing = 3 };
        body.Children.Add(new TextBlock { Text = "Layers", FontWeight = FontWeight.SemiBold });
        body.Children.Add(Note("Stack presets and effects to play them together. The top one is drawn in front."));

        var order = EffectStore.LayersOf(effect);
        if (effect.SubEffects.Enabled)
            for (int i = order.Count - 1; i >= 0; i--) body.Children.Add(Row(order[i], i));
        else if (order.Count > 1) body.Children.Add(Note("The layers are switched off under \"More effects\"."));

        var add = new Button { Content = "Add Layer", FontSize = 12, Flyout = Menu(store, id, stacked) };
        ToolTip.SetTip(add, "Puts a preset or another effect on top of this one");
        body.Children.Add(add);

        var users = store.All.Where(e => e.Id != id && e.UsedEffects.Contains(id)).ToList();
        if (users.Count > 0)
        {
            var line = new WrapPanel { Children = { new TextBlock { Text = "Part of", FontSize = 12, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) } } };
            foreach (var u in users.Take(8))
            {
                var b = new Button { Content = u.Name, FontSize = 12, Padding = new Thickness(6, 2), Margin = new Thickness(0, 0, 4, 2) };
                ToolTip.SetTip(b, $"Go to '{u.Name}'");
                b.Click += (_, _) => open(u.Id);
                line.Children.Add(b);
            }
            body.Children.Add(line);
        }
        return new Border { Classes = { "card" }, Child = body };

        Control Row(SubEffect? layer, int at)
        {
            var other = layer is null ? effect : store.Get(layer.Effect.Id);
            var name = other?.Name ?? "(missing effect)";
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(Small("▲", $"Move {name} to the front", at < order.Count - 1, () => store.MoveLayer(id, at, 1)));
            buttons.Children.Add(Small("▼", $"Move {name} to the back", at > 0, () => store.MoveLayer(id, at, -1)));
            buttons.Children.Add(Small("✕", layer is null ? "This is the effect itself. Switch off Emission to hide it." : $"Remove layer {name}. The effect stays in your project.", layer is not null, () => store.RemoveLayer(id, at)));
            DockPanel.SetDock(buttons, Dock.Right);
            var row = new DockPanel { Children = { buttons } };
            Control? details = null;
            if (layer is not null)
            {
                details = settings(layer);
                buttons.Children.Insert(0, Small("Adjust", $"Move, turn, resize, recolor or delay {name} here, without changing the effect itself", true, () => adjust(layer)));
                if (details is not null) ((Button)buttons.Children[0]).Background = Tokens.Selected;
                int index = effect.SubEffects.Effects.IndexOf(layer);
                var shown = new CheckBox { IsChecked = layer.Shown, MinWidth = 0, Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(shown, $"Show layer {name}");
                ToolTip.SetTip(shown, $"Show or hide {name}, in the game too");
                shown.IsCheckedChanged += (_, _) =>
                {
                    bool on = shown.IsChecked == true;
                    store.Edit(id, on ? $"Show {name}" : $"Hide {name}", e => { if (e.SubEffects.Effects.ElementAtOrDefault(index) is { } s) s.Shown = on; });
                };
                DockPanel.SetDock(shown, Dock.Left);
                row.Children.Add(shown);
            }
            var kind = new TextBlock
            {
                Text = layer is null ? "this effect" : other is null ? "" : other.Main.Loop ? "repeats" : "once",
                FontSize = 11, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0),
            };
            DockPanel.SetDock(kind, Dock.Right);
            var text = new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = layer is null ? FontWeight.SemiBold : FontWeight.Normal };
            Control title = text;
            if (layer is not null && other is not null)
            {
                var b = new Button { Classes = { "tool" }, Content = text, Padding = new Thickness(4, 3), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(b, $"Edit layer {name}");
                ToolTip.SetTip(b, $"Change '{name}'");
                b.Click += (_, _) => open(other.Id);
                title = b;
            }
            else text.Margin = new Thickness(4, 3);
            return new Border { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(2, 0), Child = Rows() };

            Control Rows()
            {
                row.Children.Add(kind);
                row.Children.Add(title);
                return details is null ? row : new StackPanel { Children = { row, new Border { Padding = new Thickness(6, 0, 4, 4), Child = details } } };
            }
        }
    }

    private static TextBlock Note(string text) => new() { Text = text, Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap };

    private static Button Small(string text, string tip, bool enabled, Action click)
    {
        var b = new Button { Classes = { "tool" }, Content = text, FontSize = 10, Padding = new Thickness(5, 4), IsEnabled = enabled };
        AutomationProperties.SetName(b, tip);
        ToolTip.SetTip(b, tip);
        ToolTip.SetShowOnDisabled(b, true);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>The presets by category, and the project's effects. Filled when it opens, so it is always up to date.</summary>
    private static MenuFlyout Menu(EffectStore store, string id, Action stacked)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var item in Choices(store, id, SubEffectWhen.Together, stacked)) menu.Items.Add(item);
        };
        return menu;
    }

    /// <summary>Menu entries for everything that can be added to an effect. They add it with <paramref name="when"/>.</summary>
    internal static IEnumerable<MenuItem> Choices(EffectStore store, string id, SubEffectWhen when, Action stacked)
    {
        var mine = new MenuItem { Header = "In this project" };
        foreach (var e in store.All.Where(e => e.Id != id))
            mine.Items.Add(Item(e.Name, "Uses the same effect, so later changes to it show here too.", store.WhyNotStack(id, e.Id), () => store.Stack(id, e.Id, when)));
        mine.IsEnabled = mine.Items.Count > 0;
        yield return mine;
        foreach (var category in ParticlePresets.Categories)
        {
            var group = new MenuItem { Header = category };
            foreach (var p in ParticlePresets.All.Where(p => p.Category == category))
                group.Items.Add(Item(p.Name, p.Description, store.WhyNotStack(id, p), () => store.Stack(id, p, when) is not null));
            yield return group;
        }

        MenuItem Item(string name, string tip, string? problem, Func<bool> add)
        {
            var item = new MenuItem { Header = name, IsEnabled = problem is null };
            ToolTip.SetTip(item, problem ?? tip);
            ToolTip.SetShowOnDisabled(item, true);
            item.Click += (_, _) => { if (add()) stacked(); };
            return item;
        }
    }
}
