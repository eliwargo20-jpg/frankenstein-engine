using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.Inspector;
using Tessera.Particles;

namespace Tessera.Editor.Effects;

/// <summary>A control that uses keys such as Delete itself, so the window's shortcuts must leave them alone.</summary>
public interface IOwnsKeys;

/// <summary>
/// Edits one curve, or the two curves of a random range. Drag keys, double-click to add one, Delete to remove it; the handles of
/// a smooth key set how steep it is. The wheel zooms and the right mouse button pans.
/// </summary>
public sealed class CurveEditor : UserControl
{
    private readonly CurveCanvas _canvas;
    private readonly TextBox _time = Field("Time of the point, from 0 to 1"), _value = Field("Value of the point");
    private readonly ComboBox _shape = new() { ItemsSource = new[] { "Smooth", "Straight", "Step" }, FontSize = 12, MinWidth = 96 };
    private readonly Button _auto = new() { Content = "Reset handles", FontSize = 12 }, _delete = new() { Content = "Delete point", FontSize = 12 };
    private bool _showing;

    /// <summary>The curves changed: the first one, and the second one of a random range.</summary>
    public event Action<ParticleCurve, ParticleCurve?>? Changed;

    public CurveEditor(ParticleCurve curve, ParticleCurve? second, float min, float max)
    {
        _canvas = new CurveCanvas(curve, second, min, max) { Height = 230 };
        _canvas.Changed += () => { ShowKey(); Changed?.Invoke(_canvas.Curves[0], _canvas.Curves.Length > 1 ? _canvas.Curves[1] : null); };
        _canvas.SelectionChanged += ShowKey;
        ToolTip.SetTip(_shape, "How the curve goes on after this point");
        ToolTip.SetTip(_auto, "Let the engine choose how steep the curve is here");
        AutomationProperties.SetName(_shape, "Shape after the point");
        InspectorPanel.Commit(_time, t => { if (Parse(t, out var f)) _canvas.SetKey(k => k with { Time = f }); ShowKey(); });
        InspectorPanel.Commit(_value, t => { if (Parse(t, out var f)) _canvas.SetKey(k => k with { Value = f }); ShowKey(); });
        _shape.SelectionChanged += (_, _) => { if (!_showing && _shape.SelectedIndex >= 0) _canvas.SetKey(k => k with { Shape = (CurveShape)_shape.SelectedIndex }); };
        _auto.Click += (_, _) => _canvas.SetKey(k => k with { In = null, Out = null });
        _delete.Click += (_, _) => _canvas.DeleteKey();

        var fit = new Button { Content = "Fit", FontSize = 12 };
        ToolTip.SetTip(fit, "Show the whole curve");
        fit.Click += (_, _) => _canvas.Fit();
        var presets = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Preset(string name, Func<float, float, ParticleCurve> make)
        {
            var b = new Button { Content = name, FontSize = 11, Padding = new Thickness(7, 3), Margin = new Thickness(0, 0, 4, 4) };
            b.Click += (_, _) => _canvas.Replace(make);
            presets.Children.Add(b);
        }
        Preset("Constant", (_, hi) => ParticleCurve.Line(hi, hi));
        Preset("Grow", (lo, hi) => ParticleCurve.Line(lo, hi));
        Preset("Shrink", (lo, hi) => ParticleCurve.Line(hi, lo));
        Preset("Ease in", (lo, hi) => new ParticleCurve(new CurveKey(0, lo, Out: 0), new CurveKey(1, hi, In: 2 * (hi - lo))));
        Preset("Ease out", (lo, hi) => new ParticleCurve(new CurveKey(0, lo, Out: 2 * (hi - lo)), new CurveKey(1, hi, In: 0)));
        Preset("Up and down", (lo, hi) => ParticleCurve.Through(lo, hi, lo));
        Preset("Blink", (lo, hi) => new ParticleCurve(new CurveKey(0, hi, CurveShape.Step), new CurveKey(0.25f, lo, CurveShape.Step), new CurveKey(0.5f, hi, CurveShape.Step), new CurveKey(0.75f, lo, CurveShape.Step)));

        Width = 420;
        Content = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new Border { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), Child = _canvas },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { Label("Time"), _time, Label("Value"), _value, _shape, fit },
                },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _auto, _delete } },
                new TextBlock
                {
                    Text = "Double-click to add a point and drag to move it. Wheel: zoom. Right mouse button: move the view."
                        + (second is null ? "" : " Every particle gets its own line between the two curves; click a point to choose its curve."),
                    Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap,
                },
                presets,
            },
        };
        ShowKey();
    }

    public CurveCanvas Canvas => _canvas;

    private void ShowKey()
    {
        _showing = true;
        var k = _canvas.SelectedKey;
        _time.Text = InspectorPanel.FormatNumber(k.Time);
        _value.Text = InspectorPanel.FormatNumber(k.Value);
        _shape.SelectedIndex = (int)k.Shape;
        _auto.IsEnabled = k.In is not null || k.Out is not null;
        _delete.IsEnabled = _canvas.Curves[_canvas.SelectedCurve].Keys.Count > 1;
        _showing = false;
    }

    private static bool Parse(string text, out float f) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && float.IsFinite(f);
    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Tokens.Muted };

    private static TextBox Field(string name)
    {
        var t = new TextBox { Classes = { "field" }, Width = 66 };
        AutomationProperties.SetName(t, name);
        return t;
    }
}

