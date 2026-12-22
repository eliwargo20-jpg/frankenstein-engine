using System.Numerics;
using Tessera.Drawings;
using Tessera.Editor.Drawings.Tools;

namespace Tessera.Editor.Drawings;

/// <summary>What the tools draw with. Shared by all of them, so a color stays when you change the tool.</summary>
public sealed class DrawOptions
{
    public DrawPaint Fill = DrawPaint.Solid(new(0x4C, 0x97, 0xFF));
    public DrawStroke Stroke = new(Rgba.Black, 4);
    public float BrushSize = 12, Hardness = 0.9f, Opacity = 1, Steady = 0.3f;
    public int PencilSize = 1, EraserSize = 20, Tolerance = 24;
    public bool FillEverywhere;
    public float Corner;
    public int Sides = 6, Points = 5;
    public float StarDepth = 0.5f;
    public string Font = "Arial";
    public float FontSize = 32;
    public bool Bold, Italic;
    public AreaShape Area;
}

public enum AreaShape { Rectangle, Ellipse, Freehand }

/// <summary>
/// The drawing that is open and everything the tools and panels share: the costume, layer and shapes that are selected, the tool
/// and its options, and the commands of buttons, menus and keys. It has no controls.
/// </summary>
public sealed class DrawingEditor
{
    /// <summary>Copied shapes or pixels. Kept in the program only, for all drawings.</summary>
    private static List<DrawItem>? _copiedItems;
    private static (PixelImage Part, int X, int Y)? _copiedPixels;

    public DrawingStore Store { get; }
    public DrawOptions Options { get; } = new();
    public IReadOnlyList<DrawTool> Tools { get; }
    private DrawTool _tool;
    private readonly Dictionary<CostumeKind, DrawTool> _lastTool = new();

    public string? Id { get; private set; }
    public string? CostumeId { get; private set; }
    public string? LayerId { get; private set; }
    /// <summary>Ids of the selected shapes.</summary>
    public IReadOnlyCollection<string> Selection => _selection;
    private readonly HashSet<string> _selection = new(StringComparer.Ordinal);
    /// <summary>The selected pixels, or null when the whole layer is free to paint.</summary>
    public PixelMask? Mask { get; private set; }

    /// <summary>The drawing changed.</summary>
    public event Action? Changed;
    /// <summary>Something else was selected, or another tool or option was chosen.</summary>
    public event Action? StateChanged;
    /// <summary>Tells the person why something didn't happen, or what did.</summary>
    public event Action<string>? Said;

    public DrawingEditor(DrawingStore store)
    {
        Store = store;
        Tools = DrawTool.All(this);
        _tool = Tools[0];
        store.Changed += id => { if (id == Id) { Fix(); Changed?.Invoke(); } };
    }

    // ------------------------------------------------------------------------------------------------ what is open

    public Drawing? Drawing => Store.Get(Id);
    public Costume? Costume => Drawing?.Costume(CostumeId);
    public int CostumeIndex => Costume is { } c ? Drawing!.Costumes.IndexOf(c) : -1;
    public DrawLayer? Layer => Costume?.Layer(LayerId);
    public CostumeKind Kind => Costume?.Kind ?? CostumeKind.Vector;
    /// <summary>The selected shapes, from back to front.</summary>
    public IReadOnlyList<DrawItem> SelectedItems => Costume?.Layers.SelectMany(l => l.Items).Where(i => _selection.Contains(i.Id)).ToList() ?? [];
    public DrawBox? SelectionBounds => new DrawGroupItem(SelectedItems).Bounds;

    public void Open(string? id)
    {
        if (id == Id && Drawing is not null) return;
        _tool.Leave();
        Id = Store.Get(id) is null ? null : id;
        CostumeId = Drawing?.Costumes[0].Id;
        LayerId = Costume?.Layers[^1].Id;
        ClearSelection();
        PickTool();
        StateChanged?.Invoke();
        Changed?.Invoke();
    }

