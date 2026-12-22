using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.MainWindow;
using Tessera.Particles;

namespace Tessera.Editor.Effects;

/// <summary>
/// The Effects workspace: the project's effects and the preset library on the left, the preview in the middle. The module
/// cards of the selected effect (<see cref="Modules"/>) are shown in the window's right panel.
/// </summary>
public sealed class EffectWorkspace : UserControl
{
    private readonly EffectStore _store;
    private readonly EffectPreview _preview = new();
    private readonly EffectModulesView _modules;
    private readonly EffectConnectView _connect;
    private readonly ToggleButton _showConnect = new() { Content = "Connect", FontSize = 12, Padding = new Thickness(8, 4) };
    private readonly Grid _middle;
    private GridLength _connectHeight = new(1.2, GridUnitType.Star); // as the user left it
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBox _search = new() { Classes = { "field" }, Watermark = "Search effects and presets", Margin = new Thickness(8, 4) };
    private readonly Button _back = Text("← Back", "Back to the whole effect");
    private readonly Button _add, _stack, _duplicate, _rename, _delete, _toScene;
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _hint = new() { Classes = { "muted" }, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
    private string? _around; // the effect that a layer was opened from; it can go on playing while the layer is changed
    private readonly ToggleButton _inWhole = new() { Content = "In Whole Effect", IsChecked = true, FontSize = 12, Padding = new Thickness(8, 4) };
    private string? _effect, _last; // _last: the effect shown before a preset, which presets are stacked on
    private ParticlePreset? _preset; // also what a maker makes, so it can be previewed, added and stacked like any preset
    private EffectMaker? _maker;
    private readonly IReadOnlyList<EffectMaker> _makers = EffectMaker.All(); // keep their settings while the editor is open
    private readonly EffectMakerView _makerView = new();

    /// <summary>The right panel of this workspace.</summary>
    public Control Modules { get; }
    public EffectPreview Preview => _preview;
    public EffectConnectView Connect => _connect;
    public EffectModulesView ModulesView => _modules;
    /// <summary>The selected effect of the project, or null.</summary>
    public string? Selected => _effect;
    public ParticlePreset? SelectedPreset => _preset;
    public EffectMaker? SelectedMaker => _maker;

    /// <summary>Another effect was selected.</summary>
    public event Action? StateChanged;
    public event Action<ParticleEffect>? AddToSceneRequested;
    /// <summary>Asks for a new name; returns null when it was cancelled.</summary>
    public Func<string, Task<string?>>? AskName { get; set; }
    /// <summary>Asks whether to delete the effect, naming what uses it.</summary>
    public Func<ParticleEffect, Task<bool>>? AskDelete { get; set; }

    public EffectWorkspace(EffectStore store)
    {
        _store = store;
        _modules = new EffectModulesView(store);
        AutomationProperties.SetName(_search, "Search effects and presets");
        _search.TextChanged += (_, _) => BuildList();

        _makerView.Changed += () =>
        {
            if (_preset is null) return;
            var (library, id) = Library(_preset);
            _preview.Canvas.Replace(library, id);
            ShowTitle();
        };

        var menu = new MenuFlyout();
        foreach (var m in _makers)
        {
            var item = new MenuItem { Header = $"Make Your Own {m.Name}" };
            ToolTip.SetTip(item, m.Help);
            item.Click += (_, _) => Select(m);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        foreach (var category in ParticlePresets.Categories)
        {
            var group = new MenuItem { Header = category };
            foreach (var p in ParticlePresets.All.Where(p => p.Category == category))
            {
                var item = new MenuItem { Header = p.Name };
                ToolTip.SetTip(item, p.Description);
                item.Click += (_, _) => AddPreset(p);
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }
        var create = Tool(Icons.Add, "New effect");
        create.Flyout = menu;
        _duplicate = Text("Duplicate", "Make a copy of this effect");
        _rename = Text("Rename", "Give this effect another name. Objects that use it keep it.");
        _delete = Tool(Icons.Delete, "Delete this effect");
        _toScene = Text("Add to Scene", "Put an object with this effect into the open scene");
        _add = Text("Add to Project", "Put this effect into your project, where you can change everything");
        _add.Classes.Add("accent");
        _stack = Text("Stack", "");
        _stack.MaxWidth = 190;
        ToolTip.SetShowOnDisabled(_stack, true);
        _stack.Click += (_, _) => StackPreset();
        _connect = new EffectConnectView(store);
        _connect.Canvas.PieceChosen += _modules.Reveal;
        ToolTip.SetTip(_showConnect, "Shows the effect as pieces that you connect with wires");
        _showConnect.IsCheckedChanged += (_, _) => ShowConnect();
        _connect.Canvas.OpenRequested += OpenLayer;
        _modules.OpenRequested += OpenLayer;
        void OpenLayer(string id)
        {
            // Going into a layer keeps the effect around it, going anywhere else does not.
            var from = _around ?? _effect;
            Select(id);
            if (from is null || _effect is null || from == _effect || !Contains(from, _effect)) return;
            _around = from;
            ShowSelection();
        }
        ToolTip.SetTip(_inWhole, "Plays the effect this layer belongs to while you change the layer. Switch it off to see only the layer.");
        _inWhole.IsCheckedChanged += (_, _) => ShowSelection();
        _back.Click += (_, _) => Select(_around);
        _modules.Stacked += () => _preview.Canvas.Restart(); // layers that play once start now
        _duplicate.Click += (_, _) => { if (_effect is not null && _store.Duplicate(_effect) is { } e) Select(e.Id); };
        _rename.Click += async (_, _) => await RenameAsync();
        _delete.Click += async (_, _) => await DeleteAsync();
        _toScene.Click += (_, _) => { if (_store.Get(_effect) is { } e) AddToSceneRequested?.Invoke(e); };
        _add.Click += (_, _) => { if (_preset is { } p) AddPreset(p); };

        var heading = new DockPanel { Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(create, Dock.Right);
        heading.Children.Add(create);
        heading.Children.Add(new TextBlock { Text = "EFFECTS", Classes = { "panelTitle" } });
        var left = new DockPanel();
        foreach (var c in new Control[] { heading, _search }) { DockPanel.SetDock(c, Dock.Top); left.Children.Add(c); }
        left.Children.Add(new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _back, _inWhole, _showConnect, _stack, _add, _toScene, _duplicate, _rename, _delete } };
        DockPanel.SetDock(actions, Dock.Right);
        var bar = new Border
        {
            Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 5),
            Child = new DockPanel { Children = { actions, _title } },
        };
        DockPanel.SetDock(bar, Dock.Top);
        var split = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = Tokens.Border, Height = 5 };
        AutomationProperties.SetName(split, "Resize the Connect view");
        Grid.SetRow(split, 1);
        Grid.SetRow(_connect, 2);
        _middle = new Grid { RowDefinitions = new RowDefinitions("*,Auto,0"), Children = { _preview, split, _connect } };
        _connect.IsVisible = split.IsVisible = false;
        var center = new DockPanel { Children = { bar, _middle } };

        var leftBorder = new Border { Classes = { "panel" }, BorderThickness = new Thickness(0, 0, 1, 0), Child = left };
        Grid.SetColumn(center, 1);
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*"), Children = { leftBorder, center } };

        var title = new TextBlock { Text = "EFFECT SETTINGS", Classes = { "panelTitle" } };
        DockPanel.SetDock(title, Dock.Top);
        Modules = new DockPanel
        {
            Children = { title, new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new StackPanel { Children = { _hint, _makerView, _modules } } } },
        };

        store.Changed += (_, _) => { if (_effect is not null) _preview.Canvas.Invalidate(); }; // also when an effect it adds was edited
        store.ListChanged += OnListChanged;
        ShowSelection();
    }