/// <summary>The drawing area of <see cref="CurveEditor"/>.</summary>
public sealed class CurveCanvas : Control, IOwnsKeys
{
    private const double KeyRadius = 5, HandleLength = 46, MaxSlope = 10000;
    private const float Gap = 0.001f;
    private enum Drag { None, Key, In, Out, Pan }

    private readonly float _min, _max;
    private double _t0 = -0.04, _t1 = 1.04, _v0, _v1 = 1;
    private Drag _drag;
    private Point _last;

    public ParticleCurve[] Curves { get; }
    public int SelectedCurve { get; private set; }
    public int SelectedIndex { get; private set; }
    public CurveKey SelectedKey => Curves[SelectedCurve].Keys[SelectedIndex];
    public event Action? Changed;
    public event Action? SelectionChanged;

    public CurveCanvas(ParticleCurve curve, ParticleCurve? second, float min, float max)
    {
        (_min, _max) = (float.IsNaN(min) ? -1e6f : min, float.IsNaN(max) ? 1e6f : max);
        Curves = second is null ? [curve] : [curve, second];
        ClipToBounds = Focusable = true;
        AutomationProperties.SetName(this, "Curve");
        Fit();
    }

    public void Fit()
    {
        var all = Curves.SelectMany(c => c.Bake()).ToList();
        double lo = Math.Min(0, all.Min()), hi = all.Max();
        if (hi - lo < 1e-3) hi = lo + 1;
        double pad = (hi - lo) * 0.12;
        (_t0, _t1, _v0, _v1) = (-0.04, 1.04, lo - pad, hi + pad);
        InvalidateVisual();
    }

    // ------------------------------------------------------------------------------------------------ editing

    /// <summary>Changes the selected key. It stays between its neighbors and inside the allowed values.</summary>
    public void SetKey(Func<CurveKey, CurveKey> edit)
    {
        var keys = Curves[SelectedCurve].Keys.ToList();
        var k = edit(keys[SelectedIndex]);
        float from = SelectedIndex > 0 ? keys[SelectedIndex - 1].Time + Gap : 0, to = SelectedIndex < keys.Count - 1 ? keys[SelectedIndex + 1].Time - Gap : 1;
        keys[SelectedIndex] = k with { Time = Math.Clamp(k.Time, Math.Min(from, to), Math.Max(from, to)), Value = Math.Clamp(k.Value, _min, _max) };
        Set(keys);
    }

    /// <summary>Adds a key and selects it. Returns false when there is no room.</summary>
    public bool AddKey(int curve, float time, float value)
    {
        var keys = Curves[curve].Keys.ToList();
        time = Math.Clamp(time, 0, 1);
        if (keys.Count >= ParticleCurve.MaxKeys || keys.Any(k => Math.Abs(k.Time - time) < Gap)) return false;
        int at = keys.TakeWhile(k => k.Time < time).Count();
        keys.Insert(at, new CurveKey(time, Math.Clamp(value, _min, _max), keys[Math.Max(0, at - 1)].Shape));
        (SelectedCurve, SelectedIndex) = (curve, at);
        Set(keys);
        return true;
    }

    public void DeleteKey()
    {
        var keys = Curves[SelectedCurve].Keys.ToList();
        if (keys.Count <= 1) return;
        keys.RemoveAt(SelectedIndex);
        SelectedIndex = Math.Min(SelectedIndex, keys.Count - 1);
        Set(keys);
    }

    /// <summary>Replaces the selected curve by one made from its lowest and highest value.</summary>
    public void Replace(Func<float, float, ParticleCurve> make)
    {
        var values = Curves[SelectedCurve].Bake();
        var (lo, hi) = (values.Min(), values.Max());
        if (hi - lo < 1e-3f) lo = Math.Clamp(0, _min, _max); // a flat curve has no low end of its own
        if (hi - lo < 1e-3f) hi = Math.Clamp(lo + 1, _min, _max);
        SelectedIndex = 0;
        Set(make(lo, hi).Keys);
        Fit();
    }