    public void SelectCostume(string id)
    {
        if (id == CostumeId || Drawing?.Costume(id) is null) return;
        _tool.Leave();
        CostumeId = id;
        LayerId = Costume!.Layers[^1].Id;
        ClearSelection();
        PickTool();
        StateChanged?.Invoke();
    }

    public void SelectLayer(string id)
    {
        if (Costume?.Layer(id) is null || id == LayerId) return;
        _tool.Leave();
        LayerId = id;
        ClearSelection();
        StateChanged?.Invoke();
    }

    private void ClearSelection()
    {
        _selection.Clear();
        Mask = null;
        _floating = null;
    }

    /// <summary>After undo, what was selected may be gone.</summary>
    private void Fix()
    {
        if (Drawing is not { } d) return;
        if (d.Costume(CostumeId) is null) { CostumeId = d.Costumes[0].Id; ClearSelection(); PickTool(); }
        if (Costume!.Layer(LayerId) is null) LayerId = Costume.Layers[^1].Id;
        if (_selection.Count > 0 && _selection.RemoveWhere(i => Costume.Item(i) is null) > 0) StateChanged?.Invoke();
        if (Mask is { } m && (m.Width, m.Height) != (d.Width, d.Height)) { Mask = null; _floating = null; }
    }

    // ------------------------------------------------------------------------------------------------ tools

    public DrawTool Tool
    {
        get => _tool;
        set
        {
            if (value == _tool || !value.Fits(Kind)) return;
            _tool.Leave();
            _tool = value;
            _lastTool[Kind] = value;
            StateChanged?.Invoke();
        }
    }

    public T Get<T>() where T : DrawTool => Tools.OfType<T>().First();

    private void PickTool()
    {
        if (_tool.Fits(Kind)) return;
        _tool = _lastTool.GetValueOrDefault(Kind) ?? Tools.First(t => t.Fits(Kind) && t.IsFirst);
    }

    /// <summary>Changes an option of the tools and shows it.</summary>
    public void Set(Action<DrawOptions> change) { change(Options); StateChanged?.Invoke(); }

    public void Say(string text) => Said?.Invoke(text);

    // ------------------------------------------------------------------------------------------------ changing the drawing

    public void Edit(string text, Action<Costume> edit, string? key = null)
    {
        if (Costume is { } c) Store.Edit(Id!, text, c.Id, d => edit(d.Costume(c.Id)!), key);
    }

    public void EditDrawing(string text, Action<Drawing> edit, string? key = null) { if (Id is not null) Store.Edit(Id, text, null, edit, key); }

    /// <summary>The layer to draw on, or null after saying why it can't be.</summary>
    public DrawLayer? Writable()
    {
        if (Layer is not { } l) return null;
        if (l.Locked) { Say($"\"{l.Name}\" is locked. Unlock it in the Layers list to draw on it."); return null; }
        if (!l.Visible) { Say($"\"{l.Name}\" is hidden. Show it in the Layers list to draw on it."); return null; }
        return l;
    }

    public void Select(IEnumerable<string> ids)
    {
        _selection.Clear();
        _selection.UnionWith(ids);
        if (_selection.Count > 0 && Costume?.Layers.FirstOrDefault(l => l.Items.Any(i => _selection.Contains(i.Id))) is { } on) LayerId = on.Id;
        StateChanged?.Invoke();
    }

    public void SelectPixels(PixelMask? mask)
    {
        Mask = mask?.Bounds() is null ? null : mask;
        _floating = null;
        StateChanged?.Invoke();
    }

    public void SelectAll()
    {
        if (Drawing is not { } d) return;
        if (Kind == CostumeKind.Bitmap) { Tool = Get<AreaTool>(); SelectPixels(PixelMask.Of(new(0, 0, d.Width, d.Height), d.Width, d.Height)); return; }
        Tool = Get<SelectTool>();
        Select(Costume!.Layers.Where(l => l is { Visible: true, Locked: false }).SelectMany(l => l.Items).Select(i => i.Id));
    }