    private static Button Tool(string icon, string name)
    {
        var b = new Button { Classes = { "tool" }, Content = Icons.Make(icon) };
        ToolTip.SetTip(b, name);
        AutomationProperties.SetName(b, name);
        return b;
    }

    private static Button Text(string label, string tip)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(b, tip);
        return b;
    }

    // ------------------------------------------------------------------------------------------------ selection

    /// <summary>Shows an effect of the project.</summary>
    public void Select(string? id)
    {
        (_effect, _preset, _maker, _around) = (_store.Get(id)?.Id, null, null, null);
        _last = _effect;
        ShowSelection();
    }

    /// <summary>Plays a preset without adding it to the project.</summary>
    public void Select(ParticlePreset preset)
    {
        (_effect, _preset, _maker, _around) = (null, preset, null, null);
        ShowSelection();
    }

    /// <summary>Shows the sliders of a maker and plays what it makes, without adding it to the project.</summary>
    public void Select(EffectMaker maker)
    {
        (_effect, _maker, _around) = (null, maker, null);
        _makerView.Show(maker);
        _preset = new ParticlePreset($"make:{maker.Name}", maker.Name, "", maker.Help, () => maker.Build(_makerView.EffectName));
        ShowSelection();
    }

    /// <summary>Copies a preset into the project and selects it.</summary>
    public void AddPreset(ParticlePreset preset)
    {
        if (_store.Add(preset.Build()) is { } e) Select(e.Id);
    }

    /// <summary>Adds the shown preset as a layer of the effect that was selected before it.</summary>
    public void StackPreset()
    {
        if (_preset is { } p && _store.Get(_last) is { } e && _store.Stack(e.Id, p) is not null) Select(e.Id);
    }

    /// <summary>Whether <paramref name="id"/> is played by <paramref name="outer"/>, directly or through another effect.</summary>
    private bool Contains(string outer, string id, int depth = 0) =>
        depth <= ParticleProgram.MaxDepth && _store.Get(outer) is { } e && e.UsedEffects.Any(u => u == id || Contains(u, id, depth + 1));

    private void OnListChanged()
    {
        if (_effect is not null && _store.Get(_effect) is null) { Select((string?)null); return; }
        if (_around is not null && _store.Get(_around) is null) { _around = null; ShowSelection(); return; }
        BuildList();
        ShowTitle();
    }

    private void ShowConnect()
    {
        bool show = _showConnect.IsChecked == true;
        if (_middle.RowDefinitions[2].Height is { Value: > 0 } now) _connectHeight = now;
        _middle.RowDefinitions[2].Height = show ? _connectHeight : new GridLength(0);
        _middle.RowDefinitions[2].MinHeight = _middle.RowDefinitions[0].MinHeight = show ? 120 : 0;
        _middle.Children[1].IsVisible = _connect.IsVisible = show;
        // Nothing is prepared for it while it is closed.
        _connect.Show(show ? _effect : null, _preset is not null ? "Press \"Add to Project\" first. Then you can connect its pieces here." : "Choose one of your effects on the left.");
    }

    private void ShowSelection()
    {
        if (_preset is { } p)
        {
            var (library, id) = Library(p);
            _preview.Canvas.Show(library, id, _store.Project);
        }
        else _preview.Canvas.Show(_store.Library, _around is not null && _inWhole.IsChecked == true ? _around : _effect, _store.Project);
        _modules.Show(_effect);
        ShowConnect();
        _hint.IsVisible = _effect is null && _maker is null;
        _makerView.IsVisible = _maker is not null;
        _hint.Text = _preset is not null ? $"{_preset.Description}\n\nPress \"Add to Project\" to use this preset and change it.{(_store.Get(_last) is { } last ? $"\n\nPress \"Stack on {last.Name}\" to play it together with that effect." : "")}" : "Choose an effect on the left, or one under \"Make your own\" to build one with sliders.";
        BuildList();
        ShowTitle();
        StateChanged?.Invoke();
    }

    private static (ParticleEffectLibrary Library, string Id) Library(ParticlePreset preset)
    {
        var library = new ParticleEffectLibrary();
        var effects = preset.Build();
        foreach (var e in effects) library.Put(e);
        return (library, effects[0].Id);
    }

    private void ShowTitle()
    {
        _title.Text = _store.Get(_effect)?.Name ?? (_maker is { } m ? $"New {m.Name.ToLowerInvariant()}" : _preset is { } p ? $"Preset: {p.Name}" : "No effect selected");
        _add.IsVisible = _preset is not null;
        _back.IsVisible = _inWhole.IsVisible = _around is not null;
        if (_store.Get(_around) is { } whole) _title.Text = $"{whole.Name} ▸ {_title.Text}";
        _add.IsEnabled = _store.Project is not null;
        var below = _preset is null ? null : _store.Get(_last);
        _stack.IsVisible = below is not null;
        if (below is not null)
        {
            var problem = _store.WhyNotStack(below.Id, _preset!);
            _stack.Content = new TextBlock { Text = $"Stack on {below.Name}", TextTrimming = TextTrimming.CharacterEllipsis };
            AutomationProperties.SetName(_stack, $"Stack on {below.Name}");
            _stack.IsEnabled = problem is null;
            ToolTip.SetTip(_stack, problem ?? $"Plays this together with '{below.Name}'");
        }
        _toScene.IsVisible = _duplicate.IsVisible = _rename.IsVisible = _delete.IsVisible = _effect is not null;
    }

    /// <summary>Called when another project was opened.</summary>
    public void Reload()
    {
        _preview.Canvas.ClearImages();
        Select(_store.Get(_effect)?.Id ?? _store.All.FirstOrDefault()?.Id);
    }

    // ------------------------------------------------------------------------------------------------ list

    private void BuildList()
    {
        _list.Children.Clear();
        var search = (_search.Text ?? "").Trim();
        bool Matches(params string[] words) => search.Length == 0 || words.Any(w => w.Contains(search, StringComparison.OrdinalIgnoreCase));

        var makers = _makers.Where(m => Matches(m.Name, m.Help, "make")).ToList();
        if (makers.Count > 0) Heading("Make your own");
        foreach (var m in makers) Row(m.Name, $"Make your own {m.Name}", m.Help, m == _maker, () => Select(m));
        Heading("In this project");
        var mine = _store.All.Where(e => Matches(e.Name)).ToList();
        foreach (var e in mine) Row(_store.IsChanged(e.Id) ? e.Name + " *" : e.Name, e.Name, _store.IsChanged(e.Id) ? "Has unsaved changes" : e.RelativePath, e.Id == _effect, () => Select(e.Id));
        if (mine.Count == 0) Note(search.Length > 0 ? "Nothing found." : "None yet. Make your own above, or choose a preset below.");
        if (_store.LoadProblems.Count > 0) Note($"⚠ {_store.LoadProblems.Count} problem(s) kept effect files from opening. The files are unchanged; see the console.");
        int found = 0;
        foreach (var category in ParticlePresets.Categories)
        {
            var presets = ParticlePresets.All.Where(p => p.Category == category && Matches(p.Name, p.Description, p.Category)).ToList();
            if (presets.Count == 0) continue;
            found += presets.Count;
            Heading($"Presets: {category}");
            foreach (var p in presets) Row(p.Name, $"Preset {p.Name}", p.Description, p.Id == _preset?.Id, () => Select(p));
        }
        if (found == 0) Note("No preset found.");

        void Heading(string text) => _list.Children.Add(new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Tokens.Muted, Margin = new Thickness(10, 10, 10, 3) });
        void Note(string text) => _list.Children.Add(new TextBlock { Text = text, FontSize = 11, Classes = { "muted" }, Margin = new Thickness(10, 2), TextWrapping = TextWrapping.Wrap });
        void Row(string text, string name, string? tip, bool selected, Action click)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }, FontSize = 12, Padding = new Thickness(12, 4), CornerRadius = new CornerRadius(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = selected ? Tokens.Selected : Brushes.Transparent, FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
            };
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => click();
            _list.Children.Add(b);
        }
    }

    private async Task RenameAsync()
    {
        if (_store.Get(_effect) is not { } e || AskName is null) return;
        if (await AskName(e.Name) is { } name) _store.Rename(e.Id, name);
    }

    private async Task DeleteAsync()
    {
        if (_store.Get(_effect) is not { } e || AskDelete is null || !await AskDelete(e)) return;
        _store.Delete(e.Id);
    }
}
