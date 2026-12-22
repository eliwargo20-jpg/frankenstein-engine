using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings;

/// <summary>Fill and outline: colors, gradients, a palette and the colors used last.</summary>
public sealed class ColorPanel : UserControl
{
    private enum Target { Fill, Second, Outline }

    // Colors to draw with. They belong to the pictures people make, not to the look of the editor.
    private static readonly string[] Palette =
    [
        "#000000", "#444444", "#888888", "#CCCCCC", "#FFFFFF", "#7A4A2A", "#B97A45", "#F2C79B",
        "#8B1A1A", "#E03131", "#FF7043", "#FFA726", "#FFD93D", "#FFF3A3", "#7CB342", "#2E7D32",
        "#00897B", "#4DD0E1", "#4C97FF", "#1E4FBF", "#1B2A5C", "#7E57C2", "#C2185B", "#F48FB1",
    ];
    private const int MostRecent = 16;
    private readonly DrawingEditor _editor;
    private readonly List<Rgba> _recent = [];
    private readonly Dictionary<Target, (Button Button, Border Color)> _swatches = new();
    private readonly WrapPanel _recentRow = new() { Margin = new Thickness(8, 0) };
    private readonly TextBox _hex = new() { Classes = { "field" }, Width = 92, FontFamily = Tokens.Mono };
    private readonly NumberRow _alpha = new("Opacity", 0, 100, "How see-through the color is", "0");
    private readonly NumberRow _angle = new("Direction", -180, 180, "Which way the gradient goes: 0 is left to right, 90 is top to bottom", "0");
    private readonly ComboBox _kind = new() { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, ItemsSource = new[] { "None", "One color", "Gradient", "Round gradient" } };
    private readonly Button _noOutline;
    private Target _target;
    private bool _loading;
    private int _picks;

    public ColorPanel(DrawingEditor editor)
    {
        _editor = editor;
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(10, 4) };
        foreach (var (t, name, tip) in new[] { (Target.Fill, "Fill", "The inside of shapes, and the color of brushes"), (Target.Second, "Fill 2", "Where the gradient ends"), (Target.Outline, "Outline", "The line around shapes") })
        {
            var color = new Border { Width = 34, Height = 24, BorderBrush = Tokens.Border, BorderThickness = new Thickness(1) };
            var b = new Button { Classes = { "tool" }, Padding = new Thickness(4), BorderThickness = new Thickness(1), Focusable = false, Content = new StackPanel { Spacing = 3, Children = { color, new TextBlock { Text = name, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center } } } };
            AutomationProperties.SetName(b, name + " color");
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => { _target = t; Show(); };
            _swatches[t] = (b, color);
            swatches.Children.Add(b);
        }
        swatches.Children.Add(Ui.Tool(Icons.Swap, "Swap fill and outline (X)", editor.SwapColors));