    /// <summary>Before a new shape is made. Selected pixels stay, because they limit where it is painted.</summary>
    public void SelectNoShapes() { if (_selection.Count > 0) Select([]); }

    public void SelectNone() { ClearSelection(); StateChanged?.Invoke(); }

    /// <summary>Puts changed shapes in the place of those with the same id.</summary>
    public static void Replace(Costume costume, IEnumerable<DrawItem> items)
    {
        var by = items.ToDictionary(i => i.Id);
        foreach (var l in costume.Layers)
            for (int i = 0; i < l.Items.Count; i++)
                if (by.TryGetValue(l.Items[i].Id, out var now)) l.Items[i] = now;
    }

    /// <summary>Changes the selected shapes.</summary>
    public void EditSelection(string text, Action<DrawItem> edit, string? key = null)
    {
        if (_selection.Count == 0) return;
        Edit(text, c => { foreach (var i in c.Layers.SelectMany(l => l.Items).Where(i => _selection.Contains(i.Id))) edit(i); }, key);
    }

    /// <summary>Changes every shape with a fill and an outline in the selection, also in groups.</summary>
    public void EditPaths(string text, Action<DrawPathItem> edit, string? key = null) =>
        EditSelection(text, i => { foreach (var p in i.AndInside().OfType<DrawPathItem>()) edit(p); }, key);

    /// <summary>A copy of a pixel layer with a shape painted on it, inside the selected area.</summary>
    public PixelImage Painted(PixelImage below, DrawPathItem shape)
    {
        var made = below.Clone();
        if (Drawing is not { } d || shape.Bounds is not { } b) return made;
        var grow = b.Grow(shape.Stroke.Width * 3 + 2); // sharp corners reach further out
        var box = new PixelBox((int)grow.Min.X, (int)grow.Min.Y, (int)grow.Size.X + 2, (int)grow.Size.Y + 2).Inside(d.Width, d.Height);
        if (box.Width == 0 || box.Height == 0) return made;
        var part = DrawingRenderer.Render(box.Width, box.Height, c => { c.Translate(-box.X, -box.Y); DrawingRenderer.Draw(c, shape, d.Crisp); });
        for (int y = 0; y < part.Height; y++)
        for (int x = 0; x < part.Width; x++)
            if (part[x, y] is { A: > 0 } c && Mask?[box.X + x, box.Y + y] != false) made[box.X + x, box.Y + y] = c.Over(made[box.X + x, box.Y + y]);
        return made;
    }

    // ------------------------------------------------------------------------------------------------ colors

    /// <summary>A color was taken from the drawing.</summary>
    public event Action<Rgba>? ColorPicked;
    public void Picked(Rgba color) => ColorPicked?.Invoke(color);

    /// <summary>Asks for the words of a new text; null when it was cancelled.</summary>
    public Func<Task<string?>>? AskText { get; set; }

    public DrawPaint Fill => SelectedItems.SelectMany(i => i.AndInside()).Select(i => i switch { DrawPathItem p => p.Fill, DrawTextItem t => DrawPaint.Solid(t.Color), _ => null }).OfType<DrawPaint>().FirstOrDefault() ?? Options.Fill;
    public DrawStroke Stroke => SelectedItems.SelectMany(i => i.AndInside()).OfType<DrawPathItem>().FirstOrDefault()?.Stroke ?? Options.Stroke;

    public void SetFill(DrawPaint fill, string? key = null)
    {
        Options.Fill = fill;
        EditSelection("Fill color", i =>
        {
            foreach (var o in i.AndInside())
                if (o is DrawPathItem p) p.Fill = fill;
                else if (o is DrawTextItem t && fill.Kind != PaintKind.None) t.Color = fill.A;
        }, key);
        StateChanged?.Invoke();
    }

    public void SetStroke(DrawStroke stroke, string? key = null)
    {
        Options.Stroke = stroke;
        EditPaths("Outline", p => p.Stroke = stroke, key);
        StateChanged?.Invoke();
    }

