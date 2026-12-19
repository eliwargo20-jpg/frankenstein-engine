using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.Inspector;
using Tessera.Editor.MainWindow;
using Tessera.Particles;
using TsColor = Tessera.Core.Color;

namespace Tessera.Editor.Effects;

/// <summary>The simple settings of an <see cref="EffectMaker"/>: sliders, colors and switches. Nothing is added to the project by changing them.</summary>
public sealed class EffectMakerView : UserControl
{
    private readonly StackPanel _settings = new() { Spacing = 8 };
    private readonly TextBox _name = new() { Classes = { "field" }, MaxLength = 60 };
    private readonly TextBlock _help = new() { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, string> _names = new(); // by kind, so a typed name is still there after looking at something else
    private EffectMaker? _maker;

    /// <summary>A setting was changed.</summary>
    public event Action? Changed;

    /// <summary>The name the new effect gets.</summary>
    public string EffectName => _maker is null ? "" : _names.GetValueOrDefault(_maker.Name, _maker.Name);

    public EffectMakerView()
    {
        AutomationProperties.SetName(_name, "Name of the new effect");
        InspectorPanel.Commit(_name, t =>
        {
            if (_maker is null) return;
            if (t.Trim() is { Length: > 0 } name) _names[_maker.Name] = name; else _names.Remove(_maker.Name);
            _name.Text = EffectName;
        });
        var surprise = Button("Surprise Me", "Try random settings that go together");
        surprise.Click += (_, _) => { _maker?.Surprise(Random.Shared); Rebuild(); Changed?.Invoke(); };
        var reset = Button("Start Over", "Put all settings back to the start");
        reset.Click += (_, _) => { _maker?.Reset(); Rebuild(); Changed?.Invoke(); };
        Content = new StackPanel
        {
            Margin = new Thickness(12, 4, 12, 16), Spacing = 10,
            Children =
            {
                _help, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { surprise, reset } },
                Labeled("Name", "", _name), _settings,
                new TextBlock { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap, Text = "Press \"Add to Project\" when you like it. After that you can change every layer in detail, but these sliders no longer belong to it." },
            },
        };
    }

    private static Button Button(string text, string tip)
    {
        var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, text);
        return b;
    }

    public void Show(EffectMaker? maker)
    {
        if (_maker == maker) return;
        _maker = maker;
        Rebuild();
    }

    private void Rebuild()
    {
        _settings.Children.Clear();
        if (_maker is not { } maker) return;
        (_help.Text, _name.Text) = (maker.Help, EffectName);
        foreach (var s in EffectSetting.Of(maker.GetType())) _settings.Children.Add(Editor(maker, s));
    }

    private Control Editor(EffectMaker maker, EffectSetting s)
    {
        void Set(object value)
        {
            if (Equals(s.Get(maker), value)) return;
            s.Set(maker, value);
            Changed?.Invoke();
        }
        switch (s.Get(maker))
        {
            case bool on:
            {
                var box = Named(new CheckBox { IsChecked = on, Content = s.Info.Label, FontSize = 12 }, s);
                box.IsCheckedChanged += (_, _) => Set(box.IsChecked == true);
                return box;
            }
            case TsColor color:
                return Labeled(s.Info.Label, s.Info.Help, InspectorPanel.ColorEditor(color, false, c => Set(c)));
            case Enum now:
            {
                var names = Enum.GetNames(s.Type);
                var combo = Named(new ComboBox { ItemsSource = names.Select(EffectModulesView.Words).ToList(), SelectedIndex = Array.IndexOf(names, now.ToString()), HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 }, s);
                combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) Set(Enum.Parse(s.Type, names[combo.SelectedIndex])); };
                return Labeled(s.Info.Label, s.Info.Help, combo);
            }
            case var number:
            {
                bool whole = number is int;
                double range = s.Info.Max - s.Info.Min;
                var slider = Named(new Slider
                {
                    Minimum = s.Info.Min, Maximum = s.Info.Max, Value = Convert.ToDouble(number, CultureInfo.InvariantCulture),
                    SmallChange = whole ? 1 : range / 100, LargeChange = whole ? Math.Max(1, Math.Round(range / 10)) : range / 10,
                    TickFrequency = 1, IsSnapToTickEnabled = whole, Margin = new Thickness(0, -10, 0, -14), // the theme leaves much empty space around it
                }, s);
                string Text() => slider.Value.ToString(whole || range > 100 ? "0" : "0.00", CultureInfo.InvariantCulture);
                var value = new TextBlock { Text = Text(), FontFamily = Tokens.Mono, FontSize = 11, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center };
                slider.ValueChanged += (_, _) =>
                {
                    value.Text = Text();
                    Set(whole ? (int)Math.Round(slider.Value) : (object)(float)slider.Value);
                };
                return Labeled(s.Info.Label, s.Info.Help, slider, value);
            }
        }
    }

    private static T Named<T>(T control, EffectSetting s) where T : Control
    {
        AutomationProperties.SetName(control, s.Info.Label);
        ToolTip.SetTip(control, s.Info.Help);
        return control;
    }

    private static Control Labeled(string label, string help, Control editor, Control? right = null)
    {
        var head = new DockPanel { Background = Brushes.Transparent };
        if (help.Length > 0) ToolTip.SetTip(head, help);
        if (right is not null) { DockPanel.SetDock(right, Dock.Right); head.Children.Add(right); }
        head.Children.Add(new TextBlock { Text = label, FontSize = 12 });
        return new StackPanel { Spacing = 2, Children = { head, editor } };
    }
}
