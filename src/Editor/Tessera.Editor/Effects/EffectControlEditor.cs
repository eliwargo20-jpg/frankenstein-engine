using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Tessera.Editor.Inspector;
using Tessera.Particles;

namespace Tessera.Editor.Effects;

/// <summary>Edits the value of a control: a slider with a number, a color or a checkbox. Used wherever a control is shown.</summary>
internal static class EffectControlEditor
{
    /// <param name="control">The control, for its range and name.</param>
    /// <param name="get">The value now.</param>
    /// <param name="set">Called with every new value, also while the slider is dragged.</param>
    /// <param name="refresh">Gets an action that shows a value that was changed elsewhere.</param>
    public static Control Make(EffectControl control, Func<EffectValue> get, Action<EffectValue> set, List<Action>? refresh = null)
    {
        Control editor;
        switch (control.Type)
        {
            case EffectValueType.Switch:
            {
                var box = new CheckBox { IsChecked = get().On, MinWidth = 0 };
                bool showing = false;
                box.IsCheckedChanged += (_, _) => { if (!showing) set(EffectValue.Of(box.IsChecked == true)); };
                refresh?.Add(() => { showing = true; box.IsChecked = get().On; showing = false; });
                editor = box;
                break;
            }
            case EffectValueType.Color:
                editor = InspectorPanel.ColorEditor(get().Color, false, c => set(EffectValue.Of(c)));
                break;
            default:
                editor = Number(control, get, set, refresh);
                break;
        }
        AutomationProperties.SetName(editor, control.Name);
        return editor;
    }

    private static Control Number(EffectControl control, Func<EffectValue> get, Action<EffectValue> set, List<Action>? refresh)
    {
        double low = Math.Min(control.Min, control.Max), high = Math.Max(control.Min, control.Max), range = high - low;
        bool showing = false;
        var slider = new Slider
        {
            Minimum = low, Maximum = high, Value = get().Number, SmallChange = range / 100, LargeChange = range / 10,
            Margin = new Thickness(0, -10, 0, -14), VerticalAlignment = VerticalAlignment.Center, // the theme leaves much empty space around it
        };
        AutomationProperties.SetName(slider, control.Name);
        var box = new TextBox { Text = InspectorPanel.FormatNumber(get().Number), Classes = { "field" }, Width = 58, Margin = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetName(box, $"{control.Name}, number");
        void Show()
        {
            showing = true;
            slider.Value = get().Number;
            showing = false;
            if (!box.IsFocused) box.Text = InspectorPanel.FormatNumber(get().Number);
        }
        slider.ValueChanged += (_, _) =>
        {
            if (showing) return;
            int digits = Math.Clamp(3 - (int)Math.Floor(Math.Log10(Math.Max(range, 1e-3))), 0, 5);
            set(EffectValue.Of((float)Math.Round(slider.Value, digits)));
            Show();
        };
        InspectorPanel.Commit(box, text =>
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f)) set(EffectValue.Of((float)Math.Clamp(f, low, high)));
            box.Text = InspectorPanel.FormatNumber(get().Number);
            Show();
        });
        refresh?.Add(Show);
        DockPanel.SetDock(box, Dock.Right);
        return new DockPanel { Children = { box, slider } };
    }
}
