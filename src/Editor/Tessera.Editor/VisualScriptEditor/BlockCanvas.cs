using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tessera.VisualScripting;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>
/// The block programming canvas. Blocks are dragged from the palette or the canvas, snap under statements and into C-block
/// slots, value blocks drop into input slots, and dragging a statement takes the blocks below it with it (like Scratch).
/// Only stacks inside the visible area are painted, so large scripts stay responsive.
/// </summary>
public sealed class BlockCanvas : Control
{
    private enum DragKind { None, Pending, Pan, Chain, Value, Stack, Comment }

    private readonly List<LStack> _stacks = new();
    private BlockScriptDocument? _doc;
    private Vector _pan = new(-20, -20);
    private double _zoom = 1;
    private DragKind _drag;
    private Point _pressScreen, _lastScreen;
    private (LNode? Node, LInput? Field, LStack? Stack, BlockComment? Comment) _pressHit;
    private List<BlockNode>? _chain;
    private BlockNode? _value;
    private LStack? _movingStack;
    private BlockComment? _movingComment;
    private Point _grabOffset; // canvas units from payload top-left to the pointer
    private Point _pointerWorld;
    private (List<BlockNode> List, int Index, Point At)? _snapStatement;
    private LInput? _snapInput;
    private Dictionary<BlockNode, string> _errors = new();
    private bool _paletteDrag;

    private static readonly IBrush Background = Tokens.Background;
    private static readonly IPen GridPen = new Pen(Tokens.Panel, 1);
    private static readonly IBrush NoteBrush = Tokens.Warning;
    private static readonly IBrush NoteText = Tokens.OnAccent;

    public BlockCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public BlockLayout Layout { get; } = new();
    public BlockScriptDocument? Document => _doc;
    public LNode? Selected { get; private set; }

    /// <summary>Called before a change (snapshot for undo) and after it (description); set by the workspace.</summary>
    public Action? BeforeChange { get; set; }
    public Action<string>? AfterChange { get; set; }
    /// <summary>Asks the workspace to edit a literal field: (input, screen rectangle).</summary>
    public event Action<LInput, Rect>? EditFieldRequested;
    /// <summary>Asks the workspace to offer things of the project for a field, such as animations: (input, screen rectangle).</summary>
    public event Action<LInput, Rect>? SuggestionsRequested;
    /// <summary>Asks the workspace to show a choice menu for a field: (input, options, screen point).</summary>
    public event Action<LInput, IReadOnlyList<string>, Point>? ChoiceRequested;
    /// <summary>Right-click on a block or empty canvas: (node or null, stack or null, world point, screen point).</summary>
    public event Action<LNode?, LStack?, Point, Point>? ContextRequested;
    public event Action<LNode?>? SelectionChanged;

    public double Zoom => _zoom;

    // ================================================================================================ document

    public void SetDocument(BlockScriptDocument? doc)
    {
        _doc = doc;
        Layout.Document = doc;
        Selected = null;
        Relayout();
    }

    /// <summary>True for blocks with a breakpoint (a red dot is drawn next to them). Set by the workspace.</summary>
    public Func<BlockNode, bool>? IsBreakpoint { get; set; }

    /// <summary>What the running game reports for this script, drawn over the blocks; null when no game runs.</summary>
    public BlockDebugOverlay? DebugOverlay
    {
        get => _debug;
        set { _debug = value; InvalidateVisual(); }
    }
    private BlockDebugOverlay? _debug;

    public void SetErrors(Dictionary<BlockNode, string> errors)
    {
        _errors = errors;
        InvalidateVisual();
    }

    public void Relayout()
    {
        _stacks.Clear();
        if (_doc is not null)
        {
            foreach (var f in _doc.Functions) _stacks.Add(Layout.LayoutFunction(f));
            foreach (var s in _doc.Scripts) _stacks.Add(Layout.LayoutStack(s));
            if (Selected?.Node is { } sel) Selected = FindLayout(sel);
        }
        InvalidateVisual();
    }

    public IEnumerable<LStack> Stacks => _stacks;

    /// <summary>Blocks are being moved, so the program is incomplete until they are dropped.</summary>
    public bool IsDragging => _drag != DragKind.None;

    /// <summary>Where a block is in this control: the block itself, or one of its slots.</summary>
    public Rect? PlaceOf(BlockNode node, string? slot = null)
    {
        if (FindLayout(node) is not { } l) return null;
        if (slot is null) return OnScreen(l.Branches.Count > 0 ? l.Bounds.WithHeight(l.HeaderHeight) : l.Bounds);
        return l.Items.FirstOrDefault(i => i.Input?.Name == slot)?.Input is { } input ? OnScreen(input.Child?.Bounds ?? input.Bounds) : null;
    }

