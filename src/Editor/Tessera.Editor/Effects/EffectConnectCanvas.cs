using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Particles;
using Vector = Avalonia.Vector;

namespace Tessera.Editor.Effects;

/// <summary>
/// The drawing of the Connect view: an effect as pieces with wires between them. It shows and edits the same effect as the settings
/// panel, through <see cref="EffectStore"/>, so undo, saving and the preview work as everywhere else.
/// Drag pieces to move them, drag from a dot to make a wire, pull a wire off its end to remove it. The wheel zooms.
/// </summary>
public sealed class EffectConnectCanvas : Control, IOwnsKeys
{
    private enum Drag { None, Pan, Piece, Wire }

    private const double Reach = 11; // how close to a dot counts as on it
    private readonly EffectStore _store;
    private string? _id;
    private List<EffectPiece> _pieces = [];
    private double _scale = 1;
    private Vector _pan = new(20, 20);
    private bool _fit = true;
    private string? _selected;
    private Drag _drag;
    private Point _last, _pressed, _pointer;
    private Vector _moved;
    private bool _hasMoved;
    // The wire that is being pulled: from an output, or backwards from an input.
    private (EffectPiece Piece, PieceOutput Output)? _fromOutput;
    private (EffectPiece Piece, PieceInput Input)? _fromInput;
    private (EffectPiece Piece, PieceInput Input)? _pickedUp; // where the wire was before

    public EffectConnectCanvas(EffectStore store)
    {
        _store = store;
        ClipToBounds = Focusable = true;
        AutomationProperties.SetName(this, "Connected pieces of the effect");
        store.Changed += (id, _) => { if (id == _id || _pieces.Any(p => p.Kind == PieceKind.Added)) Rebuild(); };
        store.ListChanged += Rebuild;
    }

    /// <summary>A line of help for what the mouse is on or what just happened.</summary>
    public event Action<string>? Hint;
    /// <summary>A piece was clicked: its place in the settings panel.</summary>
    public event Action<string>? PieceChosen;
    public event Action<string>? OpenRequested;

    internal IReadOnlyList<EffectPiece> Pieces => _pieces;
    internal EffectPiece? Selected => _pieces.FirstOrDefault(p => p.Key == _selected);
    internal Point ToScreen(Point p) => new((p.X + _pan.X) * _scale, (p.Y + _pan.Y) * _scale);
    private Point ToWorld(Point p) => new(p.X / _scale - _pan.X, p.Y / _scale - _pan.Y);

    public void Show(string? id)
    {
        if (_id != id) (_selected, _fit) = (null, true);
        _id = id;
        Rebuild();
    }

    private void Rebuild()
    {
        if (!IsEffectivelyVisible && _pieces.Count == 0 && _id is null) return;
        _pieces = _store.Get(_id) is { } e ? EffectPieces.Of(e, _store.Get) : [];
        if (Selected is null) _selected = null;
        if (_drag is Drag.Wire or Drag.Piece) Cancel(); // the pieces it was about are gone
        InvalidateVisual();
    }

    internal void Edit(string what, Action<ParticleEffect> edit) { if (_id is not null) _store.Edit(_id, what, edit); }

    /// <summary>Shows everything.</summary>
    public void Fit() { FitNow(0.35); InvalidateVisual(); }

    private void FitNow(double smallest)
    {
        if (_pieces.Count == 0 || Bounds.Width < 20 || Bounds.Height < 20) return;
        var all = _pieces.Select(p => p.Bounds).Aggregate((a, b) => a.Union(b)).Inflate(18);
        _scale = Math.Clamp(Math.Min(Bounds.Width / all.Width, Bounds.Height / all.Height), smallest, 1.1);
        _pan = new Vector(-all.X, -all.Y);
        _fit = false;
    }

    /// <summary>Forgets where pieces were put, so they stand in columns again.</summary>
    public void TidyUp()
    {
        // Pieces that are switched off are only shown because they have a place, so they keep one.
        Edit("Tidy up pieces", e =>
        {
            var off = _pieces.Where(p => p is { Kind: PieceKind.Module, Off: true }).ToList();
            e.Places.Clear();
            var right = EffectPieces.Of(e, _store.Get).Max(p => p.Bounds.Right) + 30;
            double y = 0;
            foreach (var p in off)
            {
                e.Places[p.Key] = new Vector2((float)right, (float)y);
                y += p.Bounds.Height + EffectPieces.Gap;
            }
        });
        Fit();
    }

