using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings;

/// <summary>The layers of the costume, the front one on top.</summary>
public sealed class LayersPanel : UserControl
{
    private readonly DrawingEditor _e;
    private readonly StackPanel _list = new();
    private readonly NumberRow _opacity = new("Opacity", 0, 100, "How see-through the layer is", "0");
    private readonly ComboBox _blend = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "Normal", "Multiply (darker)", "Screen (lighter)", "Add (glow)" } };
    private readonly Button _delete, _up, _down, _merge;
    private bool _loading;
    private string _shown = "";

    /// <summary>Asks for a new name; returns null when it was cancelled.</summary>
    public Func<string, Task<string?>>? AskName { get; set; }

    public LayersPanel(DrawingEditor editor)
    {
        _e = editor;
        _delete = Ui.Tool(Icons.Delete, "Delete layer", editor.DeleteLayer);
        _up = Ui.Tool(Icons.Up, "Move layer to the front", () => Move(1));
        _down = Ui.Tool(Icons.Down, "Move layer to the back", () => Move(-1));
        _merge = Ui.Tool(Icons.Merge, "Merge with the layer below", editor.MergeDown);
        _opacity.Edited += (v, key) => { if (editor.LayerId is { } id) editor.EditLayer(id, "Layer opacity", l => l.Opacity = (float)v / 100, key); };
        _blend.SelectionChanged += (_, _) => { if (!_loading && _blend.SelectedIndex >= 0 && editor.LayerId is { } id) editor.EditLayer(id, "Layer blending", l => l.Blend = (LayerBlend)_blend.SelectedIndex); };
        Content = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 10),
            Children =
            {
                new WrapPanel { Margin = new Thickness(6, 0), Children = { Ui.Tool(Icons.Add, "Add layer", editor.AddLayer), Ui.Tool(Icons.Copy, "Duplicate layer", editor.DuplicateLayer), _up, _down, _merge, _delete } },
                _list, _opacity, Ui.Row("Blending", _blend, "How the colors of this layer mix with those below"),
            },
        };
        editor.StateChanged += Show;
        editor.Changed += Show;
        Show();
    }

    private void Move(int by) { if (_e.Costume is { } c && _e.Layer is { } l) _e.MoveLayer(l.Id, c.Layers.IndexOf(l) + by); }

    private void Show()
    {
        IsVisible = _e.Costume is not null;
        if (_e.Costume is not { } c || _e.Layer is not { } now) return;
        int at = c.Layers.IndexOf(now);
        _loading = true;
        _opacity.Set(Math.Round(now.Opacity * 100));
        _blend.SelectedIndex = (int)now.Blend;
        _loading = false;
        _delete.IsEnabled = c.Layers.Count > 1;
        _up.IsEnabled = at < c.Layers.Count - 1;
        _down.IsEnabled = _merge.IsEnabled = at > 0;
        // Built again only when something in it changed, not with every point of a brush stroke.
        var state = string.Join("|", c.Layers.Select(l => $"{l.Id}{l.Name}{l.Visible}{l.Locked}")) + now.Id;
        if (state == _shown) return;
        _shown = state;
        _list.Children.Clear();
        foreach (var l in Enumerable.Reverse(c.Layers)) _list.Children.Add(Row(l, l == now));
    }

    private Border Row(DrawLayer l, bool selected)
    {
        var eye = Ui.Tool(l.Visible ? Icons.Eye : Icons.EyeOff, l.Visible ? "Hide layer" : "Show layer", () => _e.EditLayer(l.Id, l.Visible ? "Hide layer" : "Show layer", x => x.Visible = !x.Visible));
        var locked = Ui.Tool(l.Locked ? Icons.Lock : Icons.Unlock, l.Locked ? "Unlock layer" : "Lock layer", () => _e.EditLayer(l.Id, l.Locked ? "Unlock layer" : "Lock layer", x => x.Locked = !x.Locked));
        eye.Opacity = l.Visible ? 1 : 0.6;
        locked.Opacity = l.Locked ? 1 : 0.35;
        DockPanel.SetDock(eye, Dock.Left);
        DockPanel.SetDock(locked, Dock.Right);
        var row = new Border
        {
            Background = selected ? Tokens.Selected : Brushes.Transparent, Margin = new Thickness(8, 1), CornerRadius = new CornerRadius(3),
            Child = new DockPanel { Children = { eye, locked, new TextBlock { Text = l.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } },
        };
        AutomationProperties.SetName(row, $"Layer: {l.Name}");
        ToolTip.SetTip(row, "Click to draw on this layer. Double-click to rename it.");
        row.PointerPressed += async (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount < 2) { _e.SelectLayer(l.Id); return; }
            if (AskName is not null && await AskName(l.Name) is { } name && name.Trim().Length > 0) _e.EditLayer(l.Id, "Rename layer", x => x.Name = name.Trim());
        };
        return row;
    }
}
