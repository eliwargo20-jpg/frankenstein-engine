using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Tessera.VisualScripting;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>A laid-out input slot (literal field, dropdown, variable picker, or a nested value block).</summary>
public sealed class LInput
{
    public required LNode Owner { get; init; }
    public required string Name { get; init; }
    public BlockInput? Definition { get; init; }
    public BlockType Type { get; init; } = BlockType.Any;
    public bool IsVariable { get; init; }
    /// <summary>What the slot picks: List or Dictionary, or None for a plain variable.</summary>
    public BlockType Container => Definition?.Kind switch { InputKind.List => BlockType.List, InputKind.Dictionary => BlockType.Dictionary, _ => BlockType.None };
    public bool IsDropdown { get; init; }
    public LNode? Child { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Shown while the slot is empty: an empty screen element means the script's own object.</summary>
    public string Placeholder => Definition?.Suggest == BlockSuggestion.ScreenElement ? "me" : "";
    public Rect Bounds { get; set; }
}

/// <summary>A label word or an input on a block's header row.</summary>
public sealed class LItem
{
    public string? Text { get; init; }
    public LInput? Input { get; init; }
    public Rect Bounds { get; set; }
}

/// <summary>A nested stack of a C-block.</summary>
public sealed class LBranch
{
    public required string Name { get; init; }
    public required List<BlockNode> List { get; init; }
    public List<LNode> Blocks { get; } = new();
    /// <summary>Label shown above this branch (e.g. "else"), or null.</summary>
    public string? Label { get; init; }
    /// <summary>Top-left of the slot where the first nested block goes.</summary>
    public Point SlotTop { get; set; }
    public double LabelY { get; set; }
}

/// <summary>A laid-out block. Positions are canvas coordinates (pixels at zoom 1).</summary>
public sealed class LNode
{
    public BlockNode? Node { get; init; }
    public BlockDefinition? Definition { get; init; }
    public BlockShape Shape { get; init; }
    public Color Color { get; init; }
    public List<LItem> Items { get; } = new();
    public List<LBranch> Branches { get; } = new();
    public Rect Bounds { get; set; }
    public double HeaderHeight { get; set; }
    /// <summary>Statement list containing this block (null for value blocks and hats).</summary>
    public List<BlockNode>? ContainingList { get; set; }
    /// <summary>The input this value block sits in (null for statements).</summary>
    public LInput? ParentInput { get; set; }
    /// <summary>True for the "define" header of a custom block.</summary>
    public bool IsDefineHeader { get; init; }
    public bool IsStatement => Shape is BlockShape.Stack or BlockShape.CBlock or BlockShape.Cap;
}

/// <summary>A laid-out script or custom block stack.</summary>
public sealed class LStack
{
    public BlockStack? Script { get; init; }
    public BlockFunction? Function { get; init; }
    public required List<BlockNode> Body { get; init; }
    /// <summary>Hat (script event or custom block "define" header), or null for a loose stack.</summary>
    public LNode? Header { get; set; }
    public List<LNode> Blocks { get; } = new();
    public Rect Bounds { get; set; }
    public Point Origin => Script?.Position is { } p ? new Point(p.X, p.Y) : Function is { } f ? new Point(f.Position.X, f.Position.Y) : default;
}

/// <summary>
/// Lays out and paints Scratch-style blocks. Shared by the canvas and the palette so blocks look the same everywhere.
/// </summary>
public sealed class BlockLayout
{
    public const double Pad = 8, RowHeight = 32, ValueHeight = 24, FieldHeight = 20, Indent = 16, ArmHeight = 16, HatBump = 14,
        EmptyBranch = 22, NotchX = 14, NotchW = 16, NotchH = 4, MinStatementWidth = 64;

