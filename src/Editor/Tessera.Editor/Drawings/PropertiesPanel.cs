using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;
using Tessera.Drawings;
using Tessera.Editor.Drawings.Tools;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings;

/// <summary>The options of the tool and of what is selected. Only what fits right now is shown.</summary>
public sealed class PropertiesPanel : UserControl
{
    private readonly DrawingEditor _e;
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly List<(Control Row, Func<bool> Show, Action Load)> _rows = [];
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(10, 2, 10, 4) };
    private readonly TextBlock _tip = new() { FontSize = 11, Foreground = Tokens.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 10, 6) };
    private bool _loading;

    private DrawOptions O => _e.Options;
    private bool Shapes => _e.Selection.Count > 0;
    private DrawTextItem? Text => _e.SelectedItems is [DrawTextItem t] ? t : null;
    private bool Is<T>() where T : DrawTool => _e.Tool is T;

    public PropertiesPanel(DrawingEditor editor)
    {
        _e = editor;
        _panel.Children.Add(_title);
        _panel.Children.Add(_tip);

        // ---- brushes
        Number("Size", 1, 400, () => O.BrushSize, v => O.BrushSize = (float)v, () => Is<BrushTool>(), "How wide the brush is ([ and ] change it)", "0.#", 100);
        Number("Size", 1, 64, () => O.PencilSize, v => O.PencilSize = (int)v, () => Is<PixelPencilTool>(), "How many pixels wide", "0", 16);
        Number("Size", 1, 400, () => O.EraserSize, v => O.EraserSize = (int)v, () => Is<PixelEraserTool>() || Is<ShapeEraserTool>(), "How wide the eraser is ([ and ] change it)", "0", 100);
        Number("Hardness", 0, 100, () => O.Hardness * 100, v => O.Hardness = (float)v / 100, () => (Is<BrushTool>() || Is<PixelEraserTool>()) && _e.Drawing?.Crisp != true, "100 has a sharp edge, 0 a very soft one", "0");
        Number("Strength", 1, 100, () => O.Opacity * 100, v => O.Opacity = (float)v / 100, () => Is<BrushTool>(), "How much of what is below stays visible", "0");
        Number("Steady", 0, 90, () => O.Steady * 100, v => O.Steady = (float)v / 100, () => Is<BrushTool>() || Is<FreehandTool>(), "Smooths a shaky line", "0");
        Number("How alike", 0, 255, () => O.Tolerance, v => O.Tolerance = (int)v, () => _e.Kind == CostumeKind.Bitmap && (Is<FillTool>() || Is<WandTool>()), "0 takes only exactly the same color; more takes similar ones too", "0", 128);
        Check("Everywhere", "Also takes the same color where it doesn't touch", () => O.FillEverywhere, v => O.FillEverywhere = v, () => _e.Kind == CostumeKind.Bitmap && (Is<FillTool>() || Is<WandTool>()));
        Choice("Shape", ["Rectangle", "Ellipse", "By hand"], () => (int)O.Area, v => O.Area = (AreaShape)v, () => _e.Tool.GetType() == typeof(AreaTool));

        // ---- new shapes
        Number("Corners", 0, 1024, () => O.Corner, v => O.Corner = (float)v, () => Is<RectangleTool>(), "How round the corners are", "0", 64);
        Number("Sides", 3, 24, () => O.Sides, v => O.Sides = (int)v, () => Is<PolygonTool>(), null, "0", 12);
        Number("Points", 3, 32, () => O.Points, v => O.Points = (int)v, () => Is<StarTool>(), null, "0", 16);
        Number("Depth", 5, 95, () => O.StarDepth * 100, v => O.StarDepth = (float)v / 100, () => Is<StarTool>(), "How far the star stays out between its points", "0");

        // ---- outline
        bool Outline() => !Is<TextTool>() && (Shapes ? Text is null : _e.Tool is NewShapeTool or FreehandTool or PenTool);
        var width = new NumberRow("Line", 0, 200, "How wide the outline is; 0 is none", "0.#", 40);
        width.Edited += (v, key) => _e.SetStroke(_e.Stroke with { Width = (float)v }, key);
        Add(width, Outline, () => width.Set(_e.Stroke.Width));
        Choice("Pattern", ["Unbroken", "Dashes", "Dots"], () => (int)_e.Stroke.Dash, v => _e.SetStroke(_e.Stroke with { Dash = (LineDash)v }), Outline);
        Choice("Ends", ["Flat", "Round", "Square"], () => _e.Stroke.Cap switch { LineCap.Flat => 0, LineCap.Round => 1, _ => 2 }, v => _e.SetStroke(_e.Stroke with { Cap = v switch { 0 => LineCap.Flat, 1 => LineCap.Round, _ => LineCap.Square } }), Outline);
        Choice("Corners", ["Sharp", "Round", "Cut off"], () => _e.Stroke.Join switch { LineJoin.Sharp => 0, LineJoin.Round => 1, _ => 2 }, v => _e.SetStroke(_e.Stroke with { Join = v switch { 0 => LineJoin.Sharp, 1 => LineJoin.Round, _ => LineJoin.Cut } }), Outline);

        // ---- text
        bool Words() => Text is not null || Is<TextTool>();
        var words = new TextBox { Classes = { "field" }, AcceptsReturn = true, MinHeight = 48, TextWrapping = TextWrapping.Wrap };
        words.TextChanged += (_, _) => { if (!_loading && Text is { } t && words.Text is { Length: > 0 } now && now != t.Text) EditText("Change text", i => i.Text = now.Replace("\r\n", "\n").Replace('\r', '\n'), "words" + t.Id); };
        Add(Ui.Row("Text", words), () => Text is not null, () => { if (!words.IsFocused) words.Text = Text!.Text; });
        var fonts = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, MaxDropDownHeight = 320, ItemsSource = SKFontManager.Default.FontFamilies.Order(StringComparer.OrdinalIgnoreCase).ToList() };
        fonts.SelectionChanged += (_, _) => { if (!_loading && fonts.SelectedItem is string f) { O.Font = f; EditText("Font", t => t.Font = f); } };
        Add(Ui.Row("Font", fonts), Words, () => fonts.SelectedItem = Text?.Font ?? O.Font);
        var size = new NumberRow("Letter size", 1, 1000, null, "0.#", 200);
        size.Edited += (v, key) => { O.FontSize = (float)v; EditText("Letter size", t => t.FontSize = (float)v, key); };
        Add(size, Words, () => size.Set(Text?.FontSize ?? O.FontSize));
        Check("Bold", null, () => Text?.Bold ?? O.Bold, v => { O.Bold = v; EditText("Bold", t => t.Bold = v); }, Words);
        Check("Slanted", null, () => Text?.Italic ?? O.Italic, v => { O.Italic = v; EditText("Slanted", t => t.Italic = v); }, Words);

        // ---- selected shapes
        var opacity = new NumberRow("Opacity", 0, 100, "How see-through the selected shapes are", "0");
        opacity.Edited += (v, key) => _e.EditSelection("Opacity", i => i.Opacity = (float)v / 100, key);
        Add(opacity, () => Shapes, () => opacity.Set(Math.Round((_e.SelectedItems.FirstOrDefault()?.Opacity ?? 1) * 100)));

        var points = _e.Get<PointsTool>();
        Buttons(() => Is<PointsTool>() && points.Item is not null,
            ("Round", "Make the selected points round", () => points.SetSmooth(true), () => points.Points.Count > 0),
            ("Sharp", "Make the selected points sharp", () => points.SetSmooth(false), () => points.Points.Count > 0),
            ("Remove", "Remove the selected points (Delete)", points.DeletePoints, () => points.Points.Count > 0),
            ("Cut", "Cut the line at the selected point", points.Split, () => points.Points.Count == 1),
            ("Close or Open", "Join the ends of the line, or open it", () => points.SetClosed(!points.IsClosed), () => true));

        Buttons(() => Shapes && !Is<PointsTool>(),
            ("To Front", "In front of everything on this layer (Ctrl+Shift+])", () => _e.Order(true, true), () => true),
            ("Forward", "One place forward (Ctrl+])", () => _e.Order(true, false), () => true),
            ("Backward", "One place back (Ctrl+[)", () => _e.Order(false, false), () => true),
            ("To Back", "Behind everything on this layer (Ctrl+Shift+[)", () => _e.Order(false, true), () => true));
        Buttons(() => Shapes && !Is<PointsTool>(),
            ("Group", "Move and change these shapes together (Ctrl+G)", _e.Group, () => _e.Selection.Count > 1),
            ("Ungroup", "Take the group apart (Ctrl+Shift+G)", _e.Ungroup, () => _e.SelectedItems.Any(i => i is DrawGroupItem)),
            ("Turn into shape", "Makes the letters a shape with points. The words can't be changed after that.", TextToShape, () => Text is not null));
        Buttons(() => _e.CanCombine && !Is<PointsTool>(),
            ("Join", "One shape out of all of them", () => _e.Combine(CombineMode.Union), () => true),
            ("Cut out", "Cut the front shapes out of the one at the back", () => _e.Combine(CombineMode.Subtract), () => true),
            ("Overlap", "Keep only what they share", () => _e.Combine(CombineMode.Intersect), () => true),
            ("Not overlap", "Keep everything but what they share", () => _e.Combine(CombineMode.Exclude), () => true),
            ("Pieces", "Cut them into separate pieces along their edges", () => _e.Combine(CombineMode.Divide), () => true));
        Buttons(() => Shapes && !Is<PointsTool>(),
            ("Left", "Line up on the left; one shape alone goes to the edge of the canvas", () => _e.Align(-1, null), () => true),
            ("Center", "Line up in the middle, side to side", () => _e.Align(0, null), () => true),
            ("Right", "Line up on the right", () => _e.Align(1, null), () => true),
            ("Top", "Line up at the top", () => _e.Align(null, -1), () => true),
            ("Middle", "Line up in the middle, top to bottom", () => _e.Align(null, 0), () => true),
            ("Bottom", "Line up at the bottom", () => _e.Align(null, 1), () => true));
        Buttons(() => _e.Drawing is not null && (_e.HasSelection || _e.Kind == CostumeKind.Bitmap && Is<AreaTool>()),
            ("Flip ↔", "Turn around left and right", () => _e.Flip(true), () => true),
            ("Flip ↕", "Turn upside down", () => _e.Flip(false), () => true),
            ("Turn 90°", "A quarter turn to the right", _e.TurnRight, () => true),
            ("Duplicate", "Make a copy (Ctrl+D)", _e.Duplicate, () => _e.HasSelection),
            ("Delete", "Delete (Del)", _e.Delete, () => _e.HasSelection));

        Content = _panel;
        editor.StateChanged += Show;
        editor.Changed += Show;
        Show();
    }

    private void EditText(string text, Action<DrawTextItem> edit, string? key = null)
    {
        if (Text is null) { if (Is<TextTool>()) _e.Set(_ => { }); return; }
        _e.EditSelection(text, i => { if (i is DrawTextItem t) { edit(t); DrawingRenderer.Measure(t); } }, key);
    }

    private void TextToShape()
    {
        if (Text is not { } t) return;
        using var path = DrawingRenderer.TextPath(t);
        if (DrawingRenderer.FromPath(path) is not { Count: > 0 } contours) return;
        var shape = new DrawPathItem(contours) { Id = t.Id, Opacity = t.Opacity, Fill = DrawPaint.Solid(t.Color), Stroke = DrawStroke.None };
        _e.Edit("Turn text into shape", c => DrawingEditor.Replace(c, [shape]));
        _e.Select([shape.Id]);
    }

    // ------------------------------------------------------------------------------------------------ rows

    private void Add(Control row, Func<bool> show, Action load) { _rows.Add((row, show, load)); _panel.Children.Add(row); }

    private void Number(string label, double min, double max, Func<double> get, Action<double> set, Func<bool> show, string? tip, string format, double? sliderMax = null)
    {
        var row = new NumberRow(label, min, max, tip, format, sliderMax);
        row.Edited += (v, _) => _e.Set(_ => set(v));
        Add(row, show, () => row.Set(get()));
    }

    private void Check(string label, string? tip, Func<bool> get, Action<bool> set, Func<bool> show)
    {
        var box = new CheckBox { Content = label, FontSize = 12, Margin = new Thickness(10, 0), MinHeight = 26 };
        if (tip is not null) ToolTip.SetTip(box, tip);
        box.IsCheckedChanged += (_, _) => { if (!_loading) { set(box.IsChecked == true); _e.Set(_ => { }); } };
        Add(box, show, () => box.IsChecked = get());
    }

    private void Choice(string label, string[] names, Func<int> get, Action<int> set, Func<bool> show)
    {
        var box = new ComboBox { ItemsSource = names, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectionChanged += (_, _) => { if (!_loading && box.SelectedIndex >= 0) { set(box.SelectedIndex); _e.Set(_ => { }); } };
        Add(Ui.Row(label, box), show, () => box.SelectedIndex = get());
    }

    private void Buttons(Func<bool> show, params (string Label, string Tip, Action Act, Func<bool> Can)[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(8, 4, 8, 0) };
        var all = buttons.Select(b => (Button: Ui.Text(b.Label, b.Tip, b.Act), b.Can)).ToList();
        foreach (var (b, _) in all) { b.Margin = new Thickness(2); row.Children.Add(b); }
        Add(row, show, () => { foreach (var (b, can) in all) b.IsEnabled = can(); });
    }

    private void Show()
    {
        _loading = true;
        bool open = _e.Drawing is not null;
        _title.Text = !open ? "" : _e.Selection.Count > 1 ? $"{_e.Selection.Count} shapes selected" : Shapes ? _e.SelectedItems.FirstOrDefault() switch { DrawGroupItem => "Group", DrawTextItem => "Text", _ => "Shape" } : _e.Tool.Name;
        _tip.Text = _e.Tool.Tip;
        _tip.IsVisible = open && !Shapes;
        foreach (var (row, show, load) in _rows)
        {
            row.IsVisible = open && show();
            if (row.IsVisible) load();
        }
        _loading = false;
    }
}