    private void Set(IEnumerable<CurveKey> keys)
    {
        Curves[SelectedCurve] = new ParticleCurve(keys).Within(_min, _max);
        InvalidateVisual();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------ view

    private Point ToScreen(double t, double v) => new((t - _t0) / (_t1 - _t0) * Bounds.Width, (_v1 - v) / (_v1 - _v0) * Bounds.Height);
    private (double T, double V) ToCurve(Point p) => (_t0 + p.X / Math.Max(1, Bounds.Width) * (_t1 - _t0), _v1 - p.Y / Math.Max(1, Bounds.Height) * (_v1 - _v0));
    public Point PointOf(int curve, int key) => ToScreen(Curves[curve].Keys[key].Time, Curves[curve].Keys[key].Value);

    /// <summary>Where the handles of the selected key are; null when that side is not smooth.</summary>
    private (Point? In, Point? Out) Handles()
    {
        var c = Curves[SelectedCurve];
        int i = SelectedIndex;
        Point? At(float slope, int side)
        {
            var d = new Vector(1 / (_t1 - _t0) * Bounds.Width, -slope / (_v1 - _v0) * Bounds.Height);
            return PointOf(SelectedCurve, i) + d / Math.Max(1e-6, d.Length) * HandleLength * side;
        }
        return (i > 0 && c.Keys[i - 1].Shape == CurveShape.Smooth ? At(c.SlopeIn(i), -1) : null,
            i < c.Keys.Count - 1 && c.Keys[i].Shape == CurveShape.Smooth ? At(c.SlopeOut(i), 1) : null);
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Tokens.Background, new Rect(Bounds.Size));
        var thin = new Pen(Tokens.Tint(Tokens.BorderHex, 0.6));
        for (int i = 0; i <= 4; i++)
        {
            double x = ToScreen(i / 4.0, 0).X;
            ctx.DrawLine(thin, new Point(x, 0), new Point(x, Bounds.Height));
            Text(ctx, InspectorPanel.FormatNumber(i / 4f), new Point(x + 3, Bounds.Height - 15));
        }
        double step = NiceStep((_v1 - _v0) / 5);
        for (double v = Math.Ceiling(_v0 / step) * step; v <= _v1; v += step)
        {
            double y = ToScreen(0, v).Y;
            ctx.DrawLine(Math.Abs(v) < step / 10 ? new Pen(Tokens.Muted) : thin, new Point(0, y), new Point(Bounds.Width, y));
            Text(ctx, InspectorPanel.FormatNumber(Math.Abs(v) < step / 10 ? 0 : v), new Point(3, y - 14));
        }
        for (int c = Curves.Length - 1; c >= 0; c--)
        {
            var pen = new Pen(Tokens.Accent, c == SelectedCurve ? 2 : 1.2, c == 1 ? DashStyle.Dash : null);
            Point? last = null;
            for (double x = 0; x <= Bounds.Width; x += 2)
            {
                var p = new Point(x, ToScreen(0, Curves[c].Evaluate((float)ToCurve(new Point(x, 0)).T)).Y);
                if (last is { } l) ctx.DrawLine(pen, l, p);
                last = p;
            }
            for (int i = 0; i < Curves[c].Keys.Count; i++)
            {
                bool selected = c == SelectedCurve && i == SelectedIndex;
                ctx.DrawEllipse(selected ? Tokens.Accent : Tokens.Background, new Pen(Tokens.Accent, 1.5), PointOf(c, i), KeyRadius, KeyRadius);
            }
        }
        var (hin, hout) = Handles();
        foreach (var h in new[] { hin, hout })
            if (h is { } p)
            {
                ctx.DrawLine(new Pen(Tokens.Muted), PointOf(SelectedCurve, SelectedIndex), p);
                ctx.DrawRectangle(Tokens.Background, new Pen(Tokens.Accent, 1.5), new Rect(p.X - 4, p.Y - 4, 8, 8));
            }
        if (IsFocused) ctx.DrawRectangle(null, new Pen(Tokens.Muted), new Rect(Bounds.Size).Deflate(0.5));
    }