    public void SwapColors()
    {
        var (fill, stroke) = (Fill, Stroke);
        SetFill(stroke.Visible ? DrawPaint.Solid(stroke.Color) : DrawPaint.None);
        SetStroke(fill.Kind == PaintKind.None ? stroke with { Width = 0 } : stroke with { Color = fill.A, Width = stroke.Width > 0 ? stroke.Width : 4 });
    }

    // ------------------------------------------------------------------------------------------------ commands

    public bool HasSelection => _selection.Count > 0 || Mask is not null;
    public bool CanPaste => Kind == CostumeKind.Vector ? _copiedItems is not null : _copiedPixels is not null;

    public void Delete()
    {
        if (_selection.Count > 0) Edit("Delete", c => { foreach (var l in c.Layers) l.Items.RemoveAll(i => _selection.Contains(i.Id)); });
        else if (Mask is { } m && Writable() is not null) { _floating = null; Edit("Delete pixels", _ => PixelTools.Cut(Layer!.Pixels!, m)); }
    }

    public void Copy()
    {
        if (_selection.Count > 0) _copiedItems = SelectedItems.Select(i => i.Clone()).ToList();
        else if (Kind == CostumeKind.Bitmap && Layer?.Pixels is { } p && (Mask ?? PixelMask.Of(new(0, 0, p.Width, p.Height), p.Width, p.Height)) is var m && m.Bounds() is { } b)
            _copiedPixels = (PixelTools.Cut(p, m, keep: true), b.X, b.Y);
        else return;
        StateChanged?.Invoke();
    }

    public void Cut() { if (HasSelection) { Copy(); Delete(); } }

    public void Paste()
    {
        if (Writable() is null || Drawing is not { } d) return;
        if (Kind == CostumeKind.Vector && _copiedItems is { } items) AddCopies(items, "Paste");
        else if (Kind == CostumeKind.Bitmap && _copiedPixels is { } p) Float(p.Part, new(p.X + p.Part.Width > d.Width ? 0 : p.X, p.Y + p.Part.Height > d.Height ? 0 : p.Y), "Paste");
    }

    public void Duplicate()
    {
        if (_selection.Count > 0) { if (Writable() is not null) AddCopies(SelectedItems, "Duplicate"); }
        else if (Mask is { } m && m.Bounds() is { } b && Writable() is { } l) Float(PixelTools.Cut(l.Pixels!, m, keep: true), new(b.X + 4, b.Y + 4), "Duplicate");
    }

    private void AddCopies(IEnumerable<DrawItem> items, string text)
    {
        var copies = items.Select(i => i.Copy()).ToList();
        foreach (var c in copies) c.Transform(Matrix3x2.CreateTranslation(8, 8));
        Edit(text, _ => Layer!.Items.AddRange(copies));
        Tool = Get<SelectTool>();
        Select(copies.Select(c => c.Id));
    }

    /// <summary>Moves the selected shapes to the front or back, or one place.</summary>
    public void Order(bool front, bool all)
    {
        Edit(front ? "Bring to front" : "Send to back", c =>
        {
            foreach (var items in c.Layers.Select(l => l.Items))
            {
                var mine = items.Where(i => _selection.Contains(i.Id)).ToList();
                if (mine.Count == 0) continue;
                if (all) { items.RemoveAll(mine.Contains); items.InsertRange(front ? items.Count : 0, mine); continue; }
                foreach (var i in front ? Enumerable.Reverse(mine) : mine)
                {
                    int at = items.IndexOf(i), to = at + (front ? 1 : -1);
                    if (to >= 0 && to < items.Count && !_selection.Contains(items[to].Id)) (items[at], items[to]) = (items[to], items[at]);
                }
            }
        });
    }

