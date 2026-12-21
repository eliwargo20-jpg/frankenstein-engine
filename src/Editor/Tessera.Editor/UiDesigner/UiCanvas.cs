using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Editor.Hierarchy;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.SceneEditor;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.UI;
using AvColor = Avalonia.Media.Color;
using AvPoint = Avalonia.Point;

namespace Tessera.Editor.UiDesigner;

/// <summary>
/// The game screen in the UI Designer. Drag elements to move them and the squares around the selected one to resize it. Edges and
/// middles snap to those of other elements and of the screen. Arrow keys move in small steps, the wheel zooms, middle drag or
/// Space+drag moves the view. It edits the scene through the <see cref="EditorSession"/>, like every other view.
/// </summary>
public sealed class UiCanvas : Control
{
    public const string DragFormat = "frankenstein/screen-element";
    private const double SnapPixels = 7, HandleSize = 9, Edge = 28;

    private enum Drag { None, Pan, Move, Resize }

    private readonly RenderQueue2D _queue = new();
    private readonly SpritePainter _painter = new();
    private EditorSession? _session;
    private float? _aspect;
    private double _zoom = 1;
    private Vector2 _pan;
    private bool _spaceDown;
    private Drag _drag;
    private AvPoint _press;
    private bool _moved;
    private (int X, int Y) _handle;
    private List<(UiElement Element, UiRect Rect, Vector3 Position, Vector2 Size)> _items = [];
    private (GameObject Object, bool Toggle)? _clicked;
    private float? _guideX, _guideY;
    private string? _drawError;
    private StandardCursorType _cursor = StandardCursorType.Arrow;

    private static readonly IPen ScreenPen = new Pen(Tokens.Border, 1);
    private static readonly IPen EdgePen = new Pen(Tokens.Background, 4);
    private static readonly IPen SelectedPen = new Pen(Tokens.Accent, 2);
    private static readonly IPen HiddenPen = new Pen(Tokens.Accent, 1.5, new DashStyle([4, 3], 0));
    private static readonly IPen OutsidePen = new Pen(Tokens.Muted, 1, new DashStyle([2, 3], 0));
    private static readonly IPen GuidePen = new Pen(Tokens.Accent, 1);
    private static readonly IPen AnchorPen = new Pen(Tokens.Muted, 1, new DashStyle([3, 3], 0));