        var more = Ui.Text("More…", "Choose any color from a wheel, or by red, green, blue or hue, saturation, value", () => { });
        more.Click += (_, _) => Wheel(more);
        _noOutline = Ui.Text("None", "No outline", () => editor.SetStroke(editor.Stroke with { Width = 0 }));
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Typed(); e.Handled = true; } };
        _hex.LostFocus += (_, _) => Typed();
        AutomationProperties.SetName(_hex, "Color code");
        ToolTip.SetTip(_hex, "The color as a code, such as #FF8800");
        _alpha.Edited += (v, key) => Apply(Current with { A = (byte)Math.Round(v * 2.55) }, key);
        _angle.Edited += (v, key) => editor.SetFill(editor.Fill with { Angle = (float)v }, key);
        _kind.SelectionChanged += (_, _) =>
        {
            if (_loading || _kind.SelectedIndex < 0) return;
            var f = editor.Fill;
            var kind = (PaintKind)_kind.SelectedIndex;
            var a = f.A.A == 0 ? Rgba.Black : f.A;
            editor.SetFill(f with { Kind = kind, A = a, B = kind is PaintKind.Linear or PaintKind.Radial && (f.B == a || f.B.A == 0) ? Rgba.White : f.B });
        };

        var palette = new WrapPanel { Margin = new Thickness(8, 2) };
        foreach (var hex in Palette) if (Rgba.TryParse(hex, out var c)) palette.Children.Add(Swatch(c));
        editor.ColorPicked += c => { Remember(c); };
        Content = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 6),
            Children =
            {
                swatches,
                Ui.Row("Fill with", _kind),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(10, 4), Children = { _hex, more, _noOutline } },
                _alpha, _angle, palette, _recentRow,
            },
        };
        editor.StateChanged += Show;
        editor.Changed += Show;
        Show();
    }

    private Button Swatch(Rgba c)
    {
        var b = new Button { Width = 20, Height = 20, Margin = new Thickness(2), Padding = new Thickness(0), CornerRadius = new CornerRadius(2), Focusable = false, BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), Background = Brush(c) };
        AutomationProperties.SetName(b, $"Color {c}");
        ToolTip.SetTip(b, c.ToString());
        b.Click += (_, _) => Apply(c);
        return b;
    }

    private static IBrush Brush(Rgba c) => new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));

    private Rgba Current => _target switch { Target.Fill => _editor.Fill.A, Target.Second => _editor.Fill.B, _ => _editor.Stroke.Color };

    private void Apply(Rgba c, string? key = null)
    {
        var f = _editor.Fill;
        if (_target == Target.Outline) _editor.SetStroke(_editor.Stroke with { Color = c, Width = _editor.Stroke.Width > 0 ? _editor.Stroke.Width : 4 }, key);
        else if (_target == Target.Second) _editor.SetFill(f with { B = c }, key);
        else _editor.SetFill(f.Kind is PaintKind.Linear or PaintKind.Radial ? f with { A = c } : DrawPaint.Solid(c), key);
        if (key is null) Remember(c);
    }

    private void Remember(Rgba c)
    {
        if (c.A == 0) return;
        _recent.Remove(c);
        _recent.Insert(0, c);
        if (_recent.Count > MostRecent) _recent.RemoveAt(MostRecent);
        _recentRow.Children.Clear();
        _recentRow.Children.Add(new TextBlock { Text = "Used last", FontSize = 11, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 0) });
        foreach (var r in _recent) _recentRow.Children.Add(Swatch(r));
    }

    private void Typed()
    {
        if (_loading) return;
        var text = (_hex.Text ?? "").Trim();
        if (!text.StartsWith('#')) text = "#" + text;
        if (Rgba.TryParse(text, out var c) && c != Current) Apply(c);
        Show();
    }

    private void Wheel(Control at)
    {
        var c = Current;
        var view = new ColorView { Color = Color.FromArgb(c.A, c.R, c.G, c.B), ColorSpectrumShape = ColorSpectrumShape.Ring, IsColorPaletteVisible = false, Width = 320 };
        var key = $"wheel{++_picks}";
        view.ColorChanged += (_, e) => Apply(new(e.NewColor.R, e.NewColor.G, e.NewColor.B, e.NewColor.A), key);
        var flyout = new Flyout { Content = view, Placement = PlacementMode.LeftEdgeAlignedTop };
        flyout.Closed += (_, _) => Remember(Current);
        flyout.ShowAt(at);
    }

    private void Show()
    {
        _loading = true;
        var (fill, stroke) = (_editor.Fill, _editor.Stroke);
        bool gradient = fill.Kind is PaintKind.Linear or PaintKind.Radial;
        if (_target == Target.Second && !gradient) _target = Target.Fill;
        _swatches[Target.Second].Button.IsVisible = gradient;
        _swatches[Target.Fill].Color.Background = fill.Kind == PaintKind.None ? null : Brush(fill.A);
        _swatches[Target.Second].Color.Background = Brush(fill.B);
        _swatches[Target.Outline].Color.Background = stroke.Visible ? Brush(stroke.Color) : null;
        foreach (var (t, s) in _swatches) s.Button.BorderBrush = t == _target ? Tokens.Accent : Brushes.Transparent;
        _kind.SelectedIndex = (int)fill.Kind;
        _noOutline.IsVisible = _target == Target.Outline;
        if (!_hex.IsFocused) _hex.Text = Current.ToString();
        _alpha.Set(Math.Round(Current.A / 2.55));
        _angle.Set(fill.Angle);
        _angle.IsVisible = fill.Kind == PaintKind.Linear;
        _loading = false;
    }
}
