using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Editor.Inspector;
using Tessera.Editor.MainWindow;
using Tessera.Projects;
using Tessera.Rendering3D;
using Color = Tessera.Core.Color;

namespace Tessera.Editor.Materials;

/// <summary>
/// Changes one material of the project, with a preview and undo. Nothing is written before the user saves, and saving keeps the
/// old version in the project's backups.
/// </summary>
public sealed class MaterialWindow : Window
{
    private const int MaxSteps = 200;
    private const float MaxTiling = 1000;

    /// <summary>Starting points. They keep the color and the picture.</summary>
    private static readonly (string Label, string Tip, float Metal, float Rough, bool Glows)[] Kinds =
    [
        ("Matte", "Like chalk, cloth or earth: no shine", 0, 1, false),
        ("Plastic", "Smooth, with a white highlight", 0, 0.3f, false),
        ("Metal", "Brushed metal: the highlight has the color of the surface", 1, 0.45f, false),
        ("Polished", "Smooth metal with a small, bright highlight", 1, 0.15f, false),
        ("Glowing", "Gives off light in its own color. It doesn't light up other things.", 0, 0.6f, true),
    ];

    private readonly GameProject _project;
    private readonly MaterialPreview _preview;
    private readonly StackPanel _form = new() { Spacing = 6 };
    private readonly TextBlock _says = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _undoButton, _redoButton, _save;
    private readonly List<Material> _undo = [], _redo = [];
    private readonly Stopwatch _sinceChange = new();
    private string? _changing;
    private Material _material, _saved;
    private bool _closing, _building;

    public MaterialWindow(GameProject project, Material material)
    {
        _project = project;
        _material = material;
        _saved = material;
        _preview = new MaterialPreview(project.Assets, new SurfacePictures()) { MinWidth = 200, MinHeight = 200 };
        Width = 760;
        Height = 560;
        MinWidth = 620;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _undoButton = Make("Undo", "Takes the last change back (Ctrl+Z)", Undo);
        _redoButton = Make("Redo", "Makes the change again (Ctrl+Y)", Redo);
        _save = Make("Save", "Writes the changes. The version from before stays under File > Restore a Backup. (Ctrl+S)", () => Save(), accent: true);
        var ball = new RadioButton { Content = "Ball", IsChecked = true, FontSize = 12 };
        var box = new RadioButton { Content = "Box", FontSize = 12 };
        box.IsCheckedChanged += (_, _) => _preview.OnBox = box.IsChecked == true;

        var body = new DockPanel { Margin = new Thickness(14) };
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var files = Row(_undoButton, _redoButton, _save, Make("Close", "Closes this window", Close));
        DockPanel.SetDock(files, Dock.Right);
        bottom.Children.Add(files);
        bottom.Children.Add(_says);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);

        var show = Row(new TextBlock { Text = "Show on", Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, ball, box);
        show.Margin = new Thickness(8);
        DockPanel.SetDock(show, Dock.Bottom);
        var stage = new Border
        {
            BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), Background = Tokens.Background,
            Child = new DockPanel { Children = { show, _preview } },
        };
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,14,320") };
        _form.Margin = new Thickness(0, 0, 14, 0); // room for the scroll bar, which would cover the numbers
        var scroll = new ScrollViewer { Content = _form, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(scroll, 2);
        split.Children.Add(stage);
        split.Children.Add(scroll);
        body.Children.Add(split);
        Content = body;
        AddHandler(KeyDownEvent, OnKeys, Avalonia.Interactivity.RoutingStrategies.Bubble);
        BuildForm();
        UpdateState();
    }

    public Material Material => _material;
    public bool IsDirty => !_material.Same(_saved);
    /// <summary>True when something was written.</summary>
    public bool WasSaved { get; private set; }