    public void Group()
    {
        if (_selection.Count < 2) return;
        var group = new DrawGroupItem(SelectedItems);
        Edit("Group", c =>
        {
            // The group takes the place of its topmost shape.
            var layer = c.Layers.Last(l => l.Items.Any(i => _selection.Contains(i.Id)));
            int at = layer.Items.FindLastIndex(i => _selection.Contains(i.Id)) + 1 - layer.Items.Count(i => _selection.Contains(i.Id));
            foreach (var l in c.Layers) l.Items.RemoveAll(i => _selection.Contains(i.Id));
            layer.Items.Insert(at, group);
        });
        Select([group.Id]);
    }

    public void Ungroup()
    {
        var groups = SelectedItems.OfType<DrawGroupItem>().ToList();
        if (groups.Count == 0) return;
        Edit("Ungroup", c =>
        {
            foreach (var l in c.Layers)
                for (int i = l.Items.Count - 1; i >= 0; i--)
                    if (l.Items[i] is DrawGroupItem g && _selection.Contains(g.Id))
                    {
                        foreach (var inside in g.Items) inside.Opacity *= g.Opacity;
                        l.Items.RemoveAt(i);
                        l.Items.InsertRange(i, g.Items);
                    }
        });
        Select(SelectedItems.Select(i => i.Id).Concat(groups.SelectMany(g => g.Items).Select(i => i.Id)).ToList());
    }

    public bool CanCombine => _selection.Count > 1 && SelectedItems.All(ShapeOps.HasArea);

    public void Combine(CombineMode mode)
    {
        if (!CanCombine) return;
        var made = ShapeOps.Combine(SelectedItems, mode);
        if (made.Count == 0) { Say("Nothing would be left: these shapes don't overlap."); return; }
        Edit(mode.ToString(), c =>
        {
            var layer = c.Layers.First(l => l.Items.Any(i => _selection.Contains(i.Id)));
            int at = layer.Items.FindIndex(i => _selection.Contains(i.Id));
            foreach (var l in c.Layers) l.Items.RemoveAll(i => _selection.Contains(i.Id));
            layer.Items.InsertRange(at, made);
        });
        Select(made.Select(i => i.Id));
    }

    /// <summary>Lines the selected shapes up with each other, or one alone with the canvas. -1 is left or top, 0 the middle, 1 right or bottom.</summary>
    public void Align(int? x, int? y)
    {
        if (SelectionBounds is not { } all || Drawing is not { } d) return;
        if (_selection.Count == 1) all = new(default, new(d.Width, d.Height));
        static float By(int side, float min, float max, float a, float b) => side < 0 ? min - a : side > 0 ? max - b : (min + max - a - b) / 2;
        EditSelection("Align", i =>
        {
            if (i.Bounds is { } b) i.Transform(Matrix3x2.CreateTranslation(x is { } h ? By(h, all.Min.X, all.Max.X, b.Min.X, b.Max.X) : 0, y is { } v ? By(v, all.Min.Y, all.Max.Y, b.Min.Y, b.Max.Y) : 0));
        });
    }

    /// <summary>Changes the selection, or everything on a pixel layer, around its middle.</summary>
    private void Transform(string text, Matrix3x2 around)
    {
        if (Kind == CostumeKind.Vector)
        {
            if (_selection.Count == 0) SelectAll();
            if (SelectionBounds is { } b) EditSelection(text, i => i.Transform(Matrix3x2.CreateTranslation(-b.Center) * around * Matrix3x2.CreateTranslation(b.Center)));
        }
        else if (Writable() is { Pixels: { } p })
        {
            bool whole = Mask is null;
            if (whole && p.Bounds() is { } all) SelectPixels(PixelMask.Of(all, p.Width, p.Height));
            if (Mask?.Bounds() is not { } b) return;
            var c = new Vector2(b.X + b.Width / 2f, b.Y + b.Height / 2f);
            // A quarter turn of an odd size would put pixels between pixels.
            if (around.M11 == 0 && (b.Width + b.Height) % 2 == 1) c += new Vector2(0.5f, 0);
            Lift(text);
            MoveFloating(text, Matrix3x2.CreateTranslation(-c) * around * Matrix3x2.CreateTranslation(c), null);
            DropFloating();
            if (whole) SelectNone();
        }
    }

