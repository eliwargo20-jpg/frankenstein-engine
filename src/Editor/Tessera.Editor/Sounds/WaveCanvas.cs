using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Audio;

namespace Tessera.Editor.Sounds;

/// <summary>Draws a sound as a wave. With <see cref="CanSelect"/>, dragging selects a part of it. Positions are frames.</summary>
public sealed class WaveCanvas : Control
{
    private static readonly IPen Wave = new Pen(Tokens.Text, 1), Middle = new Pen(Tokens.Border, 1), Head = new Pen(Tokens.Accent, 2),
        Edge = new Pen(Tokens.Accent, 1, new DashStyle([3, 3], 0));

    private AudioClipData? _clip;
    private (float Low, float High)[] _outline = [];
    private int _from, _to, _anchor = -1;
    private double? _head;

    public WaveCanvas()
    {
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Sound wave");
    }

    public bool CanSelect { get; init; }
    /// <summary>The selected part. Nothing is selected when both are the same.</summary>
    public (int From, int To) Selection => (_from, _to);
    /// <summary>The user selected something else by dragging.</summary>
    public event Action? SelectionChanged;

    public void Show(AudioClipData? clip)
    {
        _clip = clip;
        _outline = [];
        _head = null;
        Select(_from, _to);
    }

    public void Select(int from, int to)
    {
        int n = _clip?.Frames() ?? 0;
        _from = Math.Clamp(Math.Min(from, to), 0, n);
        _to = Math.Clamp(Math.Max(from, to), 0, n);
        InvalidateVisual();
    }

    /// <summary>Moves the line that shows what is heard now, in seconds. Null = nothing is playing.</summary>
    public void SetHead(double? seconds)
    {
        if (_head == seconds) return;
        _head = seconds;
        InvalidateVisual();
    }

    private double X(double frame) => _clip is { } c ? frame / c.Frames() * Bounds.Width : 0;
    private int FrameAt(double x) => _clip is { } c && Bounds.Width > 0 ? (int)Math.Round(Math.Clamp(x / Bounds.Width, 0, 1) * c.Frames()) : 0;

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, h = Bounds.Height, mid = Math.Floor(h / 2) + 0.5;
        g.FillRectangle(Tokens.Background, new Rect(Bounds.Size)); // also makes the whole area react to the mouse
        if (_clip is null || w < 1) return;
        if (_outline.Length != (int)w) _outline = SoundEdits.Outline(_clip, (int)w);
        if (_to > _from) g.FillRectangle(Tokens.Selected, new Rect(X(_from), 0, Math.Max(1, X(_to) - X(_from)), h));
        g.DrawLine(Middle, new Point(0, mid), new Point(w, mid));
        for (int x = 0; x < _outline.Length; x++)
            g.DrawLine(Wave, new Point(x + 0.5, mid - _outline[x].High * (h / 2 - 2) - 0.5), new Point(x + 0.5, mid - _outline[x].Low * (h / 2 - 2) + 0.5));
        if (_to > _from)
            foreach (var x in new[] { X(_from), X(_to) }) g.DrawLine(Edge, new Point(x, 0), new Point(x, h));
        if (_head is { } at) g.DrawLine(Head, new Point(X(at * _clip.SampleRate), 0), new Point(X(at * _clip.SampleRate), h));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!CanSelect || _clip is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _anchor = FrameAt(e.GetPosition(this).X);
        // Shift moves the nearer end of what is selected.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _to > _from) _anchor = _anchor - _from < _to - _anchor ? _to : _from;
        e.Pointer.Capture(this);
        Drag(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_anchor >= 0) Drag(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _anchor = -1;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _anchor = -1;
    }

    private void Drag(PointerEventArgs e)
    {
        Select(_anchor, FrameAt(e.GetPosition(this).X));
        SelectionChanged?.Invoke();
    }
}
