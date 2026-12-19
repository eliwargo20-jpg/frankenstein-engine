using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.Editor.MainWindow;
using Tessera.Particles;
using Tessera.Projects;
using Tessera.Rendering2D;
using AvColor = Avalonia.Media.Color;
using Vector = Avalonia.Vector;

namespace Tessera.Editor.Effects;

/// <summary>Plays one effect with the real simulation: time controls, numbers, camera and background.</summary>
public sealed class EffectPreview : UserControl
{
    private readonly EffectCanvas _canvas = new();
    private readonly Button _play = Tool(Icons.Pause, "Pause"), _restart = Tool(Icons.Restart, "Restart from the beginning");
    private readonly TextBlock _numbers = new() { FontFamily = Tokens.Mono, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = Tokens.Muted };
    private readonly TextBlock _note = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4), Foreground = Tokens.Warning };
    private readonly TextBox _seed = new() { Classes = { "field" }, Width = 70, Text = "1" };

    public EffectCanvas Canvas => _canvas;

    public EffectPreview()
    {
        var step = new Button { Content = "Step", FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(step, "Pause and go on by one step (1/60 second)");
        var speed = new ComboBox { ItemsSource = new[] { "0.1x", "0.25x", "0.5x", "1x", "2x" }, SelectedIndex = 3, FontSize = 12, MinWidth = 74 };
        AutomationProperties.SetName(speed, "Speed");
        ToolTip.SetTip(speed, "How fast the preview runs. The game is not changed.");
        var moving = new ToggleButton { Content = "Move", FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(moving, "Moves the effect in a circle, to see trails and particles that stay behind");
        var reset = new Button { Content = "Reset view", FontSize = 12, Padding = new Thickness(8, 4) };
        var background = new ComboBox { ItemsSource = new[] { "Black", "Dark gray", "White", "Checkerboard", "Sky" }, SelectedIndex = 1, FontSize = 12, MinWidth = 120 };
        AutomationProperties.SetName(background, "Background");
        ToolTip.SetTip(background, "Background of the preview. The game is not changed.");
        var grid = new ToggleButton { Content = "Grid", FontSize = 12, Padding = new Thickness(8, 4), IsChecked = true };
        ToolTip.SetTip(grid, "One square is one unit");
        var frame = new ToggleButton { Content = "Game window", FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(frame, "Shows how much a game camera with size 5 sees in the window size of this project");
        AutomationProperties.SetName(_seed, "Random seed of the preview");
        ToolTip.SetTip(_seed, "The same number always gives the same particles. Only used by the preview, unless the effect has its own random seed.");
        var dice = new Button { Content = "New", FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(dice, "Try another random seed");

        _play.Click += (_, _) => _canvas.Playing = !_canvas.Playing;
        _restart.Click += (_, _) => { _canvas.Restart(); _canvas.Playing = true; };
        step.Click += (_, _) => { _canvas.Playing = false; _canvas.Step(); };
        speed.SelectionChanged += (_, _) => _canvas.Speed = new[] { 0.1f, 0.25f, 0.5f, 1, 2 }[Math.Max(0, speed.SelectedIndex)];
        moving.IsCheckedChanged += (_, _) => _canvas.Moving = moving.IsChecked == true;
        reset.Click += (_, _) => _canvas.ResetView();
        background.SelectionChanged += (_, _) => _canvas.SetBackground(background.SelectedIndex);
        grid.IsCheckedChanged += (_, _) => _canvas.ShowGrid = grid.IsChecked == true;
        frame.IsCheckedChanged += (_, _) => _canvas.ShowFrame = frame.IsChecked == true;
        Inspector.InspectorPanel.Commit(_seed, t =>
        {
            if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) _canvas.Seed = n;
            _seed.Text = _canvas.Seed.ToString(CultureInfo.InvariantCulture);
        });
        dice.Click += (_, _) => { _canvas.Seed = Random.Shared.Next(1, 100000); _seed.Text = _canvas.Seed.ToString(CultureInfo.InvariantCulture); };
        _canvas.Updated += ShowState;

        static TextBlock Label(string text) => new() { Text = text, FontSize = 12, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        static Control Bar(params Control[] items)
        {
            var row = new WrapPanel { Margin = new Thickness(6, 4) };
            foreach (var i in items) { i.Margin = new Thickness(i.Margin.Left, 2, i.Margin.Right + 4, 2); row.Children.Add(i); }
            return new Border { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
        }
        var top = Bar(_play, _restart, step, Label("Speed"), speed, Label("Seed"), _seed, dice, moving);
        var bottom = Bar(Label("Background"), background, grid, frame, reset);
        var info = new Border { Background = Tokens.Panel, Padding = new Thickness(10, 5), Child = _numbers };
        foreach (var (c, dock) in new[] { (top, Dock.Top), (bottom, Dock.Top), (info, Dock.Bottom), (_note, Dock.Bottom) }) DockPanel.SetDock(c, dock);
        Content = new DockPanel { Children = { top, bottom, info, _note, _canvas } };
        ShowState();
    }

    private static Button Tool(string icon, string name)
    {
        var b = new Button { Classes = { "tool" }, Content = Icons.Make(icon) };
        ToolTip.SetTip(b, name);
        AutomationProperties.SetName(b, name);
        return b;
    }

    private bool _shownPlaying = true;

    private void ShowState()
    {
        if (_shownPlaying != _canvas.Playing)
        {
            _shownPlaying = _canvas.Playing;
            _play.Content = Icons.Make(_shownPlaying ? Icons.Pause : Icons.Play);
            ToolTip.SetTip(_play, _shownPlaying ? "Pause" : "Play");
            AutomationProperties.SetName(_play, _shownPlaying ? "Pause" : "Play");
        }
        _numbers.Text = string.Create(CultureInfo.InvariantCulture,
            $"{_canvas.Count,6} particles    {_canvas.Time,6:0.00} s    {_canvas.Milliseconds,5:0.00} ms per frame (CPU)");
        var note = _canvas.IsThinned ? "Only a part of the particles is drawn here, because this computer is too slow to draw them all. The game draws all of them."
            : _canvas.Slow ? "This effect is too heavy to preview at full speed, so it runs slower here. Fewer particles help."
            : _canvas.StartedByOthers ? "Another effect starts this one. The preview starts it once every second, so you can see it."
            : _canvas.HitsScene ? "This effect hits scene objects. There are none in this preview, so press Play to see that."
            : "";
        if (_note.Text != note) { _note.Text = note; _note.IsVisible = note.Length > 0; }
    }
}

/// <summary>The picture of <see cref="EffectPreview"/>. Left mouse button moves the effect, right moves the view, the wheel zooms.</summary>
public sealed class EffectCanvas : Control
{
    private const double StartScale = 60;
    private readonly ParticlePainter _painter = new();
    private readonly RenderQueue2D _queue = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private ParticleEffectLibrary? _library;
    private GameProject? _project;
    private string? _id;
    private ParticleSimulation? _simulation;
    private bool _stale, _playing = true, _grid = true, _frame, _checker;
    private IBrush _background = Tokens.Elevated;
    private Vector2 _effectAt;
    private double _scale = StartScale, _angle;
    private Vector _pan;
    private Point _last;
    private int _drag, _seed = 1;

    public event Action? Updated;

    public float Speed { get; set; } = 1;
    public bool Moving { get; set; }
    public bool Playing { get => _playing; set { _playing = value; Changed(); } }
    public bool ShowGrid { get => _grid; set { _grid = value; Changed(); } }
    public bool ShowFrame { get => _frame; set { _frame = value; Changed(); } }
    /// <summary>Seed of the preview. An effect with a seed of its own uses that one.</summary>
    public int Seed { get => _seed; set { _seed = value; _simulation = null; _stale = true; Refresh(); } }
    public int Count => _simulation?.AliveCount ?? 0;
    public float Time { get; private set; }
    /// <summary>Time the last frame took to simulate and prepare for drawing.</summary>
    public double Milliseconds { get; private set; }
    public bool Slow { get; private set; }
    /// <summary>Makes no particles by itself, only when another effect asks for them.</summary>
    public bool StartedByOthers { get; private set; }
    private float _nextStart;
    /// <summary>Drawing all of it would take too long on this computer, so a part is left out.</summary>
    public bool IsThinned => _painter.IsThinned;
    public bool HitsScene => _simulation?.Program.Effect.Collision is { Enabled: true, With: CollideWith.SceneObjects };

    public EffectCanvas()
    {
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Effect preview");
        _timer.Tick += (_, _) =>
        {
            float seconds = (float)_clock.Elapsed.TotalSeconds;
            _clock.Restart();
            if (IsEffectivelyVisible) Tick(seconds);
            ParticlePainter.Rest(_timer, _clock.Elapsed);
        };
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); _queued = false; }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); _clock.Restart(); _timer.Start(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); _timer.Stop(); }

    /// <summary>Plays the effect <paramref name="id"/> of <paramref name="library"/> from the beginning.</summary>
    public void Show(ParticleEffectLibrary? library, string? id, GameProject? project)
    {
        if (_project != project) _painter.Clear();
        (_library, _id, _project, _simulation, _stale, _effectAt) = (library, id, project, null, true, default);
        Refresh();
    }

    /// <summary>Plays another version of the shown effect, going on at the same moment, so dragging a slider does not start it again and again.</summary>
    public void Replace(ParticleEffectLibrary library, string id) => (_library, _id, _stale) = (library, id, true);

    /// <summary>The effect was edited: goes on at the same moment, with the same random numbers.</summary>
    public void Invalidate() => _stale = true;

    public void ClearImages() => _painter.Clear();

    private EmitterPose Pose => new(Matrix3x2.CreateTranslation(_effectAt));

    private void Refresh()
    {
        if (!_stale) return;
        _stale = false;
        var program = _library?.ProgramOf(_id);
        if (program is null) { _simulation = null; Changed(); return; }
        float until = _simulation is null ? 0 : Time;
        StartedByOthers = program.Effect is { SubEffects.Enabled: false, Emission: var emission } && (!emission.Enabled || emission is { Rate.Max: 0, RateOverDistance.Max: 0, Bursts.Count: 0 }) && _library!.All.Any(e => e.UsedEffects.Contains(_id!));
        _nextStart = 0;
        _simulation = new ParticleSimulation(program, program.Effect.Main.Seed is var own and not 0 ? own : _seed);
        _simulation.Play();
        // Catch up with the moment before the edit, but never keep the editor waiting for it.
        var limit = Stopwatch.StartNew();
        Time = 0;
        while (Time < until && limit.ElapsedMilliseconds < 30)
        {
            _simulation.Step(Pose);
            Time += ParticleSimulation.StepTime;
        }
        if (!StartedByOthers && !_simulation.IsPlaying) Restart();
        Changed();
    }

    public void Restart()
    {
        _simulation?.Restart();
        Time = _nextStart = 0;
        Changed();
    }

    /// <summary>One simulation step, also while paused.</summary>
    public void Step()
    {
        Refresh();
        Run(ParticleSimulation.StepTime);
        Changed();
    }

    /// <summary>One frame of the preview.</summary>
    public void Tick(float seconds)
    {
        Refresh();
        if (!_playing || _simulation is null) return;
        // When one step takes longer than a frame, time slows down instead of the editor.
        Run(Slow ? ParticleSimulation.StepTime : Math.Min(seconds, 0.05f) * Speed);
        Changed(queued: true);
    }

    private void Run(float seconds)
    {
        if (_simulation is null) return;
        if (StartedByOthers)
        {
            _nextStart -= seconds;
            if (_nextStart <= 0) { _simulation.Burst(10, Pose); _nextStart = 1; }
        }
        else if (!_simulation.IsPlaying) { _simulation.Restart(); Time = 0; } // one-time effects repeat
        if (Moving)
        {
            _angle += seconds * 2.5;
            _effectAt = new Vector2((float)Math.Cos(_angle), (float)Math.Sin(_angle)) * 2;
        }
        var watch = Stopwatch.StartNew();
        _simulation.Advance(seconds, Pose);
        Time += seconds;
        BuildQueue();
        Milliseconds = watch.Elapsed.TotalMilliseconds;
        Slow = Slow ? Milliseconds > 8 : Milliseconds > 30;
    }

    private void BuildQueue()
    {
        _queued = true;
        _queue.Clear();
        if (Bounds.Width > 0)
        {
            var (a, b) = (ToWorld(new Point(0, Bounds.Height)), ToWorld(new Point(Bounds.Width, 0)));
            _queue.View = new Vector4(a.X, a.Y, b.X, b.Y);
        }
        _simulation?.Draw(_queue);
        _queue.Sort();
    }

    /// <summary>The list of quads fits the current moment and view.</summary>
    private bool _queued;

    private void Changed(bool queued = false)
    {
        _queued = queued;
        InvalidateVisual();
        Updated?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------ view

    private Point Origin => new(Bounds.Width / 2 + _pan.X, Bounds.Height * 0.55 + _pan.Y);
    private Vector2 ToWorld(Point p) => new((float)((p.X - Origin.X) / _scale), (float)((Origin.Y - p.Y) / _scale));

    public void ResetView()
    {
        (_scale, _pan, _effectAt) = (StartScale, default, default);
        Changed();
    }

    public void SetBackground(int choice)
    {
        _checker = choice == 3;
        _background = choice switch { 0 => Brushes.Black, 2 => Brushes.White, 4 => new SolidColorBrush(AvColor.FromRgb(0x7E, 0xB6, 0xE8)), _ => Tokens.Elevated };
        Changed();
    }

    public override void Render(DrawingContext ctx)
    {
        var all = new Rect(Bounds.Size);
        if (_checker) GradientThumb.Checkerboard(ctx, all, 16); else ctx.FillRectangle(_background, all);
        if (_grid)
        {
            double step = _scale;
            while (step < 12) step *= 5;
            var (thin, axis) = (new Pen(Tokens.Tint("#808080", 0.25)), new Pen(Tokens.Tint("#808080", 0.7)));
            for (double x = Origin.X % step; x < Bounds.Width; x += step) ctx.DrawLine(Math.Abs(x - Origin.X) < 0.5 ? axis : thin, new Point(x, 0), new Point(x, Bounds.Height));
            for (double y = Origin.Y % step; y < Bounds.Height; y += step) ctx.DrawLine(Math.Abs(y - Origin.Y) < 0.5 ? axis : thin, new Point(0, y), new Point(Bounds.Width, y));
        }
        if (_simulation?.Program.Effect.Collision is { Enabled: true, With: CollideWith.Ground } ground)
        {
            double y = Origin.Y - (_effectAt.Y + ground.GroundHeight) * _scale;
            ctx.DrawLine(new Pen(Tokens.Muted, 2), new Point(0, y), new Point(Bounds.Width, y));
        }
        if (!_queued) BuildQueue();
        _painter.Draw(ctx, _queue.Sprites, 0, _queue.Sprites.Count, Origin, _scale, Bounds.Size, _project);
        if (_frame && _project?.Settings.Window is { Width: > 0, Height: > 0 } w)
        {
            double h = 10 * _scale, width = h * w.Width / w.Height;
            var r = new Rect(Origin.X - width / 2, Origin.Y - h / 2, width, h);
            ctx.DrawRectangle(null, new Pen(Tokens.Accent, 1, DashStyle.Dash), r);
            ctx.DrawText(new FormattedText($"{w.Width} x {w.Height}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Tokens.Mono), 11, Tokens.Accent), new Point(Math.Max(4, r.X + 4), Math.Max(4, r.Y + 4)));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetCurrentPoint(this);
        _drag = p.Properties.IsLeftButtonPressed ? 1 : 2;
        _last = p.Position;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_drag == 0) return;
        var at = e.GetPosition(this);
        var by = at - _last;
        _last = at;
        if (_drag == 1) _effectAt += new Vector2((float)(by.X / _scale), (float)(-by.Y / _scale)); else _pan += by;
        Changed();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _drag = 0; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => _drag = 0;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var at = e.GetPosition(this);
        var before = ToWorld(at);
        _scale = Math.Clamp(_scale * Math.Pow(1.15, e.Delta.Y), 4, 1500);
        _pan += new Vector(at.X - (Origin.X + before.X * _scale), at.Y - (Origin.Y - before.Y * _scale));
        e.Handled = true;
        Changed();
    }
}
