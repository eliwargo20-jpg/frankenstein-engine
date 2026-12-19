using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.Inspector;
using Tessera.Particles;
using AvColor = Avalonia.Media.Color;
using TsColor = Tessera.Core.Color;

namespace Tessera.Editor.Effects;

/// <summary>Edits colors and opacity over time. Opacity stops are above the bar, color stops below it.</summary>
public sealed class GradientEditor : UserControl
{
    private readonly GradientBar _bar;
    private readonly TextBox _time = new() { Classes = { "field" }, Width = 60 };
    private readonly ContentControl _value = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, Width = 170 };
    private readonly Button _delete = new() { Content = "Delete", FontSize = 12 };
    private bool _fromField;

    public event Action<ParticleGradient>? Changed;
    public GradientBar Bar => _bar;

    public GradientEditor(ParticleGradient gradient)
    {
        _bar = new GradientBar(gradient) { Height = 64 };
        _bar.Changed += () => { if (!_fromField) ShowStop(); Changed?.Invoke(_bar.Gradient); };
        _bar.SelectionChanged += ShowStop;
        AutomationProperties.SetName(_time, "Position of the stop, from 0 to 1");
        InspectorPanel.Commit(_time, t => { if (Parse(t, out var f)) _bar.MoveStop(f); ShowStop(); });
        _delete.Click += (_, _) => _bar.DeleteStop();

        var presets = new WrapPanel();
        foreach (var (name, g) in Presets)
        {
            var b = new Button { Padding = new Thickness(2), Margin = new Thickness(0, 0, 4, 4), Content = new GradientThumb(() => g) { Width = 52, Height = 16 } };
            ToolTip.SetTip(b, name);
            AutomationProperties.SetName(b, name);
            b.Click += (_, _) => _bar.Replace(g);
            presets.Children.Add(b);
        }
        Width = 420;
        Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                _bar,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { new TextBlock { Text = "Position", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Tokens.Muted }, _time, _value, _delete },
                },
                new TextBlock
                {
                    Text = "Top: how solid it is. Bottom: colors. Click next to the bar to add a stop, drag it to move it, press Delete to remove it.",
                    Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap,
                },
                presets,
            },
        };
        ShowStop();
    }

    private static readonly (string Name, ParticleGradient Gradient)[] Presets =
    [
        ("White, fading out", ParticleGradient.FadeOut),
        ("Fire", ParticleGradient.Of("#FFF3B0", "#FF9A3C", "#D13A1A", "#3A120800")),
        ("Smoke", ParticleGradient.Of("#80808000", "#70707099", "#50505000")),
        ("Magic", ParticleGradient.Of("#FFFFFF", "#B58CFF", "#4C6BFF00")),
        ("Ice", ParticleGradient.Of("#FFFFFF", "#9FE3FF", "#4AA8E000")),
        ("Nature", ParticleGradient.Of("#F2FFB0", "#7ED957", "#2E7D3200")),
        ("Rainbow", ParticleGradient.Of("#FF5252", "#FFD452", "#52FF7A", "#52C8FF", "#A252FF")),
    ];

    private void ShowStop()
    {
        _time.Text = InspectorPanel.FormatNumber(_bar.SelectedTime);
        _delete.IsEnabled = _bar.CanDelete;
        if (!_bar.AlphaSelected)
        {
            int stop = _bar.SelectedIndex;
            _value.Content = InspectorPanel.ColorEditor(_bar.Gradient.Colors[stop].Color, false, c =>
            {
                if (_bar.AlphaSelected || _bar.SelectedIndex != stop) return; // an old field that loses focus
                _fromField = true; // the color picker stays open while it is used
                try { _bar.SetColor(c); } finally { _fromField = false; }
            });
            return;
        }
        var box = new TextBox
        {
            Text = InspectorPanel.FormatNumber(_bar.Gradient.Alphas[_bar.SelectedIndex].Alpha * 100), Classes = { "field" },
            InnerRightContent = new TextBlock { Text = "% solid ", Foreground = Tokens.Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(box, "How solid, in percent");
        InspectorPanel.Commit(box, t => { if (Parse(t, out var f)) _bar.SetAlpha(f / 100); });
        _value.Content = box;
    }

    private static bool Parse(string text, out float f) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && float.IsFinite(f);
}

/// <summary>The bar with its stops.</summary>
public sealed class GradientBar : Control, IOwnsKeys
{
    private const double Lane = 18, Side = 10;
    private bool _dragging;

    public ParticleGradient Gradient { get; private set; }
    public bool AlphaSelected { get; private set; }
    public int SelectedIndex { get; private set; }
    public float SelectedTime => AlphaSelected ? Gradient.Alphas[SelectedIndex].Time : Gradient.Colors[SelectedIndex].Time;
    public bool CanDelete => (AlphaSelected ? Gradient.Alphas.Count : Gradient.Colors.Count) > 1;
    public event Action? Changed;
    public event Action? SelectionChanged;

    public GradientBar(ParticleGradient gradient)
    {
        Gradient = gradient;
        Focusable = true;
        AutomationProperties.SetName(this, "Gradient");
    }

    private double X(float t) => Side + t * (Bounds.Width - 2 * Side);
    private float T(double x) => (float)Math.Clamp((x - Side) / Math.Max(1, Bounds.Width - 2 * Side), 0, 1);

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // so the lanes can be clicked
        GradientThumb.Draw(ctx, Gradient, new Rect(Side, Lane, Math.Max(0, Bounds.Width - 2 * Side), Math.Max(0, Bounds.Height - 2 * Lane)));
        for (int i = 0; i < Gradient.Alphas.Count; i++)
        {
            var a = (byte)(Gradient.Alphas[i].Alpha * 255);
            Stop(X(Gradient.Alphas[i].Time), true, AvColor.FromRgb(a, a, a), AlphaSelected && i == SelectedIndex);
        }
        for (int i = 0; i < Gradient.Colors.Count; i++)
        {
            var c = Gradient.Colors[i].Color;
            Stop(X(Gradient.Colors[i].Time), false, AvColor.FromRgb(c.R8, c.G8, c.B8), !AlphaSelected && i == SelectedIndex);
        }

        void Stop(double x, bool top, AvColor fill, bool selected)
        {
            double y = top ? 2 : Bounds.Height - 14;
            ctx.DrawRectangle(new SolidColorBrush(fill), new Pen(selected ? Tokens.Accent : Tokens.Muted, selected ? 2.5 : 1), new Rect(x - 5, y, 10, 12));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        e.Handled = true;
        var at = e.GetPosition(this);
        bool top = at.Y < Bounds.Height / 2;
        var times = top ? Gradient.Alphas.Select(a => a.Time).ToList() : Gradient.Colors.Select(c => c.Time).ToList();
        int hit = -1;
        double best = 7;
        for (int i = 0; i < times.Count; i++)
            if (Math.Abs(X(times[i]) - at.X) is var d && d <= best) (hit, best) = (i, d);
        if (hit < 0)
        {
            if (!AddStop(top, T(at.X))) return;
        }
        else
        {
            (AlphaSelected, SelectedIndex) = (top, hit);
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
        _dragging = true;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e) { if (_dragging) MoveStop(T(e.GetPosition(this).X)); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _dragging = false; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => _dragging = false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Delete or Key.Back: DeleteStop(); break;
            case Key.Left: MoveStop(SelectedTime - 0.01f); break;
            case Key.Right: MoveStop(SelectedTime + 0.01f); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Adds a stop that looks like the gradient at that place. Returns false when there is no room.</summary>
    public bool AddStop(bool alpha, float time)
    {
        if ((alpha ? Gradient.Alphas.Count : Gradient.Colors.Count) >= ParticleGradient.MaxKeys) return false;
        var now = Gradient.Evaluate(time);
        AlphaSelected = alpha;
        SelectedIndex = alpha ? Gradient.Alphas.Count(a => a.Time <= time) : Gradient.Colors.Count(c => c.Time <= time);
        Set(new ParticleGradient(alpha ? Gradient.Colors : Gradient.Colors.Append((time, now)), alpha ? Gradient.Alphas.Append((time, now.A)) : Gradient.Alphas));
        return true;
    }

    /// <summary>Moves the selected stop, but not past its neighbors.</summary>
    public void MoveStop(float time)
    {
        var times = AlphaSelected ? Gradient.Alphas.Select(a => a.Time).ToList() : Gradient.Colors.Select(c => c.Time).ToList();
        float from = SelectedIndex > 0 ? times[SelectedIndex - 1] : 0, to = SelectedIndex < times.Count - 1 ? times[SelectedIndex + 1] : 1;
        float t = Math.Clamp(time, from, to);
        Set(new ParticleGradient(AlphaSelected ? Gradient.Colors : Gradient.Colors.Select((c, i) => i == SelectedIndex ? (t, c.Color) : c),
            AlphaSelected ? Gradient.Alphas.Select((a, i) => i == SelectedIndex ? (t, a.Alpha) : a) : Gradient.Alphas));
    }

    public void SetColor(TsColor color)
    {
        if (!AlphaSelected) Set(new ParticleGradient(Gradient.Colors.Select((c, i) => i == SelectedIndex ? (c.Time, color) : c), Gradient.Alphas));
    }

    public void SetAlpha(float alpha)
    {
        if (AlphaSelected) Set(new ParticleGradient(Gradient.Colors, Gradient.Alphas.Select((a, i) => i == SelectedIndex ? (a.Time, Math.Clamp(alpha, 0, 1)) : a)));
    }

    public void DeleteStop()
    {
        if (!CanDelete) return;
        int gone = SelectedIndex;
        SelectedIndex = Math.Max(0, gone - 1);
        Set(new ParticleGradient(AlphaSelected ? Gradient.Colors : Gradient.Colors.Where((_, i) => i != gone), AlphaSelected ? Gradient.Alphas.Where((_, i) => i != gone) : Gradient.Alphas));
    }

    public void Replace(ParticleGradient g)
    {
        (AlphaSelected, SelectedIndex) = (false, 0);
        Set(g);
    }

    private void Set(ParticleGradient g)
    {
        Gradient = g;
        InvalidateVisual();
        Changed?.Invoke();
    }
}

/// <summary>A gradient as a picture, on a checkerboard that shows through where it is see-through.</summary>
public sealed class GradientThumb(Func<ParticleGradient> gradient) : Control
{
    private static readonly IBrush Dark = new SolidColorBrush(AvColor.FromRgb(0x50, 0x50, 0x50)), Light = new SolidColorBrush(AvColor.FromRgb(0x80, 0x80, 0x80));

    public override void Render(DrawingContext ctx) => Draw(ctx, gradient(), new Rect(Bounds.Size));

    public static void Draw(DrawingContext ctx, ParticleGradient g, Rect r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        Checkerboard(ctx, r, 6);
        for (double x = 0; x < r.Width; x += 2)
        {
            var c = g.Evaluate((float)(x / r.Width));
            ctx.FillRectangle(new SolidColorBrush(AvColor.FromArgb(c.A8, c.R8, c.G8, c.B8)), new Rect(r.X + x, r.Y, Math.Min(2, r.Width - x), r.Height));
        }
        ctx.DrawRectangle(null, new Pen(Tokens.Border), r);
    }

    public static void Checkerboard(DrawingContext ctx, Rect r, double size)
    {
        ctx.FillRectangle(Dark, r);
        using var clip = ctx.PushClip(r);
        for (int y = 0; y * size < r.Height; y++)
            for (int x = y % 2; x * size < r.Width; x += 2) ctx.FillRectangle(Light, new Rect(r.X + x * size, r.Y + y * size, size, size));
    }
}