    private static void Text(DrawingContext ctx, string text, Point at) =>
        ctx.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Tokens.Mono), 10, Tokens.Muted), at);

    private static double NiceStep(double raw)
    {
        double p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-9))));
        return raw / p < 2 ? 2 * p : raw / p < 5 ? 5 * p : 10 * p;
    }

    // ------------------------------------------------------------------------------------------------ mouse and keyboard

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var at = _last = e.GetPosition(this);
        e.Handled = true;
        e.Pointer.Capture(this);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { _drag = Drag.Pan; return; }
        var (hin, hout) = Handles();
        if (hin is { } a && Near(a, at)) { _drag = Drag.In; return; }
        if (hout is { } b && Near(b, at)) { _drag = Drag.Out; return; }
        foreach (int c in Curves.Length > 1 ? new[] { SelectedCurve, 1 - SelectedCurve } : [0])
            for (int i = 0; i < Curves[c].Keys.Count; i++)
                if (Near(PointOf(c, i), at))
                {
                    (SelectedCurve, SelectedIndex, _drag) = (c, i, Drag.Key);
                    InvalidateVisual();
                    SelectionChanged?.Invoke();
                    return;
                }
        if (e.ClickCount < 2) return;
        // Add to the curve that is closest to the pointer.
        var (t, v) = ToCurve(at);
        int near = Curves.Length > 1 && Math.Abs(Curves[1].Evaluate((float)t) - v) < Math.Abs(Curves[0].Evaluate((float)t) - v) ? 1 : 0;
        if (AddKey(near, (float)t, (float)v)) _drag = Drag.Key;
    }

    private static bool Near(Point a, Point b) => Math.Abs(a.X - b.X) <= 8 && Math.Abs(a.Y - b.Y) <= 8;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_drag == Drag.None) return;
        var at = e.GetPosition(this);
        var (t, v) = ToCurve(at);
        switch (_drag)
        {
            case Drag.Key: SetKey(k => k with { Time = (float)t, Value = (float)v }); break;
            case Drag.Pan:
                var (lt, lv) = ToCurve(_last);
                (_t0, _t1, _v0, _v1) = (_t0 + lt - t, _t1 + lt - t, _v0 + lv - v, _v1 + lv - v);
                InvalidateVisual();
                break;
            default:
                // A handle can't turn past vertical: the curve has one value at every time.
                double dt = _drag == Drag.Out ? Math.Max(1e-3, t - SelectedKey.Time) : Math.Min(-1e-3, t - SelectedKey.Time);
                var slope = (float)Math.Clamp((v - SelectedKey.Value) / dt, -MaxSlope, MaxSlope);
                bool split = e.KeyModifiers.HasFlag(KeyModifiers.Alt); // Alt moves one side only
                SetKey(k => _drag == Drag.Out ? k with { Out = slope, In = split ? k.In : slope } : k with { In = slope, Out = split ? k.Out : slope });
                break;
        }
        _last = at;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _drag = Drag.None; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => _drag = Drag.None;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var (t, v) = ToCurve(e.GetPosition(this));
        double f = Math.Pow(0.85, e.Delta.Y);
        if ((_t1 - _t0) * f is < 0.01 or > 20 || (_v1 - _v0) * f is < 1e-4 or > 1e8) return;
        (_t0, _t1, _v0, _v1) = (t + (_t0 - t) * f, t + (_t1 - t) * f, v + (_v0 - v) * f, v + (_v1 - v) * f);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        float dt = 0.01f, dv = (float)NiceStep((_v1 - _v0) / 50);
        switch (e.Key)
        {
            case Key.Delete or Key.Back: DeleteKey(); break;
            case Key.Left: SetKey(k => k with { Time = k.Time - dt }); break;
            case Key.Right: SetKey(k => k with { Time = k.Time + dt }); break;
            case Key.Up: SetKey(k => k with { Value = k.Value + dv }); break;
            case Key.Down: SetKey(k => k with { Value = k.Value - dv }); break;
            case Key.PageDown: Select(SelectedIndex + 1); break;
            case Key.PageUp: Select(SelectedIndex - 1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Select(int index)
    {
        SelectedIndex = Math.Clamp(index, 0, Curves[SelectedCurve].Keys.Count - 1);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }
}

/// <summary>A small picture of a value's curve.</summary>
public sealed class CurveThumb(Func<ParticleValue> value) : Control
{
    public override void Render(DrawingContext ctx)
    {
        var v = value();
        ctx.FillRectangle(Tokens.Background, new Rect(Bounds.Size));
        var (lo, hi) = v.Range();
        lo = Math.Min(lo, 0);
        if (hi - lo < 1e-4f) hi = lo + 1;
        foreach (var (curve, pen) in new[] { (v.Curve, new Pen(Tokens.Accent, 1.5)), (v.Curve2, new Pen(Tokens.Accent, 1.5, DashStyle.Dash)) })
        {
            if (curve is null) continue;
            Point? last = null;
            for (double x = 0; x <= Bounds.Width; x += 2)
            {
                var p = new Point(x, 3 + (1 - (curve.Evaluate((float)(x / Bounds.Width)) - lo) / (hi - lo)) * (Bounds.Height - 6));
                if (last is { } l) ctx.DrawLine(pen, l, p);
                last = p;
            }
        }
    }
}
