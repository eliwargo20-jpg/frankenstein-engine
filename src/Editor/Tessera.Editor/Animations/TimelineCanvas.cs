using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Editor.Effects;

namespace Tessera.Editor.Animations;

/// <summary>
/// The frames of a clip in the order they are shown; a wider frame is shown longer. Click to select (Ctrl and Shift select more), drag to
/// move, drag a right edge to change the time. Keys: Left and Right select, Delete removes, Space plays.
/// </summary>
public sealed class TimelineCanvas : Control, IOwnsKeys
{
    public const double FrameWidth = 64, MinWidthOf = 34, MaxWidthOf = 320, TimelineHeight = 104;
    private const double Edge = 5;
    private static readonly IPen Border = new Pen(Tokens.Border, 1), Selected = new Pen(Tokens.Accent, 2), Head = new Pen(Tokens.Accent, 1.5), Drop = new Pen(Tokens.Accent, 4);
    private static readonly Cursor Resize = new(StandardCursorType.SizeWestEast);

    private AnimationClip? _clip;
    private Bitmap? _bitmap;
    private AssetMeta? _meta;
    private readonly SortedSet<int> _selection = [];
    private int _anchor, _pressed = -1, _resizing = -1, _drop = -1;
    private bool _keepOthers, _dragging;
    private Point _start;
    private double _time;

    /// <summary>The selected frames, as positions in the clip.</summary>
    public IReadOnlyCollection<int> Selection => _selection;
    public event Action? SelectionChanged;
    /// <summary>Frames were dragged to before the frame at this position.</summary>
    public event Action<int>? MoveRequested;
    /// <summary>The right edge of a frame was dragged: (frame, seconds).</summary>
    public event Action<int, float>? SecondsRequested;
    public event Action? DeleteRequested;
    public event Action? PlayRequested;

    public TimelineCanvas()
    {
        Focusable = true;
        Height = TimelineHeight;
        AutomationProperties.SetName(this, "Timeline");
    }

    public void Show(AnimationClip? clip, Bitmap? bitmap, AssetMeta? meta)
    {
        (_clip, _bitmap, _meta) = (clip, bitmap, meta);
        if (_selection.RemoveWhere(i => i >= (clip?.FrameCount ?? 0)) > 0) SelectionChanged?.Invoke();
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Moves the line that shows which moment the preview is at.</summary>
    public void SetTime(double time)
    {
        if (_time == time) return;
        _time = time;
        InvalidateVisual();
    }

    public void Select(IEnumerable<int> frames)
    {
        _selection.Clear();
        foreach (var i in frames) if (i >= 0 && i < (_clip?.FrameCount ?? 0)) _selection.Add(i);
        _anchor = _selection.Count > 0 ? _selection.Max : 0;
        SelectionChanged?.Invoke();
        InvalidateVisual();
        if (_selection.Count > 0 && Bounds.Width > 0) this.BringIntoView(RectOf(_selection.Max).Inflate(20));
    }

    // ------------------------------------------------------------------------------------------------ places

    private double WidthOf(int i) => Math.Clamp(FrameWidth * _clip!.GetStepDuration(i) * _clip.Fps, MinWidthOf, MaxWidthOf);

    /// <summary>Where a frame is in this control.</summary>
    public Rect RectOf(int frame)
    {
        double x = 6;
        for (int i = 0; i < frame; i++) x += WidthOf(i);
        return new Rect(x, 6, WidthOf(frame), TimelineHeight - 12);
    }

    private double EndX => _clip is { FrameCount: > 0 } c ? RectOf(c.FrameCount - 1).Right : 6;

    protected override Size MeasureOverride(Size available) => new(EndX + 24, TimelineHeight);

    private int FrameAt(double x)
    {
        double at = 6;
        for (int i = 0; i < (_clip?.FrameCount ?? 0); i++) if (x < (at += WidthOf(i))) return x < 6 ? -1 : i;
        return -1;
    }

    private int EdgeAt(double x)
    {
        double at = 6;
        for (int i = 0; i < (_clip?.FrameCount ?? 0); i++) if (Math.Abs(x - (at += WidthOf(i))) <= Edge) return i;
        return -1;
    }

    // The gap between two frames that is nearest to x.
    private int GapAt(double x)
    {
        double at = 6;
        int count = _clip?.FrameCount ?? 0;
        for (int i = 0; i < count; i++)
        {
            var w = WidthOf(i);
            if (x < at + w / 2) return i;
            at += w;
        }
        return count;
    }

    // ------------------------------------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Tokens.BackgroundAlt, new Rect(Bounds.Size));
        if (_clip is not { } clip) return;
        double x = 6, head = 6, time = 0;
        for (int i = 0; i < clip.FrameCount; i++)
        {
            var r = new Rect(x, 6, WidthOf(i), TimelineHeight - 12);
            x = r.Right;
            var inner = r.Deflate(new Thickness(1, 0));
            bool selected = _selection.Contains(i);
            ctx.DrawRectangle(selected ? Tokens.Selected : Tokens.Elevated, selected ? Selected : Border, inner);
            using (ctx.PushClip(inner))
            {
                ctx.DrawText(SheetPictures.Label((i + 1).ToString(CultureInfo.InvariantCulture), 10, Tokens.Muted), inner.TopLeft + new Vector(4, 2));
                var picture = new Rect(inner.X + 3, inner.Y + 15, inner.Width - 6, 48);
                if (!SheetPictures.DrawCell(ctx, _bitmap, _meta, clip.Frames[i], picture))
                    ctx.DrawText(SheetPictures.Label("missing", 10, Tokens.Warning), picture.TopLeft + new Vector(0, 16));
                if (clip.Durations is not null)
                    ctx.DrawText(SheetPictures.Label(clip.GetStepDuration(i).ToString("0.###", CultureInfo.InvariantCulture) + " s", 10, Tokens.Muted), inner.TopLeft + new Vector(4, 64));
                var events = string.Join(", ", clip.Events.Where(e => e.Frame == i).Select(e => e.Name));
                if (events.Length > 0) ctx.DrawText(SheetPictures.Label("⚑ " + events, 10, Tokens.Text), inner.TopLeft + new Vector(4, 77));
            }
            var seconds = clip.GetStepDuration(i);
            if (_time >= time) head = r.X + (seconds > 0 ? Math.Min(1, (_time - time) / seconds) : 0) * r.Width;
            time += seconds;
        }
        if (clip.FrameCount > 0)
        {
            ctx.DrawLine(Head, new Point(head, 2), new Point(head, TimelineHeight - 2));
            var top = new StreamGeometry();
            using (var g = top.Open()) { g.BeginFigure(new Point(head - 5, 0), true); g.LineTo(new Point(head + 5, 0)); g.LineTo(new Point(head, 7)); g.EndFigure(true); }
            ctx.DrawGeometry(Tokens.Accent, null, top);
        }
        if (_drop >= 0)
        {
            double at = _drop < clip.FrameCount ? RectOf(_drop).X : EndX;
            ctx.DrawLine(Drop, new Point(at, 2), new Point(at, TimelineHeight - 2));
        }
    }