    public void Flip(bool horizontal) => Transform(horizontal ? "Flip left and right" : "Flip up and down", Matrix3x2.CreateScale(horizontal ? -1 : 1, horizontal ? 1 : -1));
    public void TurnRight() => Transform("Turn right", new Matrix3x2(0, 1, -1, 0, 0, 0));

    /// <summary>Moves the selection with the arrow keys.</summary>
    public bool Nudge(Vector2 by)
    {
        if (_selection.Count > 0) EditSelection("Move", i => i.Transform(Matrix3x2.CreateTranslation(by)), "nudge");
        else if (Mask is not null && Writable() is not null) { Lift("Move pixels", "nudge"); MoveFloating("Move pixels", Matrix3x2.CreateTranslation(by), "nudge"); DropFloating(); }
        else return false;
        return true;
    }

    // ------------------------------------------------------------------------------------------------ selected pixels in the air

    /// <summary>
    /// Pixels that were lifted from their layer. While they are selected they can be moved, turned and stretched as often as you like without
    /// getting worse and without harming what is under them, because each time starts from the lifted ones.
    /// </summary>
    private sealed record Floating(string Layer, PixelImage Below, PixelImage Part, PixelImage Shape, Matrix3x2 Matrix, Matrix3x2 Kept, long[] Result);
    private Floating? _floating;

    private static long[] Stamps(PixelImage p) => Enumerable.Range(0, p.Columns * p.Rows).Select(i => p.Stamp(i % p.Columns, i / p.Columns)).ToArray();

