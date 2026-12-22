using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.Drawings.Tools;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings;

/// <summary>The tools that work on the open costume, in two columns.</summary>
public sealed class ToolPanel : UserControl
{
    private readonly DrawingEditor _editor;
    private readonly WrapPanel _buttons = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6) };
    private readonly Dictionary<DrawTool, ToggleButton> _all = new();

    public ToolPanel(DrawingEditor editor)
    {
        _editor = editor;
        foreach (var t in editor.Tools)
        {
            var b = new ToggleButton { Width = 36, Height = 34, Margin = new Thickness(2), Padding = new Thickness(0), Focusable = false, Content = Icons.Make(t.Icon, 18), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(b, t.Name);
            ToolTip.SetTip(b, new StackPanel
            {
                MaxWidth = 260, Spacing = 4,
                Children = { new TextBlock { Text = $"{t.Name}  ({t.Key})", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = t.Tip, TextWrapping = TextWrapping.Wrap } },
            });
            ToolTip.SetPlacement(b, PlacementMode.Right);
            b.Click += (_, _) => { editor.Tool = t; Show(); };
            _all[t] = b;
            _buttons.Children.Add(b);
        }
        Content = new ScrollViewer { Content = _buttons, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        editor.StateChanged += Show;
        editor.Changed += Show;
        Show();
    }

    private void Show()
    {
        IsEnabled = _editor.Drawing is not null;
        foreach (var (t, b) in _all)
        {
            b.IsVisible = t.Fits(_editor.Kind);
            b.IsChecked = t == _editor.Tool;
        }
    }
}