    // ------------------------------------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Tokens.Background, new Rect(Bounds.Size));
        if (_fit) FitNow(0.7); // a large effect starts at a size that can be read, showing its first pieces
        if (_store.Get(_id) is not { } effect) return;
        using (ctx.PushTransform(Matrix.CreateTranslation(_pan) * Matrix.CreateScale(_scale, _scale)))
        {
            foreach (var to in _pieces)
                foreach (var input in to.Inputs)
                    if (input.From is { } from && _pickedUp?.Input != input && _pieces.FirstOrDefault(p => p.Key == from.Piece) is { } start && start.Outputs.FirstOrDefault(o => o.Id == from.Output) is { } output)
                        Wire(ctx, start.Out(output), to.In(input), Color(output.Type), output.Type is null ? 1.2 : 2);
            foreach (var p in _pieces) Piece(ctx, p, effect);
            if (_drag == Drag.Wire)
            {
                var at = ToWorld(_pointer);
                if (_fromOutput is { } o) Wire(ctx, o.Piece.Out(o.Output), at, Color(o.Output.Type), 2);
                else if (_fromInput is { } i) Wire(ctx, at, i.Piece.In(i.Input), Color(i.Input.Socket?.Type), 2);
            }
        }
        if (IsFocused) ctx.DrawRectangle(null, new Pen(Tokens.Muted), new Rect(Bounds.Size).Deflate(0.5));
    }

    private static IBrush Color(EffectValueType? type) => type is { } t ? EffectSocket.Brush(t) : Tokens.Muted;

    private static void Wire(DrawingContext ctx, Point a, Point b, IBrush brush, double width)
    {
        double bend = Math.Clamp(Math.Abs(b.X - a.X) / 2, 24, 120);
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(a, false);
            g.CubicBezierTo(new Point(a.X + bend, a.Y), new Point(b.X - bend, b.Y), b);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(brush, width), line);
    }

    private void Piece(DrawingContext ctx, EffectPiece p, ParticleEffect effect)
    {
        bool target = _drag != Drag.Wire || CanTake(p, effect);
        using var _ = ctx.PushOpacity(p.Off || !target ? 0.45 : 1);
        var box = p.Bounds;
        var outline = p.Kind is PieceKind.Control or PieceKind.Calculation ? Color(p.Outputs[0].Type) : p.Kind == PieceKind.Root ? Tokens.Accent : Tokens.Border;
        ctx.DrawRectangle(Tokens.Elevated, new Pen(p.Key == _selected ? Tokens.Accent : outline, p.Key == _selected ? 2.5 : 1.5), new RoundedRect(box, 4));
        Text(ctx, p.Title + (p.Off ? " (off)" : ""), new Point(box.X + 12, box.Y + 5), EffectPiece.Width - 24, Tokens.Text, FontWeight.SemiBold);
        foreach (var i in p.Inputs)
        {
            var at = p.In(i);
            if (i.Row >= 0) Text(ctx, i.Label, new Point(at.X + 12, at.Y - 8), EffectPiece.Width - 24, i.From is null ? Tokens.Muted : Tokens.Text);
            Dot(ctx, at, i.Socket?.Type, i.From is not null);
        }
        foreach (var o in p.Outputs)
        {
            var at = p.Out(o);
            if (p.Kind == PieceKind.Control && effect.Controls.FirstOrDefault(c => c.Id == p.Key) is { Type: EffectValueType.Color } c)
                ctx.DrawRectangle(new SolidColorBrush(Avalonia.Media.Color.FromArgb(c.Value.Color.A8, c.Value.Color.R8, c.Value.Color.G8, c.Value.Color.B8)), new Pen(Tokens.Border), new Rect(box.X + 12, at.Y - 7, 26, 14));
            if (o.Row >= 0) Text(ctx, o.Label, new Point(at.X - 12, at.Y - 8), EffectPiece.Width - 24, o.Type is null ? Tokens.Text : Tokens.Muted, right: true);
            Dot(ctx, at, o.Type, _pieces.Any(x => x.Inputs.Any(i => i.From == (p.Key, o.Id))));
        }
    }

    /// <summary>Numbers are round, colors are diamonds, switches are square, and wires that switch pieces on end in a triangle.</summary>
    private static void Dot(DrawingContext ctx, Point at, EffectValueType? type, bool used)
    {
        const double r = 5;
        var pen = new Pen(Color(type), 1.8);
        var fill = used ? Color(type) : Tokens.Background;
        switch (type)
        {
            case EffectValueType.Number: ctx.DrawEllipse(fill, pen, at, r, r); break;
            case EffectValueType.Switch: ctx.DrawRectangle(fill, pen, new Rect(at.X - r + 0.5, at.Y - r + 0.5, 2 * r - 1, 2 * r - 1)); break;
            default:
                Point[] corners = type is null ? [new(at.X - r, at.Y - r), new(at.X + r, at.Y), new(at.X - r, at.Y + r)] : [new(at.X, at.Y - r - 1), new(at.X + r + 1, at.Y), new(at.X, at.Y + r + 1), new(at.X - r - 1, at.Y)];
                ctx.DrawGeometry(fill, pen, new PolylineGeometry(corners, true));
                break;
        }
    }

    private static void Text(DrawingContext ctx, string text, Point at, double width, IBrush brush, FontWeight weight = FontWeight.Normal, bool right = false)
    {
        var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), 11.5, brush) { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        ctx.DrawText(t, right ? new Point(at.X - t.Width, at.Y) : at);
    }

    // ------------------------------------------------------------------------------------------------ what is where

    private EffectPiece? PieceAt(Point world) => _pieces.LastOrDefault(p => p.Bounds.Contains(world));

    private (EffectPiece Piece, PieceInput Input)? InputAt(Point world)
    {
        foreach (var p in Enumerable.Reverse(_pieces))
            foreach (var i in p.Inputs)
                if (Near(p.In(i), world) || (_drag == Drag.Wire && i.Row >= 0 && p.Bounds.Contains(world) && Math.Abs(p.In(i).Y - world.Y) < EffectPiece.Line / 2)) return (p, i);
        return null;
    }

    private (EffectPiece Piece, PieceOutput Output)? OutputAt(Point world)
    {
        foreach (var p in Enumerable.Reverse(_pieces))
            foreach (var o in p.Outputs)
                if (Near(p.Out(o), world)) return (p, o);
        return null;
    }

    private bool Near(Point a, Point b) => ((Vector)(a - b)).Length * Math.Max(_scale, 0.6) < Reach;

    private bool CanTake(EffectPiece p, ParticleEffect effect)
    {
        if (_fromOutput is { } o)
            return p == o.Piece || (o.Output.Type is null ? TakesFlow(p, o.Output) : p.Sockets.Any(s => s.WhyNot(effect, o.Piece.Key) is null));
        if (_fromInput is not { } i) return true;
        return p == i.Piece || p.Outputs.Any(x => i.Input.Socket is { } s ? x.Type is not null && s.WhyNot(effect, p.Key) is null : x.Type is null && TakesFlow(i.Piece, x));
    }

    /// <summary>Particles go to modules, moments to added effects.</summary>
    private static bool TakesFlow(EffectPiece p, PieceOutput o) => p.Inputs.Any(i => i.Socket is null) && p.Kind == (o.Id == EffectPieces.Particles ? PieceKind.Module : PieceKind.Added);

    // ------------------------------------------------------------------------------------------------ mouse

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        _pressed = _last = _pointer = e.GetPosition(this);
        (_hasMoved, _moved) = (false, default);
        e.Handled = true;
        e.Pointer.Capture(this);
        var world = ToWorld(_pressed);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { _drag = Drag.Pan; return; }
        if (OutputAt(world) is { } o) { (_drag, _fromOutput) = (Drag.Wire, o); InvalidateVisual(); return; }
        if (InputAt(world) is { } i)
        {
            _drag = Drag.Wire;
            if (i.Input.From is { } from && _pieces.FirstOrDefault(p => p.Key == from.Piece) is { } start && start.Outputs.FirstOrDefault(x => x.Id == from.Output) is { } output) (_fromOutput, _pickedUp) = ((start, output), i);
            else _fromInput = i;
            InvalidateVisual();
            return;
        }
        if (PieceAt(world) is not { } piece) { (_drag, _selected) = (Drag.Pan, null); InvalidateVisual(); return; }
        (_drag, _selected) = (Drag.Piece, piece.Key);
        if (e.ClickCount == 2 && piece.Kind == PieceKind.Added && AddedId(piece) is { } id) { Cancel(); OpenRequested?.Invoke(id); }
        InvalidateVisual();
    }

    private string? AddedId(EffectPiece p) => _store.Get(_id)?.SubEffects.Effects.ElementAtOrDefault(p.Index)?.Effect.Id is { } id && _store.Get(id) is not null ? id : null;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var at = _pointer = e.GetPosition(this);
        if (!_hasMoved && _drag != Drag.None && ((Vector)(at - _pressed)).Length < 4) return;
        if (_drag != Drag.None) _hasMoved = true;
        switch (_drag)
        {
            case Drag.Pan: _pan += (at - _last) / _scale; break;
            case Drag.Piece when Selected is { } p:
                _moved += (at - _last) / _scale;
                p.At += (at - _last) / _scale;
                break;
            case Drag.None: ShowHint(ToWorld(at)); return;
        }
        _last = at;
        InvalidateVisual();
    }

    private void ShowHint(Point world)
    {
        if (OutputAt(world) is { } o) Hint?.Invoke(o.Output.Type is { } t ? $"Gives {EffectConnections.Words(t)}. Drag from here to a piece that should follow it." : o.Output.Id == EffectPieces.Particles ? "Drag from here to an empty place to switch on another module." : "Drag from here to an empty place to add an effect that starts at this moment.");
        else if (InputAt(world) is { } i) Hint?.Invoke(i.Input.From is not null ? "Pull the wire off here to remove it." : i.Input.Socket is { } s ? $"Takes {EffectConnections.Words(s.Type)}. {s.Help}" : "Switched off. Drag from here to the effect to switch it on.");
        else Hint?.Invoke(PieceAt(world)?.Help ?? "");
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var (drag, moved) = (_drag, _hasMoved);
        var world = ToWorld(_pointer = e.GetPosition(this));
        e.Handled = true;
        switch (drag)
        {
            case Drag.Pan when !moved && e.InitialPressMouseButton == MouseButton.Right: Cancel(); OpenMenu(PieceAt(world), world); break;
            case Drag.Piece when Selected is { } p:
                _drag = Drag.None;
                if (moved) Place(p);
                else PieceChosen?.Invoke(p.Place);
                break;
            case Drag.Wire: Drop(world, moved); break;
        }
        Cancel();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (_drag == Drag.Piece && _hasMoved && Selected is { } p) p.At -= _moved;
        Cancel();
    }

    private void Cancel()
    {
        (_drag, _fromOutput, _fromInput, _pickedUp, _hasMoved) = (Drag.None, null, null, null, false);
        InvalidateVisual();
    }

    private void Place(EffectPiece p) => Edit($"Move {p.Title}", e => e.Places[p.Key] = Rounded(p.At));
    private static Vector2 Rounded(Point p) => new((float)Math.Round(p.X), (float)Math.Round(p.Y));

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var at = e.GetPosition(this);
        var before = ToWorld(at);
        _scale = Math.Clamp(_scale * Math.Pow(1.15, e.Delta.Y), 0.25, 2.5);
        _pan = new Vector(at.X / _scale - before.X, at.Y / _scale - before.Y);
        e.Handled = true;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------------------------------------ wires

    private void Drop(Point world, bool moved)
    {
        if (_store.Get(_id) is not { } effect) return;
        var (from, back, old) = (_fromOutput, _fromInput, _pickedUp);
        if (!moved) { if ((from?.Piece ?? back?.Piece) is { } clicked && old is null) { _selected = clicked.Key; PieceChosen?.Invoke(clicked.Place); } return; }
        var input = InputAt(world);
        var piece = input?.Piece ?? PieceAt(world);
        _drag = Drag.None;
        if (old is { } o && input is { } same && same.Input == o.Input) return; // put back where it was
        if (back is { } b)
        {
            if (piece is null) { if (b.Input.Socket is { } s) Open(NewSources(effect, b.Piece, s, world)); return; }
            var output = OutputAt(world) is { } x && x.Piece == piece ? x.Output : piece.Outputs.FirstOrDefault(y => b.Input.Socket is null ? TakesFlow(b.Piece, y) : y.Type is not null);
            if (output is not null) Connect(effect, piece, output, b.Piece, b.Input.Socket, null);
            return;
        }
        if (from is not { } start) return;
        if (piece is null)
        {
            if (old is { } cut) Disconnect(cut.Piece, cut.Input);
            else Open(NewTargets(effect, start.Piece, start.Output, world));
            return;
        }
        if (piece == start.Piece) return;
        if (start.Output.Type is null || input?.Input.Socket is not null) { Connect(effect, start.Piece, start.Output, piece, input?.Input.Socket, old); return; }
        // Dropped on the piece and not on a row: offer everything that fits.
        var fits = piece.Sockets.Where(s => s.WhyNot(effect, start.Piece.Key) is null).ToList();
        if (fits.Count == 0) Hint?.Invoke($"Nothing in {piece.Title} takes {EffectConnections.Words(start.Output.Type.Value)}.");
        else if (fits.Count == 1) Connect(effect, start.Piece, start.Output, piece, fits[0], old);
        else Open(fits.Select(s => (Control)EffectSocket.Item(Label(piece, s), s.Help, () => { if (_store.Get(_id) is { } now) Connect(now, start.Piece, start.Output, piece, s, old); })));
    }

    private static string Label(EffectPiece p, EffectSocket s) => p.Inputs.FirstOrDefault(i => i.Socket == s)?.Label ?? s.Name;

    private void Connect(ParticleEffect effect, EffectPiece from, PieceOutput output, EffectPiece to, EffectSocket? socket, (EffectPiece Piece, PieceInput Input)? old)
    {
        if (output.Type is null || socket is null)
        {
            if (output.Type is not null || !TakesFlow(to, output)) { Hint?.Invoke(output.Id == EffectPieces.Particles ? "Particles go to modules. Added effects start at one of the moments below it." : "That can't be connected."); return; }
            if (to.Kind == PieceKind.Module) Switch(to, true);
            else Edit($"{to.Title}: {output.Label}", e =>
            {
                if (e.SubEffects.Effects.ElementAtOrDefault(to.Index) is not { } s) return;
                (e.SubEffects.Enabled, s.Shown, s.When) = (true, true, Enum.Parse<SubEffectWhen>(output.Id));
            });
            return;
        }
        if (socket.WhyNot(effect, from.Key) is { } problem) { Hint?.Invoke(problem); return; }
        Edit($"Connect {from.Title} to {socket.Name}", e => { old?.Input.Socket?.Disconnect(e); socket.Connect(e, from.Key); });
        Hint?.Invoke($"{to.Title}: {socket.Name} now follows {from.Title}.");
    }

    private void Disconnect(EffectPiece piece, PieceInput input)
    {
        if (input.Socket is { } s) { Edit($"Disconnect {s.Name}", s.Disconnect); return; }
        if (_store.Get(_id)?.Modules.FirstOrDefault(m => "module:" + m.Key == piece.Key) is { Always: true }) Hint?.Invoke($"Every effect needs {piece.Title}, so it stays connected.");
        else Switch(piece, false);
    }

    /// <summary>Switches a module or added effect on or off. Switched off it keeps its settings, and its place here.</summary>
    private void Switch(EffectPiece p, bool on) => Edit($"{(on ? "Use" : "Switch off")} {p.Title}", e =>
    {
        if (p.Kind == PieceKind.Added)
        {
            if (e.SubEffects.Effects.ElementAtOrDefault(p.Index) is { } s) s.Shown = on;
            if (on) e.SubEffects.Enabled = true;
            return;
        }
        if (e.Modules.FirstOrDefault(m => "module:" + m.Key == p.Key) is not { Always: false } module) return;
        module.Enabled = on;
        if (!on) e.Places[p.Key] = Rounded(p.At);
    });

    private void Remove(EffectPiece p)
    {
        switch (p.Kind)
        {
            case PieceKind.Control or PieceKind.Calculation: Edit($"Remove {p.Title}", e => e.RemoveSource(p.Key)); break;
            case PieceKind.Added: Edit($"Remove {p.Title}", e => { if (p.Index < e.SubEffects.Effects.Count) e.SubEffects.Effects.RemoveAt(p.Index); e.Places.Remove(p.Key); }); break;
            case PieceKind.Module when _store.Get(_id)?.Modules.FirstOrDefault(m => "module:" + m.Key == p.Key) is { Always: false }:
                Edit($"Switch off {p.Title}", e => { if (e.Modules.FirstOrDefault(m => "module:" + m.Key == p.Key) is { } m) { m.Enabled = false; m.Links.Clear(); } e.Places.Remove(p.Key); });
                break;
            default: Hint?.Invoke($"{p.Title} can't be removed. Every effect needs it."); break;
        }
    }

    // ------------------------------------------------------------------------------------------------ menus

    private void Open(IEnumerable<Control> items)
    {
        var menu = new ContextMenu();
        foreach (var i in items) menu.Items.Add(i);
        if (menu.Items.Count == 0) return;
        Menu = menu;
        menu.Open(this);
    }

    /// <summary>The menu that was opened last.</summary>
    internal ContextMenu? Menu { get; private set; }

    /// <summary>What a wire that was dropped on an empty place can go to: a new piece there.</summary>
    private IEnumerable<Control> NewTargets(ParticleEffect effect, EffectPiece from, PieceOutput output, Point world)
    {
        if (output.Type is { } type) return Calculations(type, (e, c) =>
        {
            e.Places[c.Id] = Rounded(world);
            foreach (var s in EffectSetting.Of(typeof(EffectCalculation)).Where(s => s.IsShown(c))) if (EffectConnections.Connect(e, c, s.Key, from.Key) is null) break;
        }, kind => EffectSetting.Of(typeof(EffectCalculation)).Any(s => s.IsShown(new EffectCalculation { Kind = kind }) && s.Takes(type)));
        if (output.Id == EffectPieces.Particles) return Modules(effect, world);
        return EffectLayers.Choices(_store, effect.Id, Enum.Parse<SubEffectWhen>(output.Id), () => { });
    }

    /// <summary>What can be made for an input whose wire was dropped on an empty place.</summary>
    private IEnumerable<Control> NewSources(ParticleEffect effect, EffectPiece to, EffectSocket socket, Point world)
    {
        yield return EffectSocket.Item("New Control", "Makes a control for this", () => Edit($"Show {socket.Name} as a control", e => { if (socket.Expose(e) is { } c) e.Places[c.Id] = Rounded(world); }));
        if (socket.Type == EffectValueType.Switch) yield break;
        foreach (var item in Calculations(null, (e, c) => { e.Places[c.Id] = Rounded(world); socket.Connect(e, c.Id); }, kind => new EffectCalculation { Kind = kind }.Type == socket.Type)) yield return item;
    }

    private IEnumerable<Control> Calculations(EffectValueType? _, Action<ParticleEffect, EffectCalculation> made, Func<EffectMath, bool> fits) =>
        Enum.GetValues<EffectMath>().Where(fits).Select(kind => (Control)EffectSocket.Item($"Calculation: {EffectModulesView.Words(kind.ToString())}", null, () => Edit("Add calculation", e => { if (EffectModulesView.AddCalculation(e, kind) is { } c) made(e, c); })));

    private IEnumerable<Control> Modules(ParticleEffect effect, Point? world)
    {
        foreach (var m in effect.Modules.Where(m => !m.Enabled && m != effect.SubEffects))
        {
            var key = m.Key;
            yield return EffectSocket.Item(m.Title, m.Help, () => Edit($"Use {m.Title}", e =>
            {
                if (e.Modules.FirstOrDefault(x => x.Key == key) is not { } now) return;
                now.Enabled = true;
                if (world is { } at) e.Places["module:" + key] = Rounded(at);
            }));
        }
    }

    /// <summary>Everything that can be added.</summary>
    internal IEnumerable<Control> AddMenu(Point? world = null)
    {
        if (_store.Get(_id) is not { } effect) yield break;
        void Put(ParticleEffect e, string key) { if (world is { } at) e.Places[key] = Rounded(at); }
        yield return Group("Control", EffectModulesView.NewControlItems(Edit, Put), effect.Controls.Count < ParticleEffect.MaxControls);
        yield return Group("Calculation", Calculations(null, (e, c) => Put(e, c.Id), _ => true), effect.Calculations.Count < ParticleEffect.MaxCalculations);
        yield return Group("Module", Modules(effect, world));
        yield return Group("Effect", EffectPieces.Moments.Select(m => (Control)Group(m.Label, EffectLayers.Choices(_store, effect.Id, m.When, () => { }))));

        static MenuItem Group(string name, IEnumerable<Control> items, bool enabled = true)
        {
            var group = new MenuItem { Header = name };
            foreach (var i in items) group.Items.Add(i);
            group.IsEnabled = enabled && group.Items.Count > 0;
            return group;
        }
    }

    internal void OpenMenu(EffectPiece? p, Point world)
    {
        if (_store.Get(_id) is not { } effect) return;
        if (p is null) { Open(AddMenu(world)); return; }
        _selected = p.Key;
        InvalidateVisual();
        var items = new List<Control>();
        if (p.Sockets.Count > 0)
        {
            var connect = new MenuItem { Header = "Connect" };
            foreach (var s in p.Sockets)
            {
                var one = new MenuItem { Header = Label(p, s) };
                foreach (var i in s.Menu(effect, Edit)) one.Items.Add(i);
                connect.Items.Add(one);
            }
            items.Add(connect);
        }
        if (p.Kind == PieceKind.Added)
        {
            var when = new MenuItem { Header = "Starts" };
            foreach (var (moment, label) in EffectPieces.Moments)
                when.Items.Add(EffectSocket.Item(label, null, () => { if (_store.Get(_id) is { } now) Connect(now, p, new PieceOutput(0, moment.ToString(), label, null), p, null, null); }));
            items.Add(when);
            if (AddedId(p) is { } id) items.Add(EffectSocket.Item("Open", "Shows this effect with its own pieces", () => OpenRequested?.Invoke(id)));
        }
        bool always = p.Kind == PieceKind.Root || (p.Kind == PieceKind.Module && effect.Modules.Any(m => m.Always && "module:" + m.Key == p.Key));
        if (p.Kind is PieceKind.Module or PieceKind.Added && !always) items.Add(EffectSocket.Item(p.Off ? "Switch On" : "Switch Off", null, () => Switch(p, p.Off)));
        items.Add(EffectSocket.Item("Show Settings", null, () => PieceChosen?.Invoke(p.Place)));
        if (!always) items.Add(EffectSocket.Item("Remove", p.Kind == PieceKind.Added ? "The effect itself stays in your project" : p.Kind == PieceKind.Module ? "Switches it off. Its settings are kept." : "What it was connected to gets its own value back", () => Remove(p)));
        Open(items);
    }

    // ------------------------------------------------------------------------------------------------ keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var p = Selected;
        Vector? way = e.Key switch { Key.Left => new(-1, 0), Key.Right => new(1, 0), Key.Up => new(0, -1), Key.Down => new(0, 1), _ => null };
        if (e.Key == Key.Escape && _drag != Drag.None)
        {
            if (_drag == Drag.Piece && p is not null) p.At -= _moved;
            Cancel();
        }
        else if (e.Key is Key.Delete or Key.Back && p is not null) Remove(p);
        else if (e.Key is Key.Enter && p is not null) PieceChosen?.Invoke(p.Place);
        else if (e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift)) OpenMenu(p, p?.Bounds.Center ?? ToWorld(new Rect(Bounds.Size).Center));
        else if (way is { } move && p is not null && e.KeyModifiers == KeyModifiers.Control) { p.At += move * 10; Place(p); }
        else if (way is { } to && e.KeyModifiers == KeyModifiers.None)
        {
            // The closest piece in that direction. Being off to the side counts double.
            var next = p is null ? _pieces.FirstOrDefault() : _pieces.Where(x => x != p).Select(x => (x, By: (Vector)(x.Bounds.Center - p.Bounds.Center)))
                .Where(x => x.By.X * to.X + x.By.Y * to.Y > 1).OrderBy(x => Math.Abs(x.By.X * to.X + x.By.Y * to.Y) + 2 * Math.Abs(x.By.X * to.Y + x.By.Y * to.X)).FirstOrDefault().x;
            if (next is not null) { _selected = next.Key; Hint?.Invoke($"{next.Title}. {next.Help}"); }
            InvalidateVisual();
        }
        else return;
        e.Handled = true;
    }

    protected override void OnGotFocus(GotFocusEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }
}