    // ------------------------------------------------------------------------------------------------ mouse and keys

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _clip is null) return;
        _start = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
        if (EdgeAt(_start.X) is >= 0 and var edge) { _resizing = edge; return; }
        int i = FrameAt(_start.X);
        if (i < 0) return;
        _pressed = i;
        _keepOthers = false;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Extend(i);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (!_selection.Remove(i)) _selection.Add(i);
            _anchor = i;
            Notify();
        }
        else if (_selection.Contains(i)) _keepOthers = true; // this may start a drag of all of them; a plain click selects one on release
        else Choose(i);
    }

    private void Choose(int i)
    {
        _selection.Clear();
        _selection.Add(_anchor = i);
        Notify();
    }

    private void Extend(int to)
    {
        _selection.Clear();
        for (int i = Math.Min(_anchor, to); i <= Math.Max(_anchor, to); i++) _selection.Add(i);
        Notify();
    }

    private void Notify()
    {
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_resizing >= 0 && _clip is not null)
        {
            var width = Math.Clamp(at.X - RectOf(_resizing).X, 4, MaxWidthOf);
            // Whole hundredths of a second, so that times stay easy to read.
            SecondsRequested?.Invoke(_resizing, (float)Math.Max(0.01, Math.Round(width / FrameWidth / _clip.Fps, 2)));
        }
        else if (_pressed >= 0 && _selection.Count > 0 && (_dragging || Math.Abs(at.X - _start.X) > 6))
        {
            _dragging = true;
            _drop = GapAt(at.X);
            InvalidateVisual();
        }
        else Cursor = EdgeAt(at.X) >= 0 ? Resize : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        int drop = _drop, pressed = _pressed;
        bool click = _keepOthers && !_dragging;
        Stop();
        e.Pointer.Capture(null);
        if (drop >= 0) MoveRequested?.Invoke(drop);
        else if (click) Choose(pressed);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); Stop(); }

    private void Stop()
    {
        (_pressed, _resizing, _drop, _dragging, _keepOthers) = (-1, -1, -1, false, false);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_clip is not { FrameCount: > 0 } clip) return;
        bool shift = e.KeyModifiers == KeyModifiers.Shift;
        int last = clip.FrameCount - 1, current = _selection.Count == 0 ? -1 : _anchor == _selection.Min ? _selection.Max : _selection.Min;
        void Go(int to)
        {
            to = Math.Clamp(to, 0, last);
            if (shift && current >= 0) Extend(to); else Choose(to);
            this.BringIntoView(RectOf(to).Inflate(20));
        }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.A) { _anchor = 0; Extend(last); }
        else if (e.KeyModifiers != KeyModifiers.None && !shift) return;
        else if (e.Key == Key.Left) Go(current - 1);
        else if (e.Key == Key.Right) Go(current + 1);
        else if (e.Key == Key.Home) Go(0);
        else if (e.Key == Key.End) Go(last);
        else if (e.Key is Key.Delete or Key.Back) DeleteRequested?.Invoke();
        else if (e.Key == Key.Space) PlayRequested?.Invoke();
        else return;
        e.Handled = true;
    }
}
