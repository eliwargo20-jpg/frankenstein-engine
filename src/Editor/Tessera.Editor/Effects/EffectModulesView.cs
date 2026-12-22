using System.Collections;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Editor.Inspector;
using Tessera.Editor.MainWindow;
using Tessera.Particles;
using TsColor = Tessera.Core.Color;

namespace Tessera.Editor.Effects;

/// <summary>
/// The modules of one effect as cards: switch on and off, fold, reset, and edit every setting. The cards are made from
/// <see cref="EffectSetting"/>, so they always show exactly what the file format has. All edits go through <see cref="EffectStore"/>.
/// </summary>
public sealed partial class EffectModulesView : UserControl
{
    private const float Biggest = 1e6f; // for settings without limits of their own
    private static readonly HashSet<string> Unfolded = new(StringComparer.Ordinal) { "main", "emission", "shape" };

    private readonly EffectStore _store;
    private readonly StackPanel _cards = new();
    private readonly TextBox _search = new() { Classes = { "field" }, Watermark = "Search settings, e.g. glow or bounce", Margin = new Thickness(8, 2, 8, 6) };
    private static EffectModule? _copied;
    private readonly HashSet<string> _adjusted = new(StringComparer.Ordinal); // layers whose settings are shown in the Layers card
    private readonly List<Action> _refresh = [];
    private string? _id;

    public EffectModulesView(EffectStore store)
    {
        _store = store;
        AutomationProperties.SetName(_search, "Search settings");
        _search.TextChanged += (_, _) => Rebuild();
        Content = new StackPanel { Children = { _search, _cards } };
        store.Changed += (id, source) => { if (id == _id && !ReferenceEquals(source, this)) Rebuild(); };
        store.ListChanged += () => { if (_id is not null && store.Get(_id) is null) Show(null); };
    }

    public string? EffectId => _id;
    /// <summary>The user wants to see another effect, such as a layer of this one.</summary>
    public event Action<string>? OpenRequested;
    /// <summary>A layer was added.</summary>
    public event Action? Stacked;

    public void Show(string? id)
    {
        _id = _store.Get(id) is null ? null : id;
        Rebuild();
    }

    public void Rebuild()
    {
        _cards.Children.Clear();
        _refresh.Clear();
        _places.Clear();
        _search.IsVisible = _store.Get(_id) is not null;
        if (_store.Get(_id) is not { } effect) return;
        if (Filter.Length == 0)
        {
            _cards.Children.Add(ControlsCard(effect));
            _cards.Children.Add(_places["layers"] = EffectLayers.Card(_store, effect, id => OpenRequested?.Invoke(id), () => Stacked?.Invoke(), LayerSettings, Adjust));
        }
        foreach (var m in effect.Modules) if (Filter.Length == 0 || Has(m.Title) || Found(m.GetType()).Any()) _cards.Children.Add(Card(m));
        if (_cards.Children.Count == 0) _cards.Children.Add(new TextBlock { Text = "No setting found.", Classes = { "muted" }, FontSize = 12, Margin = new Thickness(12, 4) });
        Refresh();
    }

    private string Filter => (_search.Text ?? "").Trim();
    private bool Has(string text) => text.Contains(Filter, StringComparison.OrdinalIgnoreCase);
    /// <summary>The settings that match the search box. Lists match when a setting of their entries does.</summary>
    private IEnumerable<EffectSetting> Found(Type part) => EffectSetting.Of(part).Where(s => Has(s.Info.Label) || Has(s.Info.Help) || (typeof(IList).IsAssignableFrom(s.Type) && Found(s.Type.GetGenericArguments()[0]).Any()));

    // ------------------------------------------------------------------------------------------------ layers

    private static readonly string[] LayerKeys = ["when", "effect"]; // what "More effects" shows of a layer; the rest is in the Layers card

    /// <summary>Opens or closes the settings of a layer in the Layers card.</summary>
    private void Adjust(SubEffect layer)
    {
        if (!_adjusted.Remove(layer.Effect.Id ?? "")) _adjusted.Add(layer.Effect.Id ?? "");
        Rebuild();
    }

