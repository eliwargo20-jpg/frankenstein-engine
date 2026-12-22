using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tessera.Editor.Effects;

/// <summary>The Connect view with its buttons: <see cref="EffectConnectCanvas"/> does the work.</summary>
public sealed class EffectConnectView : UserControl
{
    private const string Start = "Drag from a dot to connect pieces. Drag a piece to move it. Right-click for more.";
    private readonly TextBlock _hint = new() { Text = Start, Classes = { "muted" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock _nothing = new() { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
    private readonly StackPanel _buttons;

    public EffectConnectCanvas Canvas { get; }

    public EffectConnectView(EffectStore store)
    {
        Canvas = new EffectConnectCanvas(store);
        Canvas.Hint += text => { _hint.Text = text.Length == 0 ? Start : text; ToolTip.SetTip(_hint, _hint.Text); };
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => { menu.Items.Clear(); foreach (var i in Canvas.AddMenu()) menu.Items.Add(i); };
        var add = Button("Add Piece", "A control, a calculation, a module or another effect");
        add.Flyout = menu;
        var tidy = Button("Tidy Up", "Puts all pieces back in columns");
        tidy.Click += (_, _) => Canvas.TidyUp();
        var fit = Button("Show All", "Zooms so that you can see every piece");
        fit.Click += (_, _) => Canvas.Fit();
        _buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { add, tidy, fit } };
        DockPanel.SetDock(_buttons, Dock.Left);
        var bar = new Border { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 1), Padding = new Thickness(8, 4), Child = new DockPanel { Children = { _buttons, _hint } } };
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, new Panel { Children = { Canvas, _nothing } } } };
    }

    /// <param name="id">The effect to show, or null.</param>
    /// <param name="why">Said instead when there is none.</param>
    public void Show(string? id, string why)
    {
        Canvas.Show(id);
        Canvas.IsVisible = _hint.IsVisible = _buttons.IsEnabled = id is not null;
        (_nothing.IsVisible, _nothing.Text) = (id is null, why);
    }

    private static Button Button(string label, string tip)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(8, 3) };
        ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, label);
        return b;
    }
}