    private static Button Make(string label, string tip, Action click, bool accent = false)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(10, 4), HorizontalContentAlignment = HorizontalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private static StackPanel Row(params Control[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(items);
        return row;
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        // A text field has its own undo, so it comes first.
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
        if (e.Key == Key.Z) { if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Redo(); else Undo(); }
        else if (e.Key == Key.Y) Redo();
        else if (e.Key == Key.S) { _save.Focus(); Save(); } // leaving a text field takes over what was typed
        else return;
        e.Handled = true;
    }

    // ---------------------------------------------------------------------------------------------- fields

    /// <summary>Fills the fields from the material. Done again after undo and after choosing a kind.</summary>
    private void BuildForm()
    {
        _building = true;
        _form.Children.Clear();
        var kinds = new WrapPanel();
        foreach (var (label, tip, metal, rough, glows) in Kinds)
        {
            var b = Make(label, tip, () =>
            {
                Change("kind " + label, m => { m.Metallic = metal; m.Roughness = rough; m.Unlit = false; m.Emissive = glows ? m.BaseColor with { A = 1 } : Color.Black; });
                BuildForm();
            });
            b.Margin = new Thickness(0, 0, 6, 6);
            kinds.Children.Add(b);
        }
        Heading("Start from");
        _form.Children.Add(kinds);

        Heading("Surface");
        Field("Color", "The color of the surface. A picture is mixed with it, so choose white to see the picture as it is.",
            InspectorPanel.ColorEditor(_material.BaseColor, false, c => Change("color", m => m.BaseColor = c with { A = m.BaseColor.A }), alpha: false));
        Field("Solid", "100 % is solid. Less is see-through: 30 % looks like glass, and 0 % is invisible.", Percent("Solid", Math.Clamp(_material.BaseColor.A, 0, 1), v => m => m.BaseColor = m.BaseColor with { A = v }));
        Field("Picture", "A picture on the surface. Import pictures under Assets.", PictureChoice());
        Field("Repeat across", "How often the picture is repeated from left to right", Count(_material.Tiling.X, "Repeat across", v => m => m.Tiling = new Vector2(v, m.Tiling.Y), "across"));
        Field("Repeat down", "How often the picture is repeated from top to bottom", Count(_material.Tiling.Y, "Repeat down", v => m => m.Tiling = new Vector2(m.Tiling.X, v), "down"));

        Heading("Shine");
        var metalSlider = Percent("Metal", _material.Metallic, v => m => m.Metallic = v);
        var roughSlider = Percent("Roughness", _material.Roughness, v => m => m.Roughness = v);
        Field("Metal", "0 % is wood, stone or plastic. 100 % is metal: what it mirrors takes the color of the surface.", metalSlider);
        Field("Roughness", "0 % is as smooth as glass, with a small, bright highlight. 100 % doesn't shine.", roughSlider);

        Heading("Light");
        Field("Glow", "Light the surface gives off by itself. Black means none. It doesn't light up other things.",
            InspectorPanel.ColorEditor(_material.Emissive, false, c => Change("glow", m => m.Emissive = c), alpha: false));
        var unlit = new CheckBox { Content = "Ignore lights and shadows", IsChecked = _material.Unlit, FontSize = 12 };
        ToolTip.SetTip(unlit, "Always shows the plain color and picture, for example for a sky or a sign");
        unlit.IsCheckedChanged += (_, _) => { Change("unlit", m => m.Unlit = unlit.IsChecked == true); Lock(); };
        _form.Children.Add(unlit);
        void Lock() => metalSlider.IsEnabled = roughSlider.IsEnabled = _material.Unlit != true; // these do nothing without light
        Lock();
        _building = false;
        _preview.Show(_material);

        void Heading(string text) => _form.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, _form.Children.Count == 0 ? 0 : 8, 0, 0) });
        void Field(string label, string tip, Control editor)
        {
            var name = new TextBlock { Text = label, Classes = { "muted" }, FontSize = 12, Width = 96, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(name, tip);
            if (ToolTip.GetTip(editor) is null) ToolTip.SetTip(editor, tip);
            DockPanel.SetDock(name, Dock.Left);
            _form.Children.Add(new DockPanel { Children = { name, editor } });
        }
    }

    private ComboBox PictureChoice()
    {
        var pictures = _project.Assets.Assets.Where(a => a.Type == AssetType.Texture).OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        var choice = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
        AutomationProperties.SetName(choice, "Picture");
        choice.Items.Add("(none)");
        foreach (var p in pictures) choice.Items.Add(p.RelativePath);
        int at = pictures.FindIndex(p => p.Id == _material.Texture.Id);
        if (at < 0 && !_material.Texture.IsEmpty) { choice.Items.Add($"(missing picture {_material.Texture.Id})"); at = choice.Items.Count - 2; }
        choice.SelectedIndex = _material.Texture.IsEmpty ? 0 : at + 1;
        choice.SelectionChanged += (_, _) =>
        {
            int i = choice.SelectedIndex;
            if (i == 0) Change("picture", m => m.Texture = AssetRef.None);
            else if (i > 0 && i <= pictures.Count) Change("picture", m => m.Texture = new AssetRef(pictures[i - 1].Id));
        };
        return choice;
    }

    private Control Percent(string name, float value, Func<float, Action<Material>> set)
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = value * 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, name);
        var shown = new TextBlock { Text = Text(), Width = 44, FontSize = 12, FontFamily = Tokens.Mono, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        string Text() => $"{Math.Round(slider.Value)} %";
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty) return;
            shown.Text = Text();
            Change(name, set((float)(Math.Round(slider.Value) / 100)));
        };
        DockPanel.SetDock(shown, Dock.Right);
        return new DockPanel { Children = { shown, slider } };
    }

    private TextBox Count(float value, string name, Func<float, Action<Material>> set, string key)
    {
        static string Show(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var box = new TextBox { Text = Show(value), Classes = { "field" } };
        AutomationProperties.SetName(box, name);
        InspectorPanel.Commit(box, text =>
        {
            if (float.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v))
            {
                value = Math.Clamp(v, -MaxTiling, MaxTiling);
                Change(key, set(value));
            }
            box.Text = Show(value);
        });
        return box;
    }

    // ---------------------------------------------------------------------------------------------- changes

    /// <summary>Changes a copy of the material. Changes of one field that follow each other quickly, such as dragging a slider, are one step.</summary>
    private void Change(string field, Action<Material> change)
    {
        if (_building) return;
        var next = _material.Copy();
        change(next);
        if (next.Same(_material)) return;
        if (_changing != field || !_sinceChange.IsRunning || _sinceChange.ElapsedMilliseconds > 700)
        {
            _undo.Add(_material);
            if (_undo.Count > MaxSteps) _undo.RemoveAt(0);
        }
        _redo.Clear();
        _changing = field;
        _sinceChange.Restart();
        _material = next;
        _preview.Show(next);
        _says.Text = "";
        UpdateState();
    }

    private void Undo() => Step(_undo, _redo, "Taken back.");
    private void Redo() => Step(_redo, _undo, "Made again.");
    private void Step(List<Material> from, List<Material> to, string says)
    {
        if (from.Count == 0) return;
        to.Add(_material);
        _material = from[^1];
        from.RemoveAt(from.Count - 1);
        _changing = null;
        BuildForm();
        _says.Text = says;
        UpdateState();
    }

    private void UpdateState()
    {
        Title = $"{AssetFiles.SplitName(Path.GetFileName(_material.RelativePath!)).Name}{(IsDirty ? " *" : "")}";
        _undoButton.IsEnabled = _undo.Count > 0;
        _redoButton.IsEnabled = _redo.Count > 0;
        _save.IsEnabled = IsDirty;
    }

    /// <summary>Writes the material. False when that didn't work; the window then says why.</summary>
    public bool Save()
    {
        if (!IsDirty) return true;
        try { SafeFile.WriteAllText(_project.FullPath(_material.RelativePath!), _material.Serialize(), _project.BackupPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _says.Text = $"It could not be saved: {ex.Message}";
            return false;
        }
        WasSaved = true;
        _saved = _material;
        _changing = null;
        _says.Text = "Saved.";
        UpdateState();
        return true;
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || !IsDirty) return;
        e.Cancel = true;
        var answer = await Dialogs.Ask(this, "Save your changes?", $"You changed the material '{AssetFiles.SplitName(Path.GetFileName(_material.RelativePath!)).Name}' and didn't save it.", "Save", "Don't Save", "Cancel");
        if (answer == "Save" ? !Save() : answer != "Don't Save") return;
        _closing = true;
        Close();
    }
}