    private Control? LayerSettings(SubEffect layer)
    {
        if (!_adjusted.Contains(layer.Effect.Id ?? "") || _store.Get(_id) is not { } effect) return null;
        int index = effect.SubEffects.Effects.IndexOf(layer);
        var body = new StackPanel();
        AddSettings(body, layer, e => e.SubEffects.Effects.ElementAtOrDefault(index), $"subEffects.effects[{index}]", s => !LayerKeys.Contains(s.Key) && s.Key is not ("shown" or "behind"));
        AddAddedControls(body, layer, e => e.SubEffects.Effects.ElementAtOrDefault(index), $"subEffects.effects[{index}]");
        return body;
    }

    private void Refresh() { foreach (var r in _refresh) r(); }

    private void Edit(string what, Action<ParticleEffect> edit, string? key = null)
    {
        if (_id is null) return;
        _store.Edit(_id, what, edit, this, key);
        Refresh();
    }

    // ------------------------------------------------------------------------------------------------ cards

    private Control Card(EffectModule module)
    {
        var key = module.Key;
        EffectModule? Now(ParticleEffect e) => e.Modules.FirstOrDefault(m => m.Key == key);

        var body = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        var arrow = new TextBlock { FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Tokens.Muted };
        var fold = new Button
        {
            Classes = { "tool" }, Padding = new Thickness(2, 3), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, new TextBlock { Text = module.Title, FontWeight = FontWeight.SemiBold } } },
        };
        AutomationProperties.SetName(fold, module.Title);
        ToolTip.SetTip(fold, module.Help);
        void ShowFold()
        {
            body.IsVisible = Unfolded.Contains(key) || Filter.Length > 0;
            arrow.Text = body.IsVisible ? "▾" : "▸";
        }
        fold.Click += (_, _) => { if (!Unfolded.Remove(key)) Unfolded.Add(key); ShowFold(); };
        ShowFold();

        var reset = new Button { Classes = { "tool" }, Padding = new Thickness(4), Content = Icons.Make(Icons.Restart, 12) };
        AutomationProperties.SetName(reset, $"Reset {module.Title}");
        ToolTip.SetTip(reset, "Set everything in this module back to the start values");
        reset.Click += (_, _) => { Edit($"Reset {module.Title}", e => { if (Now(e) is { } m) { CopyDefaults(m); m.Links.Clear(); } }); Rebuild(); };

        var copy = new MenuItem { Header = "Copy these settings" };
        copy.Click += (_, _) =>
        {
            if (_store.Get(_id) is not { } e || Now(e) is not { } m) return;
            _copied = new ParticleEffect().Modules.First(x => x.Key == key);
            _copied.CopyFrom(m);
        };
        var paste = new MenuItem { Header = "Paste settings" };
        paste.Click += (_, _) =>
        {
            if (_copied is not { } from || from.Key != key) return;
            Edit($"Paste {module.Title}", e => { Now(e)?.CopyFrom(from); e.DropBrokenLinks(); }); // the other effect may not have the same controls
            Rebuild();
        };
        var menu = new MenuFlyout { Items = { copy, paste } };
        var toggle = EffectSocket.SwitchOf(module);
        menu.Opening += (_, _) =>
        {
            paste.IsEnabled = _copied?.Key == key;
            while (menu.Items.Count > 2) menu.Items.RemoveAt(2);
            if (toggle is null || _store.Get(_id) is not { } e) return;
            menu.Items.Add(new Separator());
            var group = new MenuItem { Header = "On or Off" };
            foreach (var item in toggle.Menu(e, EditAndRebuild)) group.Items.Add(item);
            menu.Items.Add(group);
        };
        var more = new Button { Classes = { "tool" }, Padding = new Thickness(5, 3), Content = "⋯", Flyout = menu };
        AutomationProperties.SetName(more, $"Copy or paste {module.Title}");
        ToolTip.SetTip(more, "Copy these settings to the same card of another effect");

        var header = new DockPanel();
        if (!module.Always)
        {
            var on = new CheckBox { IsChecked = module.Enabled, MinWidth = 0, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(on, $"Use {module.Title}");
            ToolTip.SetTip(on, $"Use {module.Title}. Switched off, it does nothing but keeps its settings.");
            on.IsCheckedChanged += (_, _) =>
            {
                bool use = on.IsChecked == true;
                Edit($"{(use ? "Use" : "Switch off")} {module.Title}", e => { if (Now(e) is { } m) m.Enabled = use; });
                if (use) { Unfolded.Add(key); ShowFold(); }
            };
            if (_store.Get(_id) is { } now && toggle?.From(now) is { } by && now.TypeOf(by) is not null)
            {
                on.IsEnabled = false;
                ToolTip.SetTip(on, $"The control {EffectSocket.SourceName(now, by)} switches this on and off. Disconnect it in the ⋯ menu.");
                ToolTip.SetShowOnDisabled(on, true);
            }
            DockPanel.SetDock(on, Dock.Left);
            header.Children.Add(on);
            _refresh.Add(() => body.Opacity = _store.Get(_id) is { } e && Now(e) is { Enabled: false } ? 0.55 : 1);
        }
        DockPanel.SetDock(reset, Dock.Right);
        header.Children.Add(reset);
        DockPanel.SetDock(more, Dock.Right);
        header.Children.Add(more);
        header.Children.Add(fold);

        body.Children.Add(new TextBlock { Text = module.Help, Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap });
        bool all = Filter.Length == 0 || Has(module.Title);
        var found = Found(module.GetType()).ToHashSet();
        AddSettings(body, module, Now, key, s => all || found.Contains(s));
        return _places[key] = new Border { Classes = { "card" }, Child = new StackPanel { Children = { header, body } } };
    }

    /// <summary>Gives every setting of <paramref name="part"/> the value a new effect has.</summary>
    private static void CopyDefaults(EffectPart part)
    {
        var fresh = Fresh(part);
        foreach (var s in EffectSetting.Of(part.GetType())) CopyDefault(s, part, fresh);
    }

    private static EffectPart Fresh(EffectPart part) => part is EffectModule m ? new ParticleEffect().Modules.First(x => x.Key == m.Key) : (EffectPart)Activator.CreateInstance(part.GetType())!;

    private static void CopyDefault(EffectSetting s, EffectPart part, EffectPart fresh)
    {
        if (s.Get(part) is IList list)
        {
            list.Clear();
            foreach (var item in (IList)s.Get(fresh)!) list.Add(item);
        }
        else s.Set(part, s.Get(fresh));
    }

    private void AddSettings(StackPanel body, EffectPart part, FindPart find, string path, Func<EffectSetting, bool>? only = null)
    {
        var grid = InspectorPanel.Grid2();
        grid.ColumnDefinitions[0].Width = new GridLength(104);
        int row = 0;
        foreach (var s in EffectSetting.Of(part.GetType()))
        {
            if (only?.Invoke(s) == false) continue;
            if (typeof(IList).IsAssignableFrom(s.Type)) { body.Children.Add(ListEditor(s, find, $"{path}.{s.Key}")); continue; }
            var editor = Editor(part, s, find, $"{path}.{s.Key}");
            AutomationProperties.SetName(editor, s.Info.Label);
            var socket = part is EffectControl ? null : EffectSocket.Of(s, find);
            if (socket is not null) editor = WithLink(editor, socket);
            var label = InspectorPanel.AddRow(grid, row++, s.Info.Label, editor, s.Info.Help + (Draggable(s) ? "\n\nDrag left or right to change it. Hold Shift for small steps." : "") + (socket is null ? "\n\nRight-click to reset it." : "\n\nRight-click to reset it, or to make it a simple control."));
            label.Background = Brushes.Transparent; // the whole label takes clicks
            var toDefault = new MenuItem { Header = $"Reset \"{s.Info.Label}\"" };
            toDefault.Click += (_, _) => { Edit($"Reset {s.Info.Label}", e => { if (find(e) is { } p) { CopyDefault(s, p, Fresh(p)); p.Links.Remove(s.Key); } }); Rebuild(); };
            label.ContextMenu = new ContextMenu { Items = { toDefault } };
            if (socket is not null) AddLinkMenu(label.ContextMenu, socket);
            if (Draggable(s)) MakeDraggable(label, s, find, $"{path}.{s.Key}");
            bool layer = part is SubEffect && path.StartsWith("subEffects.effects", StringComparison.Ordinal) && only is null && !LayerKeys.Contains(s.Key);
            if (s.Info.ShowWhen is not null || layer)
                _refresh.Add(() => { if (_store.Get(_id) is { } e && find(e) is { } p) label.IsVisible = editor.IsVisible = s.IsShown(p) && !(layer && p is SubEffect { When: SubEffectWhen.Together }); });
        }
        if (row > 0) body.Children.Insert(Math.Min(1, body.Children.Count), grid);
    }

    private static bool Draggable(EffectSetting s) => s.Type == typeof(float) || s.Type == typeof(int) || s.Type == typeof(ParticleValue);

    /// <summary>Dragging the name of a number changes it. Curves are scaled as a whole. One drag is one undo step.</summary>
    private void MakeDraggable(TextBlock label, EffectSetting s, FindPart find, string path)
    {
        label.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeWestEast);
        (double X, object Value, int Drag)? start = null;
        label.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(label).Properties.IsLeftButtonPressed || _store.Get(_id) is not { } effect || find(effect) is not { } p) return;
            start = (e.GetPosition(this).X, s.Get(p)!, ++_drags);
            e.Pointer.Capture(label);
            e.Handled = true;
        };
        label.PointerMoved += (_, e) =>
        {
            if (start is not { } from) return;
            double by = (e.GetPosition(this).X - from.X) * (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) ? 0.1 : 1);
            if (Dragged(from.Value, (float)by, s) is not { } value || _store.Get(_id) is not { } effect || find(effect) is not { } now || Equals(s.Get(now), value)) return;
            Edit($"Change {s.Info.Label}", x => { if (find(x) is { } p) s.Set(p, value); }, $"{path}#{from.Drag}");
        };
        label.PointerReleased += (_, e) => { start = null; e.Pointer.Capture(null); };
        label.PointerCaptureLost += (_, _) => start = null;
    }

    private static int _drags;

    /// <summary>The value after dragging by some pixels. 100 pixels double a number, or go through a tenth of a small range when it is 0.</summary>
    private static object? Dragged(object value, float pixels, EffectSetting s)
    {
        float Step(float v) => MathF.Max(MathF.Abs(v), High(s) <= 1 ? 0.5f : 1) * 0.01f;
        float Move(float v, float step) => Limit(MathF.Round(v + pixels * step, 3), s);
        switch (value)
        {
            case float f: return Move(f, Step(f));
            case int i: return (int)MathF.Round(Limit(i + pixels * MathF.Max(Step(i), 0.1f), s));
            case ParticleValue { Mode: ValueMode.Fixed } v: return (ParticleValue)Move(v.Min, Step(v.Min));
            case ParticleValue { Mode: ValueMode.Random } v:
                float step = Step(MathF.Max(MathF.Abs(v.Min), MathF.Abs(v.Max)));
                return (ParticleValue)(Move(v.Min, step), Move(v.Max, step));
            case ParticleValue { Curve: { } c } v:
                float by = MathF.Pow(2, pixels / 100);
                return v.Curve2 is { } c2 ? new ParticleValue(Scaled(c, by, s), Scaled(c2, by, s)) : new ParticleValue(Scaled(c, by, s));
            default: return null;
        }
    }

    private static ParticleCurve Scaled(ParticleCurve c, float by, EffectSetting s) => c.Times(by).Within(Low(s), High(s));

    /// <summary>Bursts and added effects: a small card for each entry.</summary>
    private Control ListEditor(EffectSetting s, FindPart find, string path)
    {
        var type = s.Type.GetGenericArguments()[0];
        var one = type == typeof(ParticleBurst) ? "burst" : "effect";
        var panel = new StackPanel { Spacing = 4 };
        var items = _store.Get(_id) is { } effect && find(effect) is { } owner ? (IList)s.Get(owner)! : Array.Empty<object>();
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            var remove = new Button { Classes = { "tool" }, Padding = new Thickness(4), Content = Icons.Make(Icons.Close, 11) };
            AutomationProperties.SetName(remove, $"Remove {one} {i + 1}");
            ToolTip.SetTip(remove, $"Remove this {one}");
            remove.Click += (_, _) => { Edit($"Remove {one}", e => { if (find(e) is { } p && (IList)s.Get(p)! is var l && index < l.Count) l.RemoveAt(index); }); Rebuild(); };
            DockPanel.SetDock(remove, Dock.Right);
            var card = new StackPanel
            {
                Children = { new DockPanel { Children = { remove, new TextBlock { Text = $"{char.ToUpperInvariant(one[0])}{one[1..]} {i + 1}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center } } } },
            };
            FindPart entry = e => find(e) is { } p && (IList)s.Get(p)! is var l && index < l.Count ? (EffectPart)l[index]! : null;
            AddSettings(card, (EffectPart)items[i]!, entry, $"{path}[{i}]");
            if (items[i] is SubEffect { When: not SubEffectWhen.Together } added) AddAddedControls(card, added, entry, $"{path}[{i}]");
            panel.Children.Add(new Border { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 3), Child = card });
        }
        var add = new Button { Content = $"Add {one}", FontSize = 12, IsEnabled = items.Count < ParticleEffect.MaxListItems };
        ToolTip.SetTip(add, s.Info.Help);
        add.Click += (_, _) => { Edit($"Add {one}", e => { if (find(e) is { } p) ((IList)s.Get(p)!).Add(Activator.CreateInstance(type)); }); Rebuild(); };
        panel.Children.Add(add);
        return panel;
    }

    // ------------------------------------------------------------------------------------------------ editors

    private Control Editor(EffectPart part, EffectSetting s, FindPart find, string path)
    {
        object? Now() => _store.Get(_id) is { } e && find(e) is { } p ? s.Get(p) : s.Get(part);
        void Set(object? value) => Edit($"Change {s.Info.Label}", e => { if (find(e) is { } p) s.Set(p, value); }, path);
        var value = s.Get(part);
        switch (value)
        {
            case bool on:
            {
                var box = new CheckBox { IsChecked = on };
                box.IsCheckedChanged += (_, _) => Set(box.IsChecked == true);
                return box;
            }
            case float:
            case int:
                return Live(Number(() => Convert.ToSingle(Now(), CultureInfo.InvariantCulture), f => Set(value is int ? (object)(int)MathF.Round(f) : f), s), () => Convert.ToSingle(Now(), CultureInfo.InvariantCulture));
            case Enum:
            {
                var names = Enum.GetNames(s.Type);
                var combo = new ComboBox { ItemsSource = names.Select(Words).ToList(), SelectedIndex = Array.IndexOf(names, value.ToString()), HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
                combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) Set(Enum.Parse(s.Type, names[combo.SelectedIndex])); };
                return combo;
            }
            case Vector2:
                return InspectorPanel.VectorEditor(2, i => ((Vector2)Now()!)[i], (i, f) => { var v = (Vector2)Now()!; v[i] = Math.Clamp(f, -Biggest, Biggest); Set(v); });
            case TsColor color:
                return InspectorPanel.ColorEditor(color, false, c => Set(c));
            case AssetRef asset:
                return AssetPicker(asset, s.Info.AssetType, r => Set(r));
            case ParticleValue:
                return ValueEditor(() => (ParticleValue)Now()!, v => Set(v), s);
            case ParticleGradient:
            {
                var thumb = new GradientThumb(() => (ParticleGradient)Now()!) { Height = 18 };
                return Opens(thumb, () =>
                {
                    var editor = new GradientEditor((ParticleGradient)Now()!);
                    editor.Changed += g => { Set(g); thumb.InvalidateVisual(); };
                    return editor;
                });
            }
            default:
            {
                var text = new TextBox { Text = value as string ?? "", Classes = { "field" }, MaxLength = 200 };
                InspectorPanel.Commit(text, t => Set(t.Trim()));
                return text;
            }
        }
    }

    /// <summary>Keeps the text of a number up to date while the value is changed in another way.</summary>
    private TextBox Live(TextBox box, Func<float> get)
    {
        _refresh.Add(() => { if (!box.IsFocused && InspectorPanel.FormatNumber(get()) is var text && box.Text != text) box.Text = text; });
        return box;
    }

    private static TextBox Number(Func<float> get, Action<float> set, EffectSetting s)
    {
        var box = new TextBox { Text = InspectorPanel.FormatNumber(get()), Classes = { "field" } };
        InspectorPanel.Commit(box, text =>
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f)) set(Limit(f, s));
            box.Text = InspectorPanel.FormatNumber(get());
        });
        return box;
    }

    private static float Low(EffectSetting s) => double.IsNaN(s.Info.Min) ? -Biggest : (float)s.Info.Min;
    private static float High(EffectSetting s) => double.IsNaN(s.Info.Max) ? Biggest : (float)s.Info.Max;
    private static float Limit(float f, EffectSetting s) => Math.Clamp(f, Low(s), High(s));

    private static readonly (ValueMode Mode, string Name)[] Modes =
        [(ValueMode.Fixed, "One number"), (ValueMode.Random, "Random between two numbers"), (ValueMode.Curve, "Changes over time"), (ValueMode.RandomCurve, "Random between two curves")];

    /// <summary>A number, two numbers or a curve, with a menu that switches between them.</summary>
    private Control ValueEditor(Func<ParticleValue> get, Action<ParticleValue> set, EffectSetting s)
    {
        var field = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var menu = new MenuFlyout();
        var mode = new Button { Content = "▾", FontSize = 11, Padding = new Thickness(6, 3), Margin = new Thickness(3, 0, 0, 0), Flyout = menu };
        AutomationProperties.SetName(mode, $"{s.Info.Label}: kind of value");
        foreach (var (m, name) in Modes)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio };
            item.Click += (_, _) =>
            {
                var v = get().As(m);
                set(v.Curve is null ? v : Fit(v));
                Show();
            };
            menu.Items.Add(item);
        }
        menu.Opening += (_, _) => { for (int i = 0; i < Modes.Length; i++) ((MenuItem)menu.Items[i]!).IsChecked = get().Mode == Modes[i].Mode; };
        Show();
        DockPanel.SetDock(mode, Dock.Right);
        return new DockPanel { Children = { mode, field } };

        ParticleValue Fit(ParticleValue v) => v.Curve2 is { } second ? new(v.Curve!.Within(Low(s), High(s)), second.Within(Low(s), High(s))) : new(v.Curve!.Within(Low(s), High(s)));

        void Show()
        {
            ToolTip.SetTip(mode, Modes.First(m => m.Mode == get().Mode).Name);
            switch (get().Mode)
            {
                case ValueMode.Fixed:
                    field.Content = Live(Named(Number(() => get().Min, f => set(f), s), s.Info.Label), () => get().Min);
                    break;
                case ValueMode.Random:
                    var lo = Live(Named(Number(() => get().Min, f => set((f, get().Max)), s), $"{s.Info.Label}, from"), () => get().Min);
                    var hi = Live(Named(Number(() => get().Max, f => set((get().Min, f)), s), $"{s.Info.Label}, to"), () => get().Max);
                    var dash = new TextBlock { Text = "to", FontSize = 11, Foreground = Tokens.Muted, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(dash, 1);
                    Grid.SetColumn(hi, 2);
                    field.Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Children = { lo, dash, hi } };
                    break;
                default:
                    var thumb = new CurveThumb(get) { Height = 22 };
                    _refresh.Add(thumb.InvalidateVisual);
                    field.Content = Opens(thumb, () =>
                    {
                        var editor = new CurveEditor(get().Curve!, get().Curve2, Low(s), High(s));
                        editor.Changed += (a, b) => { set(b is null ? new ParticleValue(a) : new ParticleValue(a, b)); thumb.InvalidateVisual(); };
                        return editor;
                    });
                    break;
            }
        }
    }

    private static TextBox Named(TextBox box, string name) { AutomationProperties.SetName(box, name); return box; }

    /// <summary>A button that shows a picture of the value and opens its editor.</summary>
    private static Button Opens(Control picture, Func<Control> editor)
    {
        var flyout = new Flyout { Placement = PlacementMode.LeftEdgeAlignedTop };
        flyout.Opening += (_, _) => flyout.Content = editor();
        var button = new Button { Content = picture, Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Flyout = flyout };
        ToolTip.SetTip(button, "Click to edit");
        return button;
    }

    private Control AssetPicker(AssetRef current, AssetType type, Action<AssetRef> set)
    {
        var choices = type == AssetType.ParticleEffect
            ? _store.All.Where(e => e.Id != _id).Select(e => (e.Id, e.Name)).ToList()
            : (_store.Project?.Assets.Assets ?? []).Where(a => a.Type == type).OrderBy(a => a.RelativePath).Select(a => (a.Id, Name: a.RelativePath)).ToList();
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
        combo.Items.Add("(none)");
        foreach (var (_, name) in choices) combo.Items.Add(name);
        int at = choices.FindIndex(c => c.Id == current.Id);
        if (!current.IsEmpty && at < 0) combo.Items.Add($"(missing {current.Id})");
        combo.SelectedIndex = current.IsEmpty ? 0 : at < 0 ? combo.Items.Count - 1 : at + 1;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex == 0) set(AssetRef.None);
            else if (combo.SelectedIndex > 0 && combo.SelectedIndex <= choices.Count) set(new AssetRef(choices[combo.SelectedIndex - 1].Id));
        };
        return combo;
    }

    /// <summary>"CircleEdge" → "Circle edge".</summary>
    internal static string Words(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));
}