    public UiCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = _session is not null && e.Data.Contains(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.Data.Get(DragFormat) is not ObjectTemplate template) return;
            Add(template, ToScreen(e.GetPosition(this)));
            Focus();
        });
    }

    /// <summary>Snap to edges, middles and a fine grid. Holding Ctrl does the opposite.</summary>
    public bool Snap { get; set; } = true;

    private bool _showGame = true;
    /// <summary>Show the game world behind the elements.</summary>
    public bool ShowGame { get => _showGame; set { _showGame = value; InvalidateVisual(); } }

    /// <summary>Shape of the previewed screen (width / height), or null for that of the game window.</summary>
    public float? PreviewAspect { get => _aspect; set { _aspect = value; Fit(); } }

    public float Aspect => _aspect ?? (_session?.Project.Settings.Window is { Width: > 0, Height: > 0 } w ? (float)w.Width / w.Height : 16f / 9);

    public UiLayout? Layout => _session is null ? null : UiLayout.Compute(_session.Scene, Aspect);

    public void Attach(EditorSession? session)
    {
        if (_session is not null)
        {
            _session.ObjectChanged -= OnChanged;
            _session.SelectionChanged -= OnSelection;
            _session.SceneStructureChanged -= InvalidateVisual;
        }
        _session = session;
        _drag = Drag.None;
        _items = [];
        _painter.Clear();
        if (session is not null)
        {
            session.ObjectChanged += OnChanged;
            session.SelectionChanged += OnSelection;
            session.SceneStructureChanged += InvalidateVisual;
        }
        Fit();
    }

    private void OnChanged(GameObject? _, ChangeSource __) => InvalidateVisual();
    private void OnSelection(GameObject? _) => InvalidateVisual();

    public void ReloadTextures()
    {
        _painter.Clear();
        InvalidateVisual();
    }

    /// <summary>Shows the whole screen.</summary>
    public void Fit()
    {
        (_zoom, _pan) = (1, Vector2.Zero);
        InvalidateVisual();
    }

    // ------------------------------------------------------------------------------------------------ places

    /// <summary>View pixels per screen unit.</summary>
    private double Unit => Math.Max(1, Math.Min((Bounds.Width - 2 * Edge) / (RenderQueue2D.ScreenHeight * Aspect), (Bounds.Height - 2 * Edge) / RenderQueue2D.ScreenHeight)) * _zoom;

    public AvPoint ToView(Vector2 p) => new(Bounds.Width / 2 + (p.X - _pan.X) * Unit, Bounds.Height / 2 - (p.Y - _pan.Y) * Unit);
    public Vector2 ToScreen(AvPoint p) => new((float)((p.X - Bounds.Width / 2) / Unit) + _pan.X, (float)((Bounds.Height / 2 - p.Y) / Unit) + _pan.Y);
    private Rect ToView(UiRect r) => new(ToView(new Vector2(r.Min.X, r.Max.Y)), ToView(new Vector2(r.Max.X, r.Min.Y)));

    /// <summary>The selected screen elements without those inside another selected one.</summary>
    public IReadOnlyList<UiElement> SelectedElements => _session is null ? [] : _session.SelectionRoots().Select(o => o.GetComponent<UiElement>()).OfType<UiElement>().ToList();

    // ------------------------------------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        // An exception must not leave this method: it would close the editor.
        try
        {
            Draw(ctx);
            _drawError = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_drawError != ex.Message) Debugging.Log.Error("ui", $"The screen could not be drawn completely: {ex.Message}");
            _drawError = ex.Message;
            ctx.DrawText(Text("Something on this screen could not be drawn. See the Console.", Tokens.Muted), new AvPoint(8, 8));
        }
    }

    private void Draw(DrawingContext ctx)
    {
        ctx.FillRectangle(Tokens.BackgroundAlt, new Rect(Bounds.Size));
        if (_session is not { } session) return;
        var scene = session.Scene;
        bool flat = scene.Dimension == SceneDimension.TwoD;
        _queue.Assets = session.Project.Assets;
        _queue.Aspect = Aspect;
        _queue.ScreenInWorld = flat;
        _queue.Build(scene);
        var layout = _queue.Ui(scene);
        var screen = ToView(layout.Screen);

        var background = _showGame ? CameraMath.FindMainCamera(scene)?.BackgroundColor : null;
        ctx.FillRectangle(background is { } bg ? new SolidColorBrush(AvColor.FromRgb(bg.R8, bg.G8, bg.B8)) : Tokens.Background, screen);
        // In a 2D scene the queue is in world units; go back to the screen from there, so both the world and the elements are in place.
        var back = flat && Matrix4x4.Invert(_queue.ScreenPlacement(new Vector2(0.5f)), out var m) ? m : Matrix4x4.Identity;
        bool turned = Math.Abs(back.M12) > 1e-4f;
        var sprites = _queue.Sprites.Where(d => d.Screen || (_showGame && flat && !(d.Batched && turned))).ToList();
        using (ctx.PushClip(screen))
            _painter.Draw(ctx, sprites, p => ToView(Vector2.Transform(p, back)), Unit * new Vector2(back.M11, back.M12).Length(), Bounds.Size, session.Project);
        ctx.DrawRectangle(null, ScreenPen, screen.Inflate(1));

        foreach (var p in layout.All)
            if (p.Visible && (p.Rect.Min.X < layout.Screen.Min.X - 0.01f || p.Rect.Min.Y < layout.Screen.Min.Y - 0.01f || p.Rect.Max.X > layout.Screen.Max.X + 0.01f || p.Rect.Max.Y > layout.Screen.Max.Y + 0.01f))
                ctx.DrawRectangle(null, OutsidePen, ToView(p.Rect)); // sticks out of the screen
        if (layout.All.Count == 0)
        {
            var hint = Text("Drag a button, text or bar from the left onto the screen.", Tokens.Text, 13);
            var at = new AvPoint(screen.Center.X - hint.Width / 2, screen.Center.Y - hint.Height / 2);
            ctx.FillRectangle(Tokens.Tint(Tokens.BackgroundHex, 0.75), new Rect(at, new Size(hint.Width, hint.Height)).Inflate(8));
            ctx.DrawText(hint, at);
        }
        DrawSelection(ctx, layout);
        if (_guideX is { } gx) ctx.DrawLine(GuidePen, ToView(new Vector2(gx, layout.Screen.Min.Y)), ToView(new Vector2(gx, layout.Screen.Max.Y)));
        if (_guideY is { } gy) ctx.DrawLine(GuidePen, ToView(new Vector2(layout.Screen.Min.X, gy)), ToView(new Vector2(layout.Screen.Max.X, gy)));
    }

    private void DrawSelection(DrawingContext ctx, UiLayout layout)
    {
        var selected = _session!.Selection.Select(o => layout.Find(o)).OfType<UiPlaced>().ToList();
        foreach (var p in selected)
        {
            var r = ToView(p.Rect);
            ctx.DrawRectangle(null, EdgePen, r);
            ctx.DrawRectangle(null, p.Visible ? SelectedPen : HiddenPen, r);
        }
        if (selected is not [var one]) return;
        // Where it is attached: that distance stays the same on every screen.
        var at = UiEdits.AttachedAt(one.Element, one.Element.Anchor);
        var pin = ToView(UiEdits.Container(layout, one).At(at));
        var own = ToView(one.Rect.At(at));
        if (Math.Abs(pin.X - own.X) + Math.Abs(pin.Y - own.Y) > 2) ctx.DrawLine(AnchorPen, pin, own);
        ctx.DrawEllipse(Tokens.Accent, new Pen(Tokens.Background, 1.5), pin, 4.5, 4.5);
        foreach (var (_, box) in Handles(one)) ctx.DrawRectangle(Tokens.Accent, new Pen(Tokens.Background, 1.5), box);
        var rect = ToView(one.Rect);
        var size = one.Rect.Size;
        var label = Text(string.Create(CultureInfo.InvariantCulture, $"{one.Element.GameObject!.Name}  {size.X:0.##} x {size.Y:0.##}{(one.Visible ? "" : "  (hidden)")}"), Tokens.Text);
        double y = rect.Y - label.Height - 8;
        if (y < 2) y = Math.Min(rect.Bottom + 8, Bounds.Height - label.Height - 2);
        var place = new AvPoint(Math.Clamp(rect.X, 4, Math.Max(4, Bounds.Width - label.Width - 4)), y);
        ctx.FillRectangle(Tokens.Tint(Tokens.BackgroundHex, 0.8), new Rect(place, new Size(label.Width, label.Height)).Inflate(3));
        ctx.DrawText(label, place);
    }

    private static FormattedText Text(string s, IBrush brush, double size = 11) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);

    /// <summary>The squares to resize with. Stretched directions have none: there the size comes from the screen.</summary>
    private IEnumerable<((int X, int Y) Side, Rect Box)> Handles(UiPlaced p)
    {
        var r = ToView(p.Rect);
        for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if ((x == 0 && y == 0) || (x != 0 && UiEdits.StretchesX(p.Element)) || (y != 0 && UiEdits.StretchesY(p.Element))) continue;
                if ((x == 0 && r.Width < 3 * HandleSize) || (y == 0 && r.Height < 3 * HandleSize)) continue; // no room between the corners
                var c = new AvPoint(r.Center.X + x * r.Width / 2, r.Center.Y - y * r.Height / 2);
                yield return ((x, y), new Rect(c.X - HandleSize / 2, c.Y - HandleSize / 2, HandleSize, HandleSize));
            }
    }

    private (int X, int Y)? HandleAt(UiLayout layout, AvPoint at)
    {
        if (_session?.Selection.Count != 1 || layout.Find(_session.Selected) is not { } p) return null;
        foreach (var (side, box) in Handles(p)) if (box.Inflate(3).Contains(at)) return side;
        return null;
    }

    /// <summary>The front element at a point of the screen that can be seen. Clicks go through see-through panels, as in the game.</summary>
    private static UiPlaced? HitTest(UiLayout layout, Vector2 at) => layout.All.LastOrDefault(p => p.Visible && IsSeen(p.Element) && p.Rect.Contains(at));

    private static bool IsSeen(UiElement e) => e is not UiPanel || e.CatchesPointer;

    // ------------------------------------------------------------------------------------------------ adding

    /// <summary>Adds an element with its middle at a point, inside the panel that is there. Without a point: in its usual place, or in the selected panel.</summary>
    public GameObject? Add(ObjectTemplate template, Vector2? at = null)
    {
        if (_session is null || Layout is not { } layout) return null;
        var parent = at is { } p ? layout.All.LastOrDefault(x => x.Visible && x.Element is UiPanel && x.Rect.Contains(p) && (IsSeen(x.Element) || x.Element.GameObject == _session.Selected)) : layout.Find(_session.Selected);
        while (parent is not null && parent.Element is not UiPanel) parent = parent.Parent;
        return UiEdits.Create(_session, template, parent, layout.Screen, at);
    }

    // ------------------------------------------------------------------------------------------------ mouse

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_session is null || Layout is not { } layout || _drag != Drag.None) return;
        var point = e.GetCurrentPoint(this);
        _press = point.Position;
        _moved = false;
        _clicked = null;
        if (point.Properties.IsMiddleButtonPressed || (point.Properties.IsLeftButtonPressed && _spaceDown))
        {
            _drag = Drag.Pan;
            e.Pointer.Capture(this);
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        if (HandleAt(layout, _press) is { } handle)
        {
            (_drag, _handle) = (Drag.Resize, handle);
            Remember(layout);
            return;
        }
        var at = ToScreen(_press);
        bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var hit = HitTest(layout, at)?.Element.GameObject;
        bool onSelected = _session.Selection.Any(o => layout.Find(o) is { } p && IsSeen(p.Element) && p.Rect.Contains(at));
        if (hit is null && !onSelected) { if (!extend) _session.Select((GameObject?)null); return; }
        // A press on what is selected may become a drag, even when something else covers it; a click then selects the front one.
        if (onSelected && hit is not null) _clicked = (hit, extend);
        else if (hit is not null) _session.Select(extend ? [.. _session.Selection, hit] : [hit]);
        _drag = Drag.Move;
        Remember(layout);
    }

    private void Remember(UiLayout layout) =>
        _items = SelectedElements.Where(x => layout.Find(x) is not null).Select(x => (x, layout.Find(x)!.Rect, x.GameObject!.Transform!.Position, x.Size)).ToList();

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_session is null) return;
        var at = e.GetPosition(this);
        if (_drag == Drag.None) { SetCursor(at); return; }
        if (_drag == Drag.Pan)
        {
            _pan -= new Vector2((float)((at.X - _press.X) / Unit), (float)(-(at.Y - _press.Y) / Unit));
            _press = at;
            InvalidateVisual();
            return;
        }
        if (_items.Count == 0) return;
        if (!_moved)
        {
            if (Math.Abs(at.X - _press.X) + Math.Abs(at.Y - _press.Y) < 4) return;
            _moved = true;
            var title = _items.Count == 1 ? _items[0].Element.GameObject!.Name : $"{_items.Count} elements";
            _session.BeginBatch($"{(_drag == Drag.Resize ? "Resize" : "Move")} {title}", ChangeSource.Viewport);
        }
        // Undo or another edit replaced the objects: this drag is over.
        if (!_session.InBatch || _items.Any(i => i.Element.GameObject?.Scene != _session.Scene)) { EndDrag(); return; }
        var delta = ToScreen(at) - ToScreen(_press);
        bool snap = Snap != e.KeyModifiers.HasFlag(KeyModifiers.Control), keep = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _session.ApplyInBatch(() =>
        {
            foreach (var (x, _, position, size) in _items) (x.GameObject!.Transform!.Position, x.Size) = (position, size); // every step starts from the beginning
            if (_drag == Drag.Move) MoveItems(delta, snap); else ResizeItem(delta, snap, keep);
        });
    }

    private void MoveItems(Vector2 delta, bool snap)
    {
        var all = new UiRect(new Vector2(_items.Min(i => i.Rect.Min.X), _items.Min(i => i.Rect.Min.Y)), new Vector2(_items.Max(i => i.Rect.Max.X), _items.Max(i => i.Rect.Max.Y)));
        (_guideX, _guideY) = (null, null);
        if (snap)
        {
            var (xs, ys) = Lines();
            delta.X = SnapEdges(delta.X, xs, [all.Min.X, (all.Min.X + all.Max.X) / 2, all.Max.X], ref _guideX);
            delta.Y = SnapEdges(delta.Y, ys, [all.Min.Y, (all.Min.Y + all.Max.Y) / 2, all.Max.Y], ref _guideY);
        }
        foreach (var (x, rect, _, _) in _items) UiEdits.Place(x, rect, new UiRect(rect.Min + delta, rect.Max + delta));
    }

    private void ResizeItem(Vector2 delta, bool snap, bool keepShape)
    {
        var (e, rect, _, _) = _items[0];
        var (min, max) = (rect.Min, rect.Max);
        (_guideX, _guideY) = (null, null);
        var (xs, ys) = snap ? Lines() : ([], []);
        if (_handle.X != 0 && snap) delta.X = SnapEdges(delta.X, xs, [_handle.X < 0 ? min.X : max.X], ref _guideX);
        if (_handle.Y != 0 && snap) delta.Y = SnapEdges(delta.Y, ys, [_handle.Y < 0 ? min.Y : max.Y], ref _guideY);
        if (keepShape && _handle is { X: not 0, Y: not 0 } && rect.Size is { X: > 0, Y: > 0 })
        {
            // The direction that was dragged further decides.
            float grow = MathF.Max((rect.Size.X + delta.X * _handle.X) / rect.Size.X, (rect.Size.Y + delta.Y * _handle.Y) / rect.Size.Y);
            grow = MathF.Max(grow, UiEdits.Smallest / MathF.Min(rect.Size.X, rect.Size.Y));
            delta = rect.Size * (grow - 1) * new Vector2(_handle.X, _handle.Y);
            (_guideX, _guideY) = (null, null);
        }
        if (_handle.X < 0) min.X = MathF.Min(min.X + delta.X, max.X - UiEdits.Smallest);
        if (_handle.X > 0) max.X = MathF.Max(max.X + delta.X, min.X + UiEdits.Smallest);
        if (_handle.Y < 0) min.Y = MathF.Min(min.Y + delta.Y, max.Y - UiEdits.Smallest);
        if (_handle.Y > 0) max.Y = MathF.Max(max.Y + delta.Y, min.Y + UiEdits.Smallest);
        UiEdits.Place(e, rect, new UiRect(min, max));
    }

    /// <summary>Edges and middles to snap to: those of the container and of visible elements that aren't being dragged.</summary>
    private (List<float> X, List<float> Y) Lines()
    {
        List<float> xs = [], ys = [];
        var layout = Layout!;
        void AddLines(UiRect r)
        {
            xs.AddRange([r.Min.X, (r.Min.X + r.Max.X) / 2, r.Max.X]);
            ys.AddRange([r.Min.Y, (r.Min.Y + r.Max.Y) / 2, r.Max.Y]);
        }
        AddLines(layout.Screen);
        var dragged = _items.Select(i => i.Element).ToHashSet<UiElement>(ReferenceEqualityComparer.Instance);
        foreach (var p in layout.All)
        {
            bool moves = false;
            for (var q = p; q is not null && !moves; q = q.Parent) moves = dragged.Contains(q.Element);
            if (!moves && p.Visible) AddLines(p.Rect);
        }
        return (xs, ys);
    }

    /// <summary>The movement that puts one of the edges on a line close to it, else on a fine grid.</summary>
    private float SnapEdges(float delta, List<float> lines, float[] edges, ref float? guide)
    {
        float best = (float)(SnapPixels / Unit), result = MathF.Round((edges[0] + delta) * 20) / 20 - edges[0];
        foreach (var edge in edges)
            foreach (var line in lines)
                if (MathF.Abs(edge + delta - line) is var d && d < best) (best, result, guide) = (d, line - edge, line);
        return result;
    }

    private void SetCursor(AvPoint at)
    {
        var layout = Layout;
        var type = layout is null ? StandardCursorType.Arrow : HandleAt(layout, at) switch
        {
            (0, _) => StandardCursorType.SizeNorthSouth,
            (_, 0) => StandardCursorType.SizeWestEast,
            (1, 1) or (-1, -1) => StandardCursorType.TopRightCorner,
            (_, _) => StandardCursorType.TopLeftCorner,
            null => HitTest(layout, ToScreen(at)) is not null ? StandardCursorType.SizeAll : StandardCursorType.Arrow,
        };
        if (type == _cursor) return;
        Cursor = new Cursor(_cursor = type);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var clicked = _moved ? null : _clicked;
        EndDrag();
        if (clicked is { } c && _session is not null && c.Object.Scene == _session.Scene)
        {
            if (c.Toggle) _session.ToggleSelected(c.Object); else _session.Select(c.Object);
        }
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    private void EndDrag()
    {
        bool edited = _moved && _drag is Drag.Move or Drag.Resize;
        (_drag, _moved, _clicked, _items, _guideX, _guideY) = (Drag.None, false, null, [], null, null);
        if (edited) _session?.EndBatch(); // the whole drag is one undo step
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var at = e.GetPosition(this);
        var before = ToScreen(at);
        _zoom = Math.Clamp(_zoom * Math.Pow(1.15, e.Delta.Y), 0.25, 20);
        _pan += before - ToScreen(at); // zoom around the mouse
        InvalidateVisual();
        e.Handled = true;
    }

    // ------------------------------------------------------------------------------------------------ keys

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.Key switch { Key.Left => new Vector2(-1, 0), Key.Right => new Vector2(1, 0), Key.Up => new Vector2(0, 1), Key.Down => new Vector2(0, -1), _ => Vector2.Zero };
        if (step != Vector2.Zero && _drag == Drag.None) Nudge(step * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.5f : 0.05f));
        else if (e.Key == Key.Space) _spaceDown = true;
        else if (e.Key is Key.Home or Key.F) Fit();
        else if (e.Key == Key.Escape && _drag is Drag.Move or Drag.Resize) { if (_moved) _session?.CancelBatch(); EndDrag(); }
        else return;
        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) _spaceDown = false;
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _spaceDown = false;
    }

    /// <summary>Moves the selected elements a little.</summary>
    public void Nudge(Vector2 by)
    {
        if (_session is null || Layout is not { } layout || SelectedElements is not { Count: > 0 } elements) return;
        _session.Execute(elements.Count == 1 ? $"Move {elements[0].GameObject!.Name}" : $"Move {elements.Count} elements", () =>
        {
            foreach (var x in elements)
                if (layout.Find(x) is { } p) UiEdits.Place(x, p.Rect, new UiRect(p.Rect.Min + by, p.Rect.Max + by));
        }, ChangeSource.Viewport, coalesceKey: "ui-nudge:" + string.Join(',', elements.Select(x => x.GameObject!.Id)));
    }
}
