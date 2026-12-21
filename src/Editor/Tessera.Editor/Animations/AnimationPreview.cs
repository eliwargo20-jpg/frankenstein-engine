using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Editor.Effects;
using Tessera.Editor.MainWindow;

namespace Tessera.Editor.Animations;

/// <summary>Plays a clip the way the game does, with buttons to stop it, go through it frame by frame and slow it down.</summary>
public sealed class AnimationPreview : UserControl
{
    private static readonly double[] Speeds = [0.1, 0.25, 0.5, 1, 2];

    private readonly AnimationCanvas _canvas = new();
    private readonly Button _play = Tool(Icons.Play, "Play");
    private readonly TextBlock _numbers = new() { FontFamily = Tokens.Mono, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = Tokens.Muted, Margin = new Thickness(8, 0) };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private AnimationClip? _clip;
    private double _speed = 1;
    private bool _attached;

    /// <summary>The preview shows another moment.</summary>
    public event Action? Moved;

    public AnimationCanvas Canvas => _canvas;
    public bool Playing { get; private set; }
    /// <summary>Seconds since the start of the clip.</summary>
    public double Time { get; private set; }
    /// <summary>Which frame is shown, as a position in the clip.</summary>
    public int Step => _clip?.GetStepAt(Time) ?? 0;

    public AnimationPreview()
    {
        var back = Tool("M6,5H8V19H6V5M18,5V19L9,12L18,5Z", "Previous frame");
        var next = Tool("M16,5H18V19H16V5M6,5L15,12L6,19V5Z", "Next frame");
        var speed = new ComboBox { ItemsSource = Speeds.Select(s => s.ToString(CultureInfo.InvariantCulture) + "x").ToList(), SelectedIndex = 3, FontSize = 12, MinWidth = 74 };
        AutomationProperties.SetName(speed, "Preview speed");
        ToolTip.SetTip(speed, "How fast the preview runs. The game is not changed.");
        var ghost = new ToggleButton { Content = "Ghost", FontSize = 12, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(ghost, "Also shows the frame before this one, faintly, so you can see how much moves");
        var background = new ComboBox { ItemsSource = new[] { "Checkerboard", "Black", "White" }, SelectedIndex = 0, FontSize = 12, MinWidth = 120 };
        AutomationProperties.SetName(background, "Preview background");
        ToolTip.SetTip(background, "Background of the preview. The game is not changed.");

        _play.Click += (_, _) => TogglePlay();
        back.Click += (_, _) => Go(Step - 1);
        next.Click += (_, _) => Go(Step + 1);
        speed.SelectionChanged += (_, _) => _speed = Speeds[Math.Max(0, speed.SelectedIndex)];
        ghost.IsCheckedChanged += (_, _) => { _canvas.Ghost = ghost.IsChecked == true; _canvas.InvalidateVisual(); };
        background.SelectionChanged += (_, _) => { _canvas.Backdrop = background.SelectedIndex; _canvas.InvalidateVisual(); };
        _timer.Tick += (_, _) =>
        {
            var seconds = _clock.Elapsed.TotalSeconds;
            _clock.Restart();
            if (IsEffectivelyVisible) Advance(Math.Min(seconds, 0.25));
        };

        var row = new WrapPanel { Margin = new Thickness(6, 4) };
        foreach (var c in new Control[] { back, _play, next, speed, ghost, background, _numbers }) { c.Margin = new Thickness(c.Margin.Left, 2, 4, 2); row.Children.Add(c); }
        var bar = new Border { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { bar, _canvas } };
    }

    private static Button Tool(string icon, string name)
    {
        var b = new Button { Classes = { "tool" }, Content = Icons.Make(icon) };
        ToolTip.SetTip(b, name);
        AutomationProperties.SetName(b, name);
        return b;
    }

    // The preview only takes time while it can be seen.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); _attached = true; if (Playing) Start(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); _attached = false; _timer.Stop(); }
    private void Start() { _clock.Restart(); _timer.Start(); }

    /// <summary>Shows a clip. A changed version of the same clip goes on where it was.</summary>
    public void Show(AnimationClip? clip, Bitmap? bitmap, AssetMeta? meta)
    {
        if (clip?.Id != _clip?.Id)
        {
            Time = 0;
            SetPlaying(clip is not null);
        }
        _clip = clip;
        Time = Math.Min(Time, clip?.Duration ?? 0);
        _canvas.Show(clip, bitmap, meta);
        Update();
    }

    public void TogglePlay()
    {
        if (!Playing && _clip is { Loop: false } c && Time >= c.Duration) Time = 0;
        SetPlaying(!Playing && _clip is not null);
    }

    private void SetPlaying(bool playing)
    {
        Playing = playing;
        _play.Content = Icons.Make(playing ? Icons.Pause : Icons.Play);
        ToolTip.SetTip(_play, playing ? "Pause" : "Play");
        AutomationProperties.SetName(_play, playing ? "Pause" : "Play");
        if (playing && _attached) Start(); else _timer.Stop();
        Update();
    }

    /// <summary>Stops at the beginning of a frame. After the last one comes the first one.</summary>
    public void Go(int step)
    {
        if (_clip is not { FrameCount: > 0 } clip) return;
        step = (step % clip.FrameCount + clip.FrameCount) % clip.FrameCount;
        Time = Enumerable.Range(0, step).Sum(clip.GetStepDuration);
        SetPlaying(false);
    }

    /// <summary>Goes on by <paramref name="seconds"/>, times the chosen speed.</summary>
    public void Advance(double seconds)
    {
        if (!Playing || _clip is not { Duration: > 0 } clip) return;
        Time += seconds * _speed;
        if (Time >= clip.Duration)
        {
            if (clip.Loop) Time %= clip.Duration;
            else { Time = clip.Duration; SetPlaying(false); return; }
        }
        Update();
    }

    private void Update()
    {
        _canvas.SetStep(Step);
        _numbers.Text = _clip is null ? "" : string.Create(CultureInfo.InvariantCulture, $"frame {Step + 1}/{_clip.FrameCount}   {Time:0.00}/{_clip.Duration:0.00} s");
        Moved?.Invoke();
    }
}

/// <summary>The picture of <see cref="AnimationPreview"/>: one frame, as large as fits, and the names of its events.</summary>
public sealed class AnimationCanvas : Control
{
    private AnimationClip? _clip;
    private Bitmap? _bitmap;
    private AssetMeta? _meta;
    private int _step;