    /// <summary>Where a block dropped inside a branch ("body", "then"), or below the block when no branch is named, would go.</summary>
    public Rect? DropPlaceOf(BlockNode node, string? branch = null)
    {
        if (FindLayout(node) is not { } l) return null;
        if (branch is null) return OnScreen(new Rect(l.Bounds.X, l.Bounds.Bottom - 3, Math.Max(l.Bounds.Width, 90), 12));
        if (l.Branches.FirstOrDefault(b => b.Name == branch) is not { } into) return null;
        var top = into.Blocks.Count > 0 ? into.Blocks[^1].Bounds.Bottom - 3 : into.SlotTop.Y;
        return OnScreen(new Rect(into.SlotTop.X, top, 90, into.Blocks.Count > 0 ? 12 : BlockLayout.EmptyBranch));
    }

    private Rect OnScreen(Rect world) => new(ToScreen(world.TopLeft), ToScreen(world.BottomRight));

    private LNode? FindLayout(BlockNode node)
    {
        foreach (var s in _stacks)
        {
            if (s.Header?.Node == node) return s.Header;
            foreach (var b in s.Blocks) if (Find(b, node) is { } f) return f;
        }
        return null;

        static LNode? Find(LNode l, BlockNode node)
        {
            if (l.Node == node) return l;
            foreach (var item in l.Items) if (item.Input?.Child is { } c && Find(c, node) is { } f) return f;
            foreach (var br in l.Branches) foreach (var b in br.Blocks) if (Find(b, node) is { } f) return f;
            return null;
        }
    }

    /// <summary>Selects a block and scrolls it into view.</summary>
    public void Reveal(BlockNode node)
    {
        var l = FindLayout(node);
        if (l is null) return;
        Select(l);
        var b = l.Bounds;
        var view = VisibleWorld();
        if (!view.Contains(b.TopLeft)) _pan = new Vector(b.X - 40, b.Y - 40);
        InvalidateVisual();
    }

    private void Select(LNode? l)
    {
        Selected = l;
        SelectionChanged?.Invoke(l);
        InvalidateVisual();
    }

    // ================================================================================================ coordinates

    private Point ToWorld(Point screen) => new(screen.X / _zoom + _pan.X, screen.Y / _zoom + _pan.Y);
    private Point ToScreen(Point world) => new((world.X - _pan.X) * _zoom, (world.Y - _pan.Y) * _zoom);
    private Rect VisibleWorld() => new(ToWorld(default), ToWorld(new Point(Bounds.Width, Bounds.Height)));

    /// <summary>A free spot to the right of everything, for new scripts.</summary>
    public Point FreeSpot()
    {
        var view = VisibleWorld();
        return new Point(view.X + 40, view.Y + 40);
    }