    /// <summary>Takes the selected pixels up, unless they still are.</summary>
    public void Lift(string text, string? key = null)
    {
        if (Mask is not { } m || m.Bounds() is not { } b || Layer?.Pixels is not { } p) return;
        if (_floating is { } f && f.Layer == LayerId && f.Result.AsSpan().SequenceEqual(Stamps(p))) return;
        var below = p.Clone();
        var part = PixelTools.Cut(below, m);
        var shape = new PixelImage(b.Width, b.Height);
        for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) if (m[b.X + x, b.Y + y]) shape[x, y] = Rgba.White;
        var at = Matrix3x2.CreateTranslation(b.X, b.Y);
        _floating = new(LayerId!, below, part, shape, at, at, []);
    }

    /// <summary>Shows the lifted pixels somewhere else. <paramref name="by"/> counts from where they were at <see cref="Lift"/> or <see cref="DropFloating"/>.</summary>
    public void MoveFloating(string text, Matrix3x2 by, string? key)
    {
        if (_floating is not { } f || Drawing is not { } d) return;
        var matrix = f.Kept * by;
        if (d.Crisp || by is { M11: 1, M12: 0 }) matrix = matrix with { M31 = MathF.Round(matrix.M31), M32 = MathF.Round(matrix.M32) };
        Edit(text, _ =>
        {
            var p = f.Below.Clone();
            PixelTools.Paste(p, DrawingRenderer.Transform(f.Part, matrix, d.Width, d.Height, d.Crisp), 0, 0);
            Layer!.Pixels = p;
        }, key);
        var shape = DrawingRenderer.Transform(f.Shape, matrix, d.Width, d.Height, true);
        var mask = new PixelMask(d.Width, d.Height);
        if (shape.Bounds() is { } b) for (int y = b.Y; y < b.Bottom; y++) for (int x = b.X; x < b.Right; x++) if (shape[x, y].A >= 128) mask[x, y] = true;
        Mask = mask;
        _floating = f with { Matrix = matrix, Result = Stamps(Layer!.Pixels!) };
        StateChanged?.Invoke();
    }

    /// <summary>The next move counts from here.</summary>
    public void DropFloating() { if (_floating is { } f) _floating = f with { Kept = f.Matrix }; }

    /// <summary>Puts a picture on the layer, lifted and selected, so it can be moved first.</summary>
    public void Float(PixelImage part, Vector2 at, string text)
    {
        if (Writable() is not { Pixels: { } p }) return;
        var shape = new PixelImage(part.Width, part.Height);
        for (int y = 0; y < part.Height; y++) for (int x = 0; x < part.Width; x++) shape[x, y] = Rgba.White;
        var m = Matrix3x2.CreateTranslation(MathF.Round(at.X), MathF.Round(at.Y));
        Tool = Get<AreaTool>();
        _floating = new(LayerId!, p.Clone(), part, shape, m, m, []);
        MoveFloating(text, Matrix3x2.Identity, null);
    }

    // ------------------------------------------------------------------------------------------------ layers

    public void AddLayer()
    {
        if (Costume is not { } c || Drawing is not { } d) return;
        if (c.Layers.Count >= Tessera.Drawings.Drawing.MaxLayers) { Say($"A costume can have {Tessera.Drawings.Drawing.MaxLayers} layers at most."); return; }
        int n = c.Layers.Count + 1;
        while (c.Layers.Any(l => l.Name == $"Layer {n}")) n++;
        var made = new DrawLayer { Name = $"Layer {n}", Pixels = c.Kind == CostumeKind.Bitmap ? new PixelImage(d.Width, d.Height) : null };
        Edit("Add layer", o => o.Layers.Insert(o.Layers.FindIndex(l => l.Id == LayerId) + 1, made));
        SelectLayer(made.Id);
    }

    public void DuplicateLayer()
    {
        if (Layer is not { } l || Costume!.Layers.Count >= Tessera.Drawings.Drawing.MaxLayers) return;
        var copy = new Costume { Kind = Kind, Layers = { l } }.Copy("").Layers[0];
        copy.Name = l.Name + " copy";
        Edit("Duplicate layer", o => o.Layers.Insert(o.Layers.FindIndex(x => x.Id == l.Id) + 1, copy));
        SelectLayer(copy.Id);
    }

    public void DeleteLayer()
    {
        if (Costume is not { Layers.Count: > 1 } c) return;
        var gone = LayerId;
        int at = c.Layers.FindIndex(l => l.Id == gone);
        SelectLayer(c.Layers[at > 0 ? at - 1 : 1].Id);
        Edit("Delete layer", o => o.Layers.RemoveAll(l => l.Id == gone));
    }

    /// <summary>Moves a layer to another place, counted from the back.</summary>
    public void MoveLayer(string id, int to)
    {
        if (Costume is not { } c || c.Layers.FindIndex(l => l.Id == id) is not (>= 0 and var from) || from == (to = Math.Clamp(to, 0, c.Layers.Count - 1))) return;
        Edit("Move layer", o => { var l = o.Layers[from]; o.Layers.RemoveAt(from); o.Layers.Insert(to, l); });
        StateChanged?.Invoke();
    }

    public void EditLayer(string id, string text, Action<DrawLayer> edit, string? key = null)
    {
        Edit(text, c => { if (c.Layer(id) is { } l) edit(l); }, key);
        StateChanged?.Invoke();
    }

    /// <summary>Puts this layer into the one below it.</summary>
    public void MergeDown()
    {
        if (Costume is not { } c || Layer is not { } top || c.Layers.IndexOf(top) is not (> 0 and var at) || Drawing is not { } d) return;
        var below = c.Layers[at - 1];
        if (Kind == CostumeKind.Vector && (top.Blend != LayerBlend.Normal || below.Blend != LayerBlend.Normal || below.Opacity < 1))
        {
            Say("Shapes can't keep a layer's blending when it is merged. Set both layers to Normal, and the lower one to full opacity.");
            return;
        }
        Edit("Merge layers", o =>
        {
            var (t, b) = (o.Layers[at], o.Layers[at - 1]);
            if (o.Kind == CostumeKind.Bitmap)
            {
                b.Pixels = DrawingRenderer.Render(new Costume { Kind = CostumeKind.Bitmap, Layers = { b, t } }, d.Width, d.Height, d.Crisp);
                (b.Opacity, b.Blend, b.Visible) = (1, LayerBlend.Normal, true);
            }
            else if (t.Visible) b.Items.AddRange(t.Opacity < 1 ? [new DrawGroupItem(t.Items) { Opacity = t.Opacity }] : t.Items);
            o.Layers.RemoveAt(at);
        });
        StateChanged?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------ costumes

    public void AddCostume(CostumeKind kind)
    {
        if (Drawing is { } d) Insert([Tessera.Drawings.Costume.Empty(kind, d.FreeCostumeName("costume1"), d.Width, d.Height)], "Add costume");
    }

    public void Insert(IReadOnlyList<Costume> costumes, string text)
    {
        if (Drawing is not { } d || costumes.Count == 0) return;
        if (d.Costumes.Count + costumes.Count > Tessera.Drawings.Drawing.MaxCostumes) { Say($"A drawing can have {Tessera.Drawings.Drawing.MaxCostumes} costumes at most."); return; }
        if (SheetLayout.For(d.Costumes.Count + costumes.Count, d.Width, d.Height) is null) { Say("That many costumes of this size don't fit in one picture. Make a second drawing, or use a smaller canvas."); return; }
        int at = CostumeIndex + 1;
        EditDrawing(text, o =>
        {
            foreach (var c in costumes) { c.Name = o.FreeCostumeName(c.Name); o.Costumes.Insert(at++, c); }
        });
        SelectCostume(costumes[^1].Id);
    }

    public void DuplicateCostume() { if (Costume is { } c) Insert([c.Copy(c.Name)], "Duplicate costume"); }

    public void DeleteCostume()
    {
        if (Drawing is not { Costumes.Count: > 1 } d || CostumeId is not { } gone) return;
        int at = CostumeIndex;
        SelectCostume(d.Costumes[at > 0 ? at - 1 : 1].Id);
        EditDrawing("Delete costume", o => o.Costumes.RemoveAll(c => c.Id == gone));
    }

    public void RenameCostume(string id, string name)
    {
        if (name.Trim().Length > 0) EditDrawing("Rename costume", d => { if (d.Costume(id) is { } c) c.Name = d.FreeCostumeName(name, c); });
    }

    public void MoveCostume(string id, int to)
    {
        if (Drawing is not { } d || d.Costumes.FindIndex(c => c.Id == id) is not (>= 0 and var from) || from == (to = Math.Clamp(to, 0, d.Costumes.Count - 1))) return;
        EditDrawing("Move costume", o => { var c = o.Costumes[from]; o.Costumes.RemoveAt(from); o.Costumes.Insert(to, c); });
        StateChanged?.Invoke();
    }

    /// <summary>Makes a new costume of pixels that looks like this one. The original stays.</summary>
    public void ToPixels(Rgba background)
    {
        if (Costume is not { } c || Drawing is not { } d) return;
        var pixels = DrawingRenderer.Render(c, d.Width, d.Height, d.Crisp);
        if (background.A > 0)
            for (int y = 0; y < d.Height; y++) for (int x = 0; x < d.Width; x++) pixels[x, y] = pixels[x, y].Over(background);
        Insert([Tessera.Drawings.Costume.Of(pixels, c.Name + " pixels")], "Copy as pixels");
    }

    /// <summary>Makes a new costume of shapes by following the edges in this one. The original stays.</summary>
    public void ToShapes(int colors, bool smooth)
    {
        if (Costume is not { } c || Drawing is not { } d) return;
        var items = PixelTracer.Trace(DrawingRenderer.Render(c, d.Width, d.Height, d.Crisp), colors, smooth);
        if (items.Count == 0) { Say("There is nothing to trace yet: this costume is empty."); return; }
        var made = Tessera.Drawings.Costume.Empty(CostumeKind.Vector, c.Name + " shapes", d.Width, d.Height);
        made.Layers[0].Items.AddRange(items);
        Insert([made], "Copy as shapes");
    }
}