    public bool Ghost { get; set; }
    /// <summary>0 checkerboard, 1 black, 2 white.</summary>
    public int Backdrop { get; set; }

    public AnimationCanvas()
    {
        ClipToBounds = true;
        MinHeight = 120;
        AutomationProperties.SetName(this, "Animation preview");
    }

    public void Show(AnimationClip? clip, Bitmap? bitmap, AssetMeta? meta)
    {
        (_clip, _bitmap, _meta) = (clip, bitmap, meta);
        InvalidateVisual();
    }

    public void SetStep(int step)
    {
        if (_step == step) return;
        _step = step;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var all = new Rect(Bounds.Size);
        if (Backdrop == 0) GradientThumb.Checkerboard(ctx, all, 16); else ctx.FillRectangle(Backdrop == 1 ? Brushes.Black : Brushes.White, all);
        if (_clip is not { } clip || (uint)_step >= (uint)clip.FrameCount) return;
        var to = all.Deflate(12);
        if (to.Width < 1 || to.Height < 1) return;
        if (Ghost && clip.FrameCount > 1 && (_step > 0 || clip.Loop))
            SheetPictures.DrawCell(ctx, _bitmap, _meta, clip.Frames[(_step + clip.FrameCount - 1) % clip.FrameCount], to, 0.3);
        if (!SheetPictures.DrawCell(ctx, _bitmap, _meta, clip.Frames[_step], to)) Tag(_bitmap is null ? "The picture is missing" : "This frame is not in the picture", all.Top + 12);
        var events = string.Join(", ", clip.Events.Where(e => e.Frame == _step).Select(e => e.Name));
        if (events.Length > 0) Tag("⚑ " + events, all.Bottom - 34);

        void Tag(string text, double y)
        {
            var label = SheetPictures.Label(text, 13, Tokens.Text);
            var box = new Rect(all.Center.X - label.Width / 2 - 8, y, label.Width + 16, label.Height + 6);
            ctx.DrawRectangle(Tokens.Panel, new Pen(Tokens.Border, 1), box);
            ctx.DrawText(label, box.TopLeft + new Vector(8, 3));
        }
    }
}
