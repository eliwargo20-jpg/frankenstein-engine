using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Drawings;

/// <summary>
/// The small live preview in the upper right. It has a view of its own: it shows the costume as it is right now, before saving, in its true
/// proportions, and can play all costumes as an animation.
/// </summary>
public sealed class DrawingPreview : UserControl
{
    private readonly DrawingEditor _editor;
    private readonly View _view;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private readonly Button _play;
    private readonly TextBlock _info = new() { FontSize = 11, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0), TextTrimming = TextTrimming.CharacterEllipsis };

    public bool Playing => _timer.IsEnabled;
    /// <summary>The costume that is shown, counted from 0.</summary>
    public int Frame => Playing && _editor.Drawing is { } d ? (int)(_clock.Elapsed.TotalSeconds * Speed) % d.Costumes.Count : _editor.CostumeIndex;
    /// <summary>Costumes in a second.</summary>
    public double Speed { get; set; } = 8;
    public Backdrop Backdrop { get => _view.Backdrop; set { _view.Backdrop = value; _view.InvalidateVisual(); } }

    private sealed class View(DrawingPreview owner, CostumePictures pictures) : Control
    {
        public Backdrop Backdrop;
        public double Zoom, Turn; // 0 is as large as fits
        public bool Marks;
        private int _shown = -1;

        public void Tick() { if (owner.Frame != _shown) InvalidateVisual(); }

        public override void Render(DrawingContext ctx)
        {
            var all = new Rect(Bounds.Size);
            ctx.FillRectangle(Tokens.Background, all);
            var e = owner._editor;
            _shown = owner.Frame;
            if (e.Drawing is not { } d || _shown < 0 || _shown >= d.Costumes.Count) return;
            double fit = Math.Min((Bounds.Width - 16) / d.Width, (Bounds.Height - 16) / d.Height), zoom = Math.Max(0.01, Zoom > 0 ? Zoom : fit);
            var m = Matrix3x2.CreateTranslation(-d.Width / 2f, -d.Height / 2f) * Matrix3x2.CreateScale((float)zoom) * Matrix3x2.CreateRotation((float)(Turn * Math.PI / 180))
                * Matrix3x2.CreateTranslation((float)Bounds.Width / 2, (float)Bounds.Height / 2);
            var picture = pictures.Get(d, d.Costumes[_shown], smooth: zoom < 1 && !d.Crisp);
            ctx.Custom(new CostumeDrawing(all, m, d.Width, d.Height, picture is null ? [] : [(picture, 1)], Backdrop, e.Options.Stroke.Color));
            if (!Marks) return;
            Point At(float x, float y) { var p = Vector2.Transform(new(x, y), m); return new(p.X, p.Y); }
            foreach (var pen in new[] { new Pen(Tokens.Background, 3), new Pen(Tokens.Accent, 1) })
            {
                Point a = At(0, 0), b = At(d.Width, 0), c = At(d.Width, d.Height), f = At(0, d.Height), o = At(d.Origin.X * d.Width, d.Origin.Y * d.Height);
                foreach (var (from, to) in new[] { (a, b), (b, c), (c, f), (f, a) }) ctx.DrawLine(pen, from, to);
                ctx.DrawLine(pen, o - new Avalonia.Vector(7, 0), o + new Avalonia.Vector(7, 0));
                ctx.DrawLine(pen, o - new Avalonia.Vector(0, 7), o + new Avalonia.Vector(0, 7));
            }
        }
    }

    public DrawingPreview(DrawingEditor editor, CostumePictures pictures)
    {
        _editor = editor;
        _view = new View(this, pictures) { ClipToBounds = true };
        AutomationProperties.SetName(_view, "Live preview");
        _play = Ui.Tool(Icons.Play, "Play all costumes", Toggle);
        var options = Ui.Tool(Icons.Settings, "Preview options", null);
        options.Click += (_, _) => Options(options);
        DockPanel.SetDock(options, Dock.Right);
        DockPanel.SetDock(_play, Dock.Left);
        var bar = new Border { BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 1, 0, 0), Child = new DockPanel { Children = { options, _play, _info } } };
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { bar, _view } };
        _timer.Tick += (_, _) => { _view.Tick(); Info(); };
        editor.Changed += Refresh;
        editor.StateChanged += Refresh;
        DetachedFromVisualTree += (_, _) => Stop();
        PointerWheelChanged += (_, e) => { SetZoom(Math.Clamp((_view.Zoom > 0 ? _view.Zoom : Fit) * Math.Pow(1.2, e.Delta.Y), 0.05, 32)); e.Handled = true; };
    }

    private double Fit => _editor.Drawing is { } d ? Math.Max(0.05, Math.Min((_view.Bounds.Width - 16) / d.Width, (_view.Bounds.Height - 16) / d.Height)) : 1;
    private void SetZoom(double zoom) { _view.Zoom = zoom; _view.InvalidateVisual(); Info(); }

    private void Refresh()
    {
        if (Playing && _editor.Drawing is not { Costumes.Count: > 1 }) Stop();
        _play.IsEnabled = _editor.Drawing is { Costumes.Count: > 1 };
        _view.InvalidateVisual();
        Info();
    }

    private void Info() => _info.Text = _editor.Drawing is not { } d ? "" : Playing ? $"{Frame + 1} of {d.Costumes.Count}" : $"{d.Width} x {d.Height}{(_view.Zoom > 0 ? $"  ·  {_view.Zoom * 100:0}%" : "")}";

    public void Toggle()
    {
        if (Playing) { Stop(); return; }
        if (_editor.Drawing is not { Costumes.Count: > 1 }) return;
        _clock.Restart();
        _timer.Start();
        _play.Content = Icons.Make(Icons.Stop);
        Ui.Name(_play, "Stop");
    }

    public void Stop()
    {
        if (!Playing) return;
        _timer.Stop();
        _play.Content = Icons.Make(Icons.Play);
        Ui.Name(_play, "Play all costumes");
        _view.InvalidateVisual();
        Info();
    }

    private void Options(Control at)
    {
        MenuItem Item(string text, bool on, Action act)
        {
            var i = new MenuItem { Header = text, ToggleType = MenuItemToggleType.Radio, IsChecked = on };
            i.Click += (_, _) => act();
            return i;
        }
        MenuItem Menu(string text, IEnumerable<MenuItem> items) => new() { Header = text, ItemsSource = items.ToList() };
        var marks = new MenuItem { Header = "Show edges and middle point", ToggleType = MenuItemToggleType.CheckBox, IsChecked = _view.Marks };
        marks.Click += (_, _) => { _view.Marks = !_view.Marks; _view.InvalidateVisual(); };
        new MenuFlyout
        {
            Items =
            {
                Menu("Background", Enum.GetValues<Backdrop>().Select(b => Item(b == Backdrop.Solid ? "Outline color" : b.ToString(), Backdrop == b, () => Backdrop = b))),
                Menu("Size", new[] { 0, 0.5, 1, 2, 4, 8 }.Select(z => Item(z == 0 ? "Fit" : $"{z * 100:0}%", _view.Zoom == z, () => SetZoom(z)))),
                Menu("Turned", new[] { 0.0, 45, 90, 135, 180, 270 }.Select(t => Item($"{t:0}°", _view.Turn == t, () => { _view.Turn = t; _view.InvalidateVisual(); }))),
                Menu("Speed", new[] { 2.0, 4, 8, 12, 24 }.Select(s => Item($"{s:0} costumes a second", Speed == s, () => Speed = s))),
                marks,
            },
        }.ShowAt(at);
    }
}