    private static readonly Typeface Face = new("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface FieldFace = new("Inter, Segoe UI, sans-serif");
    private const double FontSize = 12.5;
    private readonly Dictionary<string, double> _widthCache = new();
    private readonly BlockLibrary _lib;

    public BlockLayout(BlockLibrary? lib = null) => _lib = lib ?? BlockLibrary.Default;

    /// <summary>The document whose custom blocks and variables label "call" blocks (may be null in the palette).</summary>
    public BlockScriptDocument? Document { get; set; }

    public double TextWidth(string text, bool field = false)
    {
        var key = (field ? "f:" : "l:") + text;
        if (_widthCache.TryGetValue(key, out var w)) return w;
        if (_widthCache.Count > 4096) _widthCache.Clear();
        w = MakeText(text, field ? FieldFace : Face, Brushes.White).Width;
        _widthCache[key] = w;
        return w;
    }

    private static FormattedText MakeText(string text, Typeface face, IBrush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, FontSize, brush);

    public static Color ColorOf(string category) => Color.Parse(BlockCategories.ColorOf(category));

    // ================================================================================================== layout

    public LStack LayoutStack(BlockStack script)
    {
        var s = new LStack { Script = script, Body = script.Body };
        if (script.Event is not null) s.Header = Build(script.Event);
        Arrange(s, new Point(script.Position.X, script.Position.Y));
        return s;
    }

    public LStack LayoutFunction(BlockFunction f)
    {
        var s = new LStack { Function = f, Body = f.Body, Header = BuildDefine(f) };
        Arrange(s, new Point(f.Position.X, f.Position.Y));
        return s;
    }

    private void Arrange(LStack s, Point origin)
    {
        double y = origin.Y, maxW = 0;
        if (s.Header is { } h)
        {
            Place(h, origin.X, y);
            y = h.Bounds.Bottom;
            maxW = h.Bounds.Width;
        }
        foreach (var n in s.Body)
        {
            var l = Build(n);
            l.ContainingList = s.Body;
            Place(l, origin.X, y);
            s.Blocks.Add(l);
            y = l.Bounds.Bottom;
            maxW = Math.Max(maxW, l.Bounds.Width);
        }
        s.Bounds = new Rect(origin.X, origin.Y, Math.Max(maxW, 40), Math.Max(y - origin.Y, 20));
    }

    /// <summary>Builds a block's layout with coordinates relative to (0,0); <see cref="Place"/> moves it into position.</summary>
    public LNode Build(BlockNode node, bool isValue = false)
    {
        var def = _lib.Get(node.Block);
        var shape = def?.Shape ?? (isValue && node.IsDamaged ? BlockShape.Reporter : BlockShape.Stack);
        var category = def?.Category ?? BlockCategories.Debug;
        var l = new LNode { Node = node, Definition = def, Shape = shape, Color = ColorOf(category) };

        // Header tokens: label words and inputs.
        var tokens = new List<(string? Text, LInput? Input)>();
        string label = def?.Label ?? $"? {node.Block}";
        string? elseLabel = null;
        if (def?.Control == BlockControl.IfElse && label.Contains(" / ")) { elseLabel = label[(label.IndexOf(" / ", StringComparison.Ordinal) + 3)..]; label = label[..label.IndexOf(" / ", StringComparison.Ordinal)]; }

        if (node.IsDamaged) tokens.Add(("damaged block, kept as it is", null));
        else if (def?.Control == BlockControl.CallFunction)
        {
            var fn = Document?.Functions.FirstOrDefault(f => string.Equals(f.Name, node.Function, StringComparison.OrdinalIgnoreCase));
            tokens.Add((node.Function ?? "?", null));
            if (fn is not null)
                foreach (var p in fn.Parameters)
                    tokens.Add((null, MakeInput(l, node, p.Name, null, p.Type)));
            if (fn is not null && fn.Returns != BlockType.None) l = new LNode { Node = node, Definition = def, Shape = fn.Returns == BlockType.Boolean ? BlockShape.Boolean : BlockShape.Reporter, Color = l.Color };
            if (fn is not null && fn.Returns != BlockType.None)
            {
                tokens.Clear();
                tokens.Add((node.Function ?? "?", null));
                foreach (var p in fn.Parameters) tokens.Add((null, MakeInput(l, node, p.Name, null, p.Type)));
            }
        }
        else if (def?.Control == BlockControl.GetParameter) tokens.Add((node.Parameter ?? "?", null));
        else if (def?.Control == BlockControl.GetVariable)
            tokens.Add((node.Inputs.TryGetValue("variable", out var v) && v.Literal is { } lit ? lit.AsText() : "variable", null));
        else
        {
            int pos = 0;
            while (pos < label.Length)
            {
                int open = label.IndexOf('{', pos);
                if (open < 0) { AddWords(tokens, label[pos..]); break; }
                AddWords(tokens, label[pos..open]);
                int close = label.IndexOf('}', open);
                if (close < 0) { AddWords(tokens, label[open..]); break; }
                var name = label[(open + 1)..close];
                var input = def?.FindInput(name);
                tokens.Add((null, MakeInput(l, node, name, input, input?.Type ?? BlockType.Any)));
                pos = close + 1;
            }
        }

        isValue = l.Shape is BlockShape.Reporter or BlockShape.Boolean;
        double x = isValue ? (l.Shape == BlockShape.Boolean ? Pad + 6 : Pad + 2) : Pad;
        double itemsH = 0;
        foreach (var (text, input) in tokens)
        {
            if (text is not null)
            {
                var w = TextWidth(text);
                l.Items.Add(new LItem { Text = text, Bounds = new Rect(x, 0, w, 16) });
                x += w + 5;
                itemsH = Math.Max(itemsH, 16);
            }
            else if (input is not null)
            {
                Size size;
                if (input.Child is { } child) size = child.Bounds.Size;
                else
                {
                    var tw = TextWidth(input.Text.Length > 0 ? input.Text : input.Placeholder.Length > 0 ? input.Placeholder : " ", field: true);
                    size = new Size(Math.Max(input.Type == BlockType.Boolean && !input.IsDropdown ? 30 : 22, tw + (input.IsDropdown || input.IsVariable ? 22 : 12)), FieldHeight);
                }
                input.Bounds = new Rect(x, 0, size.Width, size.Height);
                l.Items.Add(new LItem { Input = input, Bounds = input.Bounds });
                x += size.Width + 5;
                itemsH = Math.Max(itemsH, size.Height);
            }
        }
        double width = x - 5 + (isValue ? (l.Shape == BlockShape.Boolean ? Pad + 6 : Pad + 2) : Pad);
        double top = shape == BlockShape.Hat ? HatBump : 0;
        double header = isValue ? Math.Max(ValueHeight, itemsH + 6) : Math.Max(RowHeight, itemsH + 10);
        l.HeaderHeight = top + header;
        foreach (var item in l.Items)
        {
            var b = item.Bounds;
            item.Bounds = new Rect(b.X, top + (header - b.Height) / 2, b.Width, b.Height);
            if (item.Input is { } inp) inp.Bounds = item.Bounds;
        }

        // C-block branches.
        double y = l.HeaderHeight;
        double maxW = Math.Max(width, isValue ? 0 : MinStatementWidth);
        if (def is not null && def.Branches.Count > 0)
        {
            for (int i = 0; i < def.Branches.Count; i++)
            {
                var name = def.Branches[i];
                if (!node.Branches.TryGetValue(name, out var list)) { list = new List<BlockNode>(); node.Branches[name] = list; }
                string? blabel = i > 0 ? (elseLabel ?? name) : null;
                var br = new LBranch { Name = name, List = list, Label = blabel };
                if (blabel is not null)
                {
                    br.LabelY = y;
                    y += 26;
                    maxW = Math.Max(maxW, Pad + TextWidth(blabel) + Pad);
                }
                br.SlotTop = new Point(Indent, y);
                double by = y;
                foreach (var child in list)
                {
                    var cl = Build(child);
                    cl.ContainingList = list;
                    Place(cl, Indent, by);
                    br.Blocks.Add(cl);
                    by = cl.Bounds.Bottom;
                    maxW = Math.Max(maxW, Indent + cl.Bounds.Width);
                }
                y = Math.Max(by, y + EmptyBranch);
                l.Branches.Add(br);
            }
            y += ArmHeight;
        }
        l.Bounds = new Rect(0, 0, maxW, y);
        return l;
    }

    private static void AddWords(List<(string?, LInput?)> tokens, string text)
    {
        var t = text.Trim();
        if (t.Length > 0) tokens.Add((t, null));
    }

    private LInput MakeInput(LNode owner, BlockNode node, string name, BlockInput? def, BlockType type)
    {
        var input = new LInput
        {
            Owner = owner, Name = name, Definition = def, Type = type,
            IsVariable = def?.Kind is InputKind.Variable or InputKind.List or InputKind.Dictionary, IsDropdown = def?.Kind == InputKind.Dropdown,
        };
        if (node.Inputs.TryGetValue(name, out var arg))
        {
            if (arg.Node is { } child)
            {
                var cl = Build(child, isValue: true);
                cl.ParentInput = input;
                input.Child = cl;
            }
            else input.Text = arg.Literal?.AsText() ?? "";
        }
        else input.Text = def?.Default.AsText() ?? "";
        return input;
    }

    private LNode BuildDefine(BlockFunction f)
    {
        var color = ColorOf(BlockCategories.Functions);
        var l = new LNode { Shape = BlockShape.Hat, Color = color, IsDefineHeader = true };
        double x = Pad;
        var words = new List<string> { "define", f.Name };
        foreach (var p in f.Parameters) words.Add($"({p.Name})");
        if (f.Returns != BlockType.None) words.Add($"→ {f.Returns.ToString().ToLowerInvariant()}");
        if (f.Instant || f.Returns != BlockType.None) words.Add("⚡");
        foreach (var w in words)
        {
            var tw = TextWidth(w);
            l.Items.Add(new LItem { Text = w, Bounds = new Rect(x, HatBump + (RowHeight - 16) / 2, tw, 16) });
            x += tw + 5;
        }
        l.HeaderHeight = HatBump + RowHeight;
        l.Bounds = new Rect(0, 0, Math.Max(x + Pad, 120), l.HeaderHeight);
        return l;
    }

    /// <summary>Moves a node (and everything inside it) so its top-left is at (x, y).</summary>
    public static void Place(LNode l, double x, double y)
    {
        var dx = x - l.Bounds.X;
        var dy = y - l.Bounds.Y;
        Offset(l, dx, dy);
    }

    private static void Offset(LNode l, double dx, double dy)
    {
        l.Bounds = l.Bounds.Translate(new Vector(dx, dy));
        foreach (var item in l.Items)
        {
            item.Bounds = item.Bounds.Translate(new Vector(dx, dy));
            if (item.Input is { } inp)
            {
                inp.Bounds = item.Bounds;
                if (inp.Child is { } child) Offset(child, item.Bounds.X - child.Bounds.X, item.Bounds.Y - child.Bounds.Y);
            }
        }
        foreach (var br in l.Branches)
        {
            br.SlotTop = new Point(br.SlotTop.X + dx, br.SlotTop.Y + dy);
            br.LabelY += dy;
            foreach (var b in br.Blocks) Offset(b, dx, dy);
        }
    }

    // ================================================================================================== painting

    public void Paint(DrawingContext ctx, LNode l, Func<LNode, bool>? isError = null, LNode? selected = null)
    {
        // Black blocks; the outline shows the category. Around it, a white line marks the selected block, a dashed one a mistake.
        var geometry = Outline(l);
        if (ReferenceEquals(l, selected)) ctx.DrawGeometry(null, SelectedPen, geometry);
        else if (isError?.Invoke(l) == true) ctx.DrawGeometry(null, ErrorPen, geometry);
        ctx.DrawGeometry(Tokens.Background, new Pen(new SolidColorBrush(l.Color), 2), geometry);

        foreach (var item in l.Items)
        {
            if (item.Text is not null)
                ctx.DrawText(MakeText(item.Text, Face, Brushes.White), new Point(item.Bounds.X, item.Bounds.Y + (item.Bounds.Height - 16) / 2));
            else if (item.Input is { } inp)
            {
                if (inp.Child is { } child) { Paint(ctx, child, isError, selected); continue; }
                PaintField(ctx, inp, l.Color);
            }
        }
        foreach (var br in l.Branches)
        {
            if (br.Label is not null)
                ctx.DrawText(MakeText(br.Label, Face, Brushes.White), new Point(l.Bounds.X + Pad, br.LabelY + 5));
            foreach (var b in br.Blocks) Paint(ctx, b, isError, selected);
        }
    }

    private static readonly IPen SelectedPen = new Pen(Tokens.Text, 7);
    private static readonly IPen ErrorPen = new Pen(Tokens.Text, 7, new DashStyle([0.6, 0.6], 0));

    private static void PaintField(DrawingContext ctx, LInput inp, Color blockColor)
    {
        var r = inp.Bounds;
        var shape = inp.IsVariable || inp.IsDropdown ? new RectangleGeometry(r, 5, 5)
            : inp.Type == BlockType.Boolean ? Hexagon(r)
            : new RectangleGeometry(r, r.Height / 2, r.Height / 2);
        ctx.DrawGeometry(Tokens.Elevated, new Pen(new SolidColorBrush(blockColor, 0.75), 1), shape);
        var text = inp.Text;
        if (text.Length > 0 || inp.Type != BlockType.Boolean)
        {
            var ft = text.Length > 0 ? MakeText(text, FieldFace, Tokens.Text) : MakeText(inp.Placeholder, FieldFace, Tokens.Muted);
            ctx.DrawText(ft, new Point(r.X + 6, r.Y + (r.Height - ft.Height) / 2));
        }
        if (inp.IsVariable || inp.IsDropdown)
        {
            var ax = r.Right - 12;
            var ay = r.Y + r.Height / 2 - 2;
            var arrow = new StreamGeometry();
            using (var g = arrow.Open()) { g.BeginFigure(new Point(ax, ay), true); g.LineTo(new Point(ax + 7, ay)); g.LineTo(new Point(ax + 3.5, ay + 4)); g.EndFigure(true); }
            ctx.DrawGeometry(Brushes.White, null, arrow);
        }
    }

    /// <summary>The block's silhouette: notched stack blocks, C-shapes, hat caps, round reporters, pointed booleans.</summary>
    public static Geometry Outline(LNode l)
    {
        var b = l.Bounds;
        switch (l.Shape)
        {
            case BlockShape.Reporter:
                return new RectangleGeometry(b, b.Height / 2, b.Height / 2);
            case BlockShape.Boolean:
                return Hexagon(b);
        }
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            double x = b.X, y = b.Y, w = b.Width, r = 5;
            bool hat = l.Shape == BlockShape.Hat;
            bool cap = l.Shape == BlockShape.Cap;
            double top = hat ? y + HatBump : y;
            double headerBottom = y + l.HeaderHeight;

            // Top edge (with a notch for stack blocks, a rounded cap for hats).
            if (hat)
            {
                s.BeginFigure(new Point(x, top), true);
                s.ArcTo(new Point(x + Math.Min(90, w * 0.6), top), new Size(Math.Min(90, w * 0.6) / 2, HatBump * 1.3), 0, false, SweepDirection.Clockwise);
                s.LineTo(new Point(x + w - r, top));
            }
            else
            {
                s.BeginFigure(new Point(x, y + r), true);
                s.ArcTo(new Point(x + r, y), new Size(r, r), 0, false, SweepDirection.Clockwise);
                s.LineTo(new Point(x + NotchX, y));
                s.LineTo(new Point(x + NotchX + 3, y + NotchH));
                s.LineTo(new Point(x + NotchX + NotchW - 3, y + NotchH));
                s.LineTo(new Point(x + NotchX + NotchW, y));
                s.LineTo(new Point(x + w - r, y));
            }
            s.ArcTo(new Point(x + w, top + r), new Size(r, r), 0, false, SweepDirection.Clockwise);

            // Right edge down to the end of the header, then around each branch (C-blocks).
            double cursor = headerBottom;
            s.LineTo(new Point(x + w, cursor - r));
            s.ArcTo(new Point(x + w - r, cursor), new Size(r, r), 0, false, SweepDirection.Clockwise);
            foreach (var br in l.Branches)
            {
                double slotTop = br.SlotTop.Y;
                if (br.Label is not null)
                {
                    // the middle arm (e.g. "else") spans the full width
                    s.LineTo(new Point(x + Indent + NotchX + NotchW, cursor));
                    s.LineTo(new Point(x + Indent, cursor));
                    s.LineTo(new Point(x + Indent, br.LabelY));
                    s.LineTo(new Point(x + w - r, br.LabelY));
                    s.ArcTo(new Point(x + w, br.LabelY + r), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    s.LineTo(new Point(x + w, slotTop - r));
                    s.ArcTo(new Point(x + w - r, slotTop), new Size(r, r), 0, false, SweepDirection.Clockwise);
                }
                // inner notch (where the first nested block snaps)
                s.LineTo(new Point(x + Indent + NotchX + NotchW, slotTop));
                s.LineTo(new Point(x + Indent + NotchX + NotchW - 3, slotTop + NotchH));
                s.LineTo(new Point(x + Indent + NotchX + 3, slotTop + NotchH));
                s.LineTo(new Point(x + Indent + NotchX, slotTop));
                s.LineTo(new Point(x + Indent, slotTop));
                double branchBottom = br.Blocks.Count > 0 ? br.Blocks[^1].Bounds.Bottom : slotTop + EmptyBranch;
                cursor = branchBottom;
                s.LineTo(new Point(x + Indent, cursor));
            }
            if (l.Branches.Count > 0)
            {
                // bottom arm
                s.LineTo(new Point(x + w - r, cursor));
                s.ArcTo(new Point(x + w, cursor + r), new Size(r, r), 0, false, SweepDirection.Clockwise);
                cursor = b.Bottom;
                s.LineTo(new Point(x + w, cursor - r));
                s.ArcTo(new Point(x + w - r, cursor), new Size(r, r), 0, false, SweepDirection.Clockwise);
            }
            else
            {
                cursor = b.Bottom;
            }
            // Bottom edge (with the tab that fits the next block's notch, except caps).
            if (!cap)
            {
                s.LineTo(new Point(x + NotchX + NotchW, cursor));
                s.LineTo(new Point(x + NotchX + NotchW - 3, cursor + NotchH));
                s.LineTo(new Point(x + NotchX + 3, cursor + NotchH));
                s.LineTo(new Point(x + NotchX, cursor));
            }
            s.LineTo(new Point(x + r, cursor));
            s.ArcTo(new Point(x, cursor - r), new Size(r, r), 0, false, SweepDirection.Clockwise);
            s.EndFigure(true);
        }
        return g;
    }

    private static Geometry Hexagon(Rect r)
    {
        var g = new StreamGeometry();
        double h = r.Height / 2;
        using (var s = g.Open())
        {
            s.BeginFigure(new Point(r.X, r.Y + h), true);
            s.LineTo(new Point(r.X + h, r.Y));
            s.LineTo(new Point(r.Right - h, r.Y));
            s.LineTo(new Point(r.Right, r.Y + h));
            s.LineTo(new Point(r.Right - h, r.Bottom));
            s.LineTo(new Point(r.X + h, r.Bottom));
            s.EndFigure(true);
        }
        return g;
    }
}