    // ================================================================================================ rendering

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Background, new Rect(Bounds.Size));
        // dotted grid
        double step = 24 * _zoom;
        if (step >= 8)
        {
            double ox = -(_pan.X * _zoom) % step, oy = -(_pan.Y * _zoom) % step;
            for (double x = ox; x < Bounds.Width; x += step) ctx.DrawLine(GridPen, new Point(x, 0), new Point(x, Bounds.Height));
            for (double y = oy; y < Bounds.Height; y += step) ctx.DrawLine(GridPen, new Point(0, y), new Point(Bounds.Width, y));
        }
        if (_doc is null)
        {
            var hint = Text("Create or open a block script to start (toolbar above).", 13, Tokens.Muted);
            var size = Math.Min(140, Bounds.Height - 80);
            var top = (Bounds.Height - Math.Max(size, 0) - 30) / 2;
            if (size >= 40)
                using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                using (ctx.PushOpacity(0.5))
                    ctx.DrawImage(Logo.Picture, new Rect((Bounds.Width - size) / 2, top, size, size));
            ctx.DrawText(hint, new Point(Math.Max(8, (Bounds.Width - hint.Width) / 2), top + Math.Max(size, 0) + 12));
            return;
        }

        var view = VisibleWorld();
        using (ctx.PushTransform(Matrix.CreateTranslation(-_pan.X, -_pan.Y) * Matrix.CreateScale(_zoom, _zoom)))
        {
            foreach (var c in _doc.Comments) PaintNote(ctx, c.Text, new Point(c.Position.X, c.Position.Y), 180);
            foreach (var s in _stacks)
            {
                if (ReferenceEquals(s, _movingStack)) continue;
                if (!s.Bounds.Inflate(40).Intersects(view)) continue; // virtualization: skip off-screen stacks
                PaintStack(ctx, s);
            }
            // Snap indicators
            if (_snapStatement is { } t)
                ctx.DrawRectangle(Brushes.White, null, new Rect(t.At.X, t.At.Y - 2, 60, 4), 2, 2);
            if (_snapInput is { } si)
                ctx.DrawRectangle(null, new Pen(Brushes.White, 2), si.Bounds.Inflate(2), 6, 6);
            PaintDragGhost(ctx);
        }

        var zoomText = Text($"{_zoom * 100:F0}%  ·  wheel: scroll · Ctrl+wheel: zoom · drag empty space: pan", 11, Tokens.Muted);
        ctx.FillRectangle(Background, new Rect(0, Bounds.Height - 22, zoomText.Width + 16, 22)); // readable over blocks
        ctx.DrawText(zoomText, new Point(8, Bounds.Height - 18));
    }

    private void PaintStack(DrawingContext ctx, LStack s)
    {
        bool collapsed = s.Script?.Collapsed == true || s.Function?.Collapsed == true;
        bool IsError(LNode l) => l.Node is not null && _errors.ContainsKey(l.Node);
        if (s.Header is { } h)
        {
            Layout.Paint(ctx, h, IsError, Selected);
            if (collapsed)
            {
                ctx.DrawText(Text($"… {s.Blocks.Count} block(s) hidden", 11, Tokens.Muted), new Point(h.Bounds.X + 8, h.Bounds.Bottom + 4));
                return;
            }
        }
        else if (s.Blocks.Count > 0)
        {
            // loose stack: a faint label so it is clear these blocks don't run
            ctx.DrawText(Text("not under an event: never runs", 10, Tokens.Muted), new Point(s.Bounds.X, s.Bounds.Y - 14));
        }
        foreach (var b in s.Blocks) Layout.Paint(ctx, b, IsError, Selected);
        foreach (var b in s.Blocks) PaintDebug(ctx, b);
        foreach (var b in s.Blocks) PaintComments(ctx, b);
        if (s.Header?.Node?.Comment is { Length: > 0 } hc) PaintNote(ctx, hc, new Point(s.Header.Bounds.Right + 12, s.Header.Bounds.Y + 6), 160);
    }

    private static readonly IPen RunningPen = new Pen(Tokens.Success, 3);
    private static readonly IPen PausedPen = new Pen(Tokens.Warning, 4);
    private static readonly IPen FailedPen = new Pen(Tokens.Error, 3);

    /// <summary>Breakpoint dots, and outlines for blocks that run, the block the game is paused at and blocks that failed.</summary>
    private void PaintDebug(DrawingContext ctx, LNode l)
    {
        if (l.Node is { } n)
        {
            if (IsBreakpoint?.Invoke(n) == true)
            {
                var c = new Point(l.Bounds.X - 9, l.Bounds.Y + Math.Min(l.Bounds.Height, BlockLayout.RowHeight) / 2);
                ctx.DrawEllipse(Tokens.Error, new Pen(Tokens.Text, 1), c, 5, 5);
            }
            if (_debug is { } d && n.Path.Length > 0)
            {
                if (d.Paused == n.Path)
                {
                    ctx.DrawGeometry(null, PausedPen, BlockLayout.Outline(l));
                    PaintTag(ctx, "Paused here", new Point(l.Bounds.Right + 8, l.Bounds.Y + 4), Tokens.Warning);
                }
                else if (d.Errors.TryGetValue(n.Path, out var message))
                {
                    ctx.DrawGeometry(null, FailedPen, BlockLayout.Outline(l));
                    PaintTag(ctx, message, new Point(l.Bounds.Right + 8, l.Bounds.Y + 4), Tokens.Error);
                }
                else if (d.Running.Contains(n.Path)) ctx.DrawGeometry(null, RunningPen, BlockLayout.Outline(l));
            }
        }
        foreach (var br in l.Branches) foreach (var b in br.Blocks) PaintDebug(ctx, b);
    }

    private static void PaintTag(DrawingContext ctx, string text, Point at, IBrush brush)
    {
        var ft = Text(text, 11, Tokens.Background);
        ft.MaxTextWidth = 260;
        var r = new Rect(at.X, at.Y, Math.Min(260, ft.Width) + 12, ft.Height + 6);
        ctx.DrawRectangle(brush, null, r, 3, 3);
        ctx.DrawText(ft, new Point(at.X + 6, at.Y + 3));
    }

    /// <summary>Finds the block at a path such as "scripts[0].body[2]" (paths are assigned when the script is checked).</summary>
    public BlockNode? FindByPath(string path) => _doc?.AllNodes().FirstOrDefault(n => n.Path == path);

    private void PaintComments(DrawingContext ctx, LNode l)
    {
        if (l.Node?.Comment is { Length: > 0 } c) PaintNote(ctx, c, new Point(l.Bounds.Right + 12, l.Bounds.Y + 4), 160);
        foreach (var br in l.Branches) foreach (var b in br.Blocks) PaintComments(ctx, b);
    }

    private static void PaintNote(DrawingContext ctx, string text, Point at, double maxWidth)
    {
        var ft = Text(text, 11, NoteText);
        ft.MaxTextWidth = maxWidth;
        var r = new Rect(at.X, at.Y, Math.Min(maxWidth, ft.Width) + 12, ft.Height + 8);
        ctx.DrawRectangle(NoteBrush, null, r, 3, 3);
        ctx.DrawText(ft, new Point(at.X + 6, at.Y + 4));
    }

    private void PaintDragGhost(DrawingContext ctx)
    {
        var topLeft = new Point(_pointerWorld.X - _grabOffset.X, _pointerWorld.Y - _grabOffset.Y);
        using var _ = ctx.PushOpacity(0.85);
        if (_drag == DragKind.Chain && _chain is not null)
        {
            double y = topLeft.Y;
            foreach (var n in _chain)
            {
                var l = Layout.Build(n);
                BlockLayout.Place(l, topLeft.X, y);
                Layout.Paint(ctx, l);
                y = l.Bounds.Bottom;
            }
        }
        else if (_drag == DragKind.Value && _value is not null)
        {
            var l = Layout.Build(_value);
            BlockLayout.Place(l, topLeft.X, topLeft.Y);
            Layout.Paint(ctx, l);
        }
        else if (_drag == DragKind.Stack && _movingStack is { } s)
        {
            // re-layout the stack at its new position
            if (s.Script is { } script)
            {
                var l = Layout.LayoutStack(script);
                PaintStack(ctx, l);
            }
            else if (s.Function is { } f) PaintStack(ctx, Layout.LayoutFunction(f));
        }
    }

    private static FormattedText Text(string s, double size, IBrush brush) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Inter, Segoe UI, sans-serif"), size, brush);

    // ================================================================================================ hit testing

    private (LNode? Node, LInput? Field, LStack? Stack, BlockComment? Comment) HitTest(Point world)
    {
        if (_doc is not null)
            for (int i = _doc.Comments.Count - 1; i >= 0; i--)
            {
                var c = _doc.Comments[i];
                if (new Rect(c.Position.X, c.Position.Y, 190, 40).Contains(world)) return (null, null, null, c);
            }
        for (int i = _stacks.Count - 1; i >= 0; i--)
        {
            var s = _stacks[i];
            if (!s.Bounds.Inflate(6).Contains(world)) continue;
            if (s.Header is { } h && h.Bounds.Contains(world)) return (h, FieldAt(h, world), s, null);
            bool collapsed = s.Script?.Collapsed == true || s.Function?.Collapsed == true;
            if (collapsed) continue;
            foreach (var b in s.Blocks)
                if (Deepest(b, world) is { } hit) return (hit.Node, hit.Field, s, null);
        }
        return (null, null, null, null);
    }

    private static (LNode Node, LInput? Field)? Deepest(LNode l, Point world)
    {
        if (!l.Bounds.Contains(world)) return null;
        foreach (var br in l.Branches)
            foreach (var b in br.Blocks)
                if (Deepest(b, world) is { } inner) return inner;
        foreach (var item in l.Items)
        {
            if (item.Input is not { } inp || !inp.Bounds.Contains(world)) continue;
            if (inp.Child is { } child && Deepest(child, world) is { } c) return c;
            return (l, inp);
        }
        // inside the C-block's empty slot area but not on its arms: still the C-block
        return (l, null);
    }

    private static LInput? FieldAt(LNode l, Point world) =>
        l.Items.Select(i => i.Input).FirstOrDefault(i => i is not null && i.Child is null && i.Bounds.Contains(world));

    // ================================================================================================ input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_doc is null) return;
        var pt = e.GetCurrentPoint(this);
        _pressScreen = _lastScreen = pt.Position;
        var world = ToWorld(pt.Position);
        _pointerWorld = world;
        var hit = HitTest(world);

        if (pt.Properties.IsRightButtonPressed)
        {
            if (hit.Node is { } n) Select(n);
            ContextRequested?.Invoke(hit.Node, hit.Stack, world, this.PointToScreen(pt.Position).ToPoint(1));
            e.Handled = true;
            return;
        }
        if (pt.Properties.IsMiddleButtonPressed || (pt.Properties.IsLeftButtonPressed && hit.Node is null && hit.Comment is null))
        {
            _drag = DragKind.Pan;
            if (hit.Node is null) Select(null);
            e.Pointer.Capture(this);
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        _pressHit = hit;
        _drag = DragKind.Pending;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        _pointerWorld = ToWorld(pos);
        switch (_drag)
        {
            case DragKind.Pan:
                _pan -= (pos - _lastScreen) / _zoom;
                _lastScreen = pos;
                InvalidateVisual();
                return;
            case DragKind.Pending:
                if (Point.Distance(pos, _pressScreen) < 5) return;
                StartCanvasDrag();
                break;
        }
        if (_drag is DragKind.Chain or DragKind.Value or DragKind.Stack or DragKind.Comment)
        {
            if (_drag == DragKind.Stack && _movingStack is { } s)
            {
                var p = new System.Numerics.Vector2((float)(_pointerWorld.X - _grabOffset.X), (float)(_pointerWorld.Y - _grabOffset.Y));
                if (s.Script is { } script) script.Position = p;
                if (s.Function is { } f) f.Position = p;
            }
            else if (_drag == DragKind.Comment && _movingComment is { } c)
                c.Position = new System.Numerics.Vector2((float)(_pointerWorld.X - _grabOffset.X), (float)(_pointerWorld.Y - _grabOffset.Y));
            else UpdateSnap();
            InvalidateVisual();
        }
        _lastScreen = pos;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var pos = e.GetPosition(this);
        // Releasing the capture raises OnPointerCaptureLost at once, which ends any drag still in progress. So finish the
        // drag first; otherwise clicks and drops outside the canvas would be lost.
        bool clicked = _drag == DragKind.Pending;
        if (_drag is DragKind.Pending or DragKind.Pan) _drag = DragKind.None;
        else if (_drag != DragKind.None) Drop(dropOutside: pos.X < 0); // released over the palette (left of the canvas) = delete
        e.Pointer.Capture(null);
        if (clicked) Click(_pressHit, pos);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag is DragKind.Chain or DragKind.Value or DragKind.Stack or DragKind.Comment) Drop(dropOutside: false);
        else _drag = DragKind.None;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var before = ToWorld(pos);
            _zoom = Math.Clamp(_zoom * Math.Pow(1.12, e.Delta.Y), 0.3, 2.5);
            var after = ToWorld(pos);
            _pan += before - after;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _pan -= new Vector(e.Delta.Y * 60 / _zoom, 0);
        else _pan -= new Vector(e.Delta.X * 60 / _zoom, e.Delta.Y * 60 / _zoom);
        InvalidateVisual();
        e.Handled = true;
    }

    public void ResetView()
    {
        _zoom = 1;
        _pan = new Vector(-20, -20);
        InvalidateVisual();
    }

    private void Click((LNode? Node, LInput? Field, LStack? Stack, BlockComment? Comment) hit, Point screen)
    {
        if (hit.Node is { } n) Select(n);
        if (hit.Field is not { } field) return;
        var rect = new Rect(ToScreen(field.Bounds.TopLeft), ToScreen(field.Bounds.BottomRight));
        if (field.IsVariable)
        {
            ChoiceRequested?.Invoke(field, VariableNames(field.Container), this.PointToScreen(rect.BottomLeft).ToPoint(1));
            return;
        }
        if (field.IsDropdown && field.Definition?.Options is { Count: > 0 } options)
        {
            ChoiceRequested?.Invoke(field, options, this.PointToScreen(rect.BottomLeft).ToPoint(1));
            return;
        }
        if (field.Type == BlockType.Boolean)
        {
            ChoiceRequested?.Invoke(field, ["true", "false"], this.PointToScreen(rect.BottomLeft).ToPoint(1));
            return;
        }
        if (field.Definition is { Suggest: not BlockSuggestion.None } && SuggestionsRequested is not null) SuggestionsRequested(field, rect);
        else EditFieldRequested?.Invoke(field, rect);
    }

    private IReadOnlyList<string> VariableNames(BlockType container)
    {
        if (_doc is null) return [];
        return _doc.Variables.Concat(_doc.Functions.SelectMany(f => f.Locals)).Where(v => v.Container == container).Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Sets a literal input value (from the inline editor or a choice menu).</summary>
    public void SetField(LInput field, string text)
    {
        if (field.Owner.Node is not { } node) return;
        BeforeChange?.Invoke();
        BlockValue value = field.Type switch
        {
            BlockType.Number when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => BlockValue.Number(d),
            // Where anything fits, what looks exactly like a number is one ("007" and "1.50" stay text).
            BlockType.Any when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && BlockValue.FormatNumber(d) == text => BlockValue.Number(d),
            BlockType.Boolean when text is "true" or "false" => BlockValue.Boolean(text == "true"),
            _ => BlockValue.Text(text),
        };
        node.Inputs[field.Name] = new BlockArg(value);
        AfterChange?.Invoke("Edit value");
    }

    // ================================================================================================ dragging

    private void StartCanvasDrag()
    {
        var (node, _, stack, comment) = _pressHit;
        if (comment is not null)
        {
            BeforeChange?.Invoke();
            _drag = DragKind.Comment;
            _movingComment = comment;
            _grabOffset = new Point(_pointerWorld.X - comment.Position.X, _pointerWorld.Y - comment.Position.Y);
            return;
        }
        if (node is null || stack is null) { _drag = DragKind.None; return; }
        BeforeChange?.Invoke();
        if (ReferenceEquals(node, stack.Header))
        {
            _drag = DragKind.Stack;
            _movingStack = stack;
            _grabOffset = new Point(_pointerWorld.X - stack.Bounds.X, _pointerWorld.Y - stack.Bounds.Y);
            return;
        }
        if (node.ParentInput is { } input && input.Owner.Node is { } owner && node.Node is { } valueNode)
        {
            owner.Inputs.Remove(input.Name); // the slot goes back to its default value
            _value = valueNode;
            _drag = DragKind.Value;
            _grabOffset = new Point(_pointerWorld.X - node.Bounds.X, _pointerWorld.Y - node.Bounds.Y);
            Relayout();
            return;
        }
        if (node.ContainingList is { } list && node.Node is { } stmt)
        {
            int index = list.IndexOf(stmt);
            if (index < 0) { _drag = DragKind.None; return; }
            _chain = list.GetRange(index, list.Count - index); // a statement takes the blocks below it along
            list.RemoveRange(index, list.Count - index);
            _drag = DragKind.Chain;
            _grabOffset = new Point(_pointerWorld.X - node.Bounds.X, _pointerWorld.Y - node.Bounds.Y);
            RemoveEmptyLooseStacks();
            Relayout();
            return;
        }
        _drag = DragKind.None;
    }

    /// <summary>Starts dragging a new block from the palette. The pointer is captured by the canvas.</summary>
    public void StartPaletteDrag(BlockNode template, PointerEventArgs e)
    {
        if (_doc is null) return;
        BeforeChange?.Invoke();
        _paletteDrag = true;
        var def = BlockLibrary.Default.Get(template.Block);
        var pos = e.GetPosition(this);
        _pointerWorld = ToWorld(pos);
        _grabOffset = new Point(12, 10);
        if (def?.Shape == BlockShape.Hat)
        {
            var script = new BlockStack { Event = template, Position = new System.Numerics.Vector2((float)(_pointerWorld.X - 12), (float)(_pointerWorld.Y - 10)) };
            _doc.Scripts.Add(script);
            Relayout();
            _movingStack = _stacks.First(s => s.Script == script);
            _drag = DragKind.Stack;
        }
        else if (def?.IsExpression == true || def?.Control is BlockControl.GetVariable or BlockControl.GetParameter ||
                 (def?.Control == BlockControl.CallFunction && _doc.Functions.FirstOrDefault(f => string.Equals(f.Name, template.Function, StringComparison.OrdinalIgnoreCase))?.Returns is { } r && r != BlockType.None))
        {
            _value = template;
            _drag = DragKind.Value;
        }
        else
        {
            _chain = [template];
            _drag = DragKind.Chain;
        }
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    private void UpdateSnap()
    {
        _snapStatement = null;
        _snapInput = null;
        var topLeft = new Point(_pointerWorld.X - _grabOffset.X, _pointerWorld.Y - _grabOffset.Y);
        if (_drag == DragKind.Chain && _chain is { Count: > 0 })
        {
            double best = 28 / _zoom;
            bool chainEndsInCap = BlockLibrary.Default.Get(_chain[^1].Block)?.Shape == BlockShape.Cap;
            foreach (var t in StatementTargets())
            {
                if (chainEndsInCap && t.Index < t.List.Count) continue; // nothing may follow a cap block
                var d = Point.Distance(t.At, topLeft);
                if (d < best) { best = d; _snapStatement = t; }
            }
        }
        else if (_drag == DragKind.Value)
        {
            foreach (var inp in AllInputs())
                if (inp.Child is null && !inp.IsVariable && inp.Bounds.Inflate(4).Contains(_pointerWorld)) { _snapInput = inp; break; }
        }
    }

    private IEnumerable<(List<BlockNode> List, int Index, Point At)> StatementTargets()
    {
        foreach (var s in _stacks)
        {
            if (s.Script?.Collapsed == true || s.Function?.Collapsed == true) continue;
            if (s.Header is { } h) yield return (s.Body, 0, new Point(h.Bounds.X, h.Bounds.Bottom));
            else if (s.Blocks.Count > 0) yield return (s.Body, 0, new Point(s.Bounds.X, s.Bounds.Y - 30)); // above a loose stack
            foreach (var b in s.Blocks) foreach (var t in Targets(b)) yield return t;
        }

        static IEnumerable<(List<BlockNode>, int, Point)> Targets(LNode l)
        {
            if (l.ContainingList is { } list && l.Node is { } n && l.Shape != BlockShape.Cap)
                yield return (list, list.IndexOf(n) + 1, new Point(l.Bounds.X, l.Bounds.Bottom));
            foreach (var br in l.Branches)
            {
                yield return (br.List, 0, br.SlotTop);
                foreach (var b in br.Blocks) foreach (var t in Targets(b)) yield return t;
            }
        }
    }

    private IEnumerable<LInput> AllInputs()
    {
        foreach (var s in _stacks)
        {
            if (s.Header is { } h) foreach (var i in Inputs(h)) yield return i;
            foreach (var b in s.Blocks) foreach (var i in Inputs(b)) yield return i;
        }

        static IEnumerable<LInput> Inputs(LNode l)
        {
            foreach (var item in l.Items)
                if (item.Input is { } inp)
                {
                    yield return inp;
                    if (inp.Child is { } c) foreach (var i in Inputs(c)) yield return i;
                }
            foreach (var br in l.Branches) foreach (var b in br.Blocks) foreach (var i in Inputs(b)) yield return i;
        }
    }

    private void Drop(bool dropOutside)
    {
        var kind = _drag;
        _drag = DragKind.None;
        var topLeft = new Point(_pointerWorld.X - _grabOffset.X, _pointerWorld.Y - _grabOffset.Y);
        var description = "Move blocks";
        if (_doc is not null)
        {
            switch (kind)
            {
                case DragKind.Chain when _chain is not null:
                    if (dropOutside) description = _paletteDrag ? "Cancel" : "Delete blocks";
                    else if (_snapStatement is { } t) { t.List.InsertRange(Math.Min(t.Index, t.List.Count), _chain); description = _paletteDrag ? "Add block" : "Move blocks"; }
                    else AddLoose(_chain, topLeft);
                    break;
                case DragKind.Value when _value is not null:
                    if (dropOutside) description = _paletteDrag ? "Cancel" : "Delete block";
                    else if (_snapInput is { Owner.Node: { } owner } si) { owner.Inputs[si.Name] = new BlockArg(_value); description = "Put block in slot"; }
                    else AddLoose([_value], topLeft);
                    break;
                case DragKind.Stack when _movingStack is { } s:
                    if (dropOutside)
                    {
                        if (s.Script is { } script) _doc.Scripts.Remove(script);
                        if (s.Function is { } f) _doc.Functions.Remove(f);
                        description = "Delete script";
                    }
                    break;
                case DragKind.Comment when _movingComment is { } c:
                    if (dropOutside) { _doc.Comments.Remove(c); description = "Delete comment"; }
                    else description = "Move comment";
                    break;
            }
        }
        _chain = null;
        _value = null;
        _movingStack = null;
        _movingComment = null;
        _snapStatement = null;
        _snapInput = null;
        _paletteDrag = false;
        RemoveEmptyLooseStacks();
        AfterChange?.Invoke(description);
    }

    private void AddLoose(List<BlockNode> blocks, Point at)
    {
        var s = new BlockStack { Event = null, Position = new System.Numerics.Vector2((float)at.X, (float)at.Y) };
        s.Body.AddRange(blocks);
        _doc!.Scripts.Add(s);
    }

    private void RemoveEmptyLooseStacks() => _doc?.Scripts.RemoveAll(s => s.Event is null && s.Body.Count == 0);

    // ================================================================================================ commands

    /// <summary>Deletes the selected block (a hat/define deletes its whole stack).</summary>
    public void DeleteSelected() => DeleteSelected("Delete block");

    private void DeleteSelected(string description)
    {
        if (_doc is null || Selected is not { } l) return;
        BeforeChange?.Invoke();
        if (l.Node is { } node && l.ContainingList is { } list) list.Remove(node);
        else if (l.ParentInput is { Owner.Node: { } owner } input) owner.Inputs.Remove(input.Name);
        else if (_stacks.FirstOrDefault(s => ReferenceEquals(s.Header, l)) is { } stack)
        {
            if (stack.Script is { } script) _doc.Scripts.Remove(script);
            if (stack.Function is { } f) _doc.Functions.Remove(f);
        }
        Selected = null;
        RemoveEmptyLooseStacks();
        AfterChange?.Invoke(description);
    }

    /// <summary>
    /// The selected blocks as a text for the clipboard, or null when there are none: a block with those below it, a value block, or
    /// for the top of a script or custom block all of it.
    /// </summary>
    public string? CopyText() => _doc is null || Selected is not { } l ? null
        : _stacks.FirstOrDefault(s => ReferenceEquals(s.Header, l)) is { } whole
            ? whole.Function is { } f ? BlockClip.Write(_doc, f) : BlockClip.Write(_doc, whole.Script?.Event, whole.Body)
        : l.Node is not { } node ? null
        : BlockClip.Write(_doc, null, l.ContainingList is { } list ? list.Skip(list.IndexOf(node)) : [node]);

    /// <summary>True when what <see cref="CopyText"/> copies has parts that could not be read.</summary>
    public bool SelectionHasDamage => Selected is { } l && BlockClip.HasDamage(
        _stacks.FirstOrDefault(s => ReferenceEquals(s.Header, l)) is { } whole ? whole.Script?.Event is { } hat ? whole.Body.Prepend(hat) : whole.Body
        : l.Node is not { } node ? [] : l.ContainingList is { } list ? list.Skip(list.IndexOf(node)) : [node]);

    /// <summary>Takes away exactly what <see cref="CopyText"/> copies.</summary>
    public void CutSelected()
    {
        if (_doc is null || Selected is not { } l) return;
        if (l.Node is not { } node || l.ContainingList is not { } list) { DeleteSelected("Cut blocks"); return; }
        BeforeChange?.Invoke();
        list.RemoveRange(list.IndexOf(node), list.Count - list.IndexOf(node));
        Select(null);
        RemoveEmptyLooseStacks();
        AfterChange?.Invoke("Cut blocks");
    }

    /// <summary>Adds copied blocks at a place, or where the mouse is, and selects them. Returns the names of what came along.</summary>
    public IReadOnlyList<string> Paste(BlockClip clip, Point? place = null)
    {
        if (_doc is null) return [];
        var at = place ?? (IsPointerOver ? _pointerWorld : FreeSpot());
        // Not exactly on top of others, such as after pasting twice.
        while (_stacks.Any(s => Math.Abs(s.Origin.X - at.X) < 8 && Math.Abs(s.Origin.Y - at.Y) < 8)) at += new Vector(24, 24);
        BeforeChange?.Invoke();
        var pasted = clip.AddTo(_doc, new((float)at.X, (float)at.Y));
        AfterChange?.Invoke("Paste blocks");
        if (pasted.First is { } first) Reveal(first);
        return pasted.Added;
    }

    /// <summary>Copies the selected block (statements: with the blocks below it; hats: the whole script) next to it.</summary>
    public void DuplicateSelected()
    {
        if (_doc is null || Selected is not { } l) return;
        BeforeChange?.Invoke();
        var at = new Point(l.Bounds.X + 30, l.Bounds.Bottom + 30);
        if (_stacks.FirstOrDefault(s => ReferenceEquals(s.Header, l)) is { Script: { } script })
        {
            var copy = new BlockStack { Event = script.Event?.Clone(), Position = new System.Numerics.Vector2((float)at.X, (float)at.Y) };
            copy.Body.AddRange(script.Body.Select(n => n.Clone()));
            _doc.Scripts.Add(copy);
        }
        else if (l.Node is { } node && l.ContainingList is { } list)
            AddLoose(list.Skip(list.IndexOf(node)).Select(n => n.Clone()).ToList(), at);
        else if (l.Node is { } value) AddLoose([value.Clone()], at);
        AfterChange?.Invoke("Duplicate blocks");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Delete || e.Key == Key.Back) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.D && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { DuplicateSelected(); e.Handled = true; }
        else if (e.Key == Key.Escape && _drag != DragKind.None) { Drop(dropOutside: _paletteDrag); e.Handled = true; }
    }
}

/// <summary>What the running game reports about one script, by block path.</summary>
/// <param name="Running">Blocks that running script stacks ran last.</param>
/// <param name="Paused">The block the game is paused at, if it is in this script.</param>
/// <param name="Errors">Blocks that failed, with the message.</param>
public sealed record BlockDebugOverlay(IReadOnlySet<string> Running, string? Paused, IReadOnlyDictionary<string, string> Errors);
