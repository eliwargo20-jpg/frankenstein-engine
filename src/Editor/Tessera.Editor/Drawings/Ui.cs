using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings;

/// <summary>Small controls the drawing panels share.</summary>
internal static class Ui
{
    public static void Name(Control c, string name) { AutomationProperties.SetName(c, name); ToolTip.SetTip(c, name); }

    /// <summary>A button with an icon. It never takes the keyboard from the canvas.</summary>
    public static Button Tool(string icon, string name, Action? click)
    {
        var b = new Button { Classes = { "tool" }, Content = Icons.Make(icon), Focusable = false };
        Name(b, name);
        if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    public static Button Text(string label, string tip, Action click)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(8, 4), Focusable = false };
        ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    public static TextBlock Label(string text, string? tip = null)
    {
        var l = new TextBlock { Text = text, FontSize = 12, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center, Width = 78, TextWrapping = TextWrapping.Wrap };
        if (tip is not null) ToolTip.SetTip(l, tip);
        return l;
    }

    public static DockPanel Row(string label, Control value, string? tip = null)
    {
        var l = Label(label, tip);
        DockPanel.SetDock(l, Dock.Left);
        AutomationProperties.SetName(value, label);
        return new DockPanel { Margin = new Thickness(10, 2), Children = { l, value } };
    }
}

/// <summary>A number with a slider and a field for the exact value.</summary>
internal sealed class NumberRow : DockPanel
{
    private readonly Slider _slider;
    private readonly TextBox _box = new() { Classes = { "field" }, Width = 52, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly double _min, _max;
    private readonly string _format;
    private bool _loading;
    private double _value;
    private int _drag;

    /// <summary>The value and a key that stays the same during one drag of the slider.</summary>
    public event Action<double, string>? Edited;

    public NumberRow(string label, double min, double max, string? tip = null, string format = "0.##", double? sliderMax = null)
    {
        (_min, _max, _format) = (min, max, format);
        Margin = new Thickness(10, 0);
        // With a value from the start: Avalonia would otherwise correct 0 to the minimum later, which looks like a change by the user.
        _slider = new Slider { Minimum = min, Maximum = sliderMax ?? max, Value = min, VerticalAlignment = VerticalAlignment.Center, MinWidth = 40 };
        AutomationProperties.SetName(_slider, label + " slider");
        AutomationProperties.SetName(_box, label);
        var l = Ui.Label(label, tip);
        SetDock(l, Dock.Left);
        SetDock(_box, Dock.Right);
        Children.Add(l);
        Children.Add(_box);
        Children.Add(_slider);
        _slider.AddHandler(PointerPressedEvent, (_, _) => _drag++, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _slider.ValueChanged += (_, e) => { if (!_loading) Send(e.NewValue, $"{label}{_drag}"); };
        _box.LostFocus += (_, _) => Commit();
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); _box.SelectAll(); e.Handled = true; } };
    }

    private void Commit()
    {
        if (double.TryParse((_box.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v))
        {
            v = Math.Clamp(v, _min, _max);
            if (v.ToString(_format, CultureInfo.InvariantCulture) != _value.ToString(_format, CultureInfo.InvariantCulture)) Send(v, $"typed{++_drag}");
        }
        Set(_value);
    }

    private void Send(double v, string key)
    {
        v = double.Parse(v.ToString(_format, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        _value = v;
        Edited?.Invoke(v, key);
        if (!_box.IsFocused) Set(v);
    }

    public void Set(double v)
    {
        _loading = true;
        _value = v;
        _slider.Value = Math.Clamp(v, _slider.Minimum, _slider.Maximum);
        _box.Text = v.ToString(_format, CultureInfo.InvariantCulture);
        _loading = false;
    }
}
