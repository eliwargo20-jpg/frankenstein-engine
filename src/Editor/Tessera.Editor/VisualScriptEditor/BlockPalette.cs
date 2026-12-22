using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.VisualScripting;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>
/// The block palette: every available block, grouped by category, drawn exactly like on the canvas. Pressing a block starts
/// dragging a copy onto the canvas. Variables and custom blocks of the open script appear in their categories.
/// </summary>
public sealed class BlockPalette : Control
{
    /// <param name="Variable">Name of the variable, list or dictionary the entry stands for: it has a checkbox and a menu.</param>
    private sealed record Entry(string? Header, BlockNode? Template, LNode? Layout, double Y, string Help, BlockVariable? Variable = null)
    {
        public Rect Check => new(10, Layout!.Bounds.Center.Y - 7.5, 15, 15);
    }

    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, double> _categoryY = new(StringComparer.Ordinal);
    private string _filter = "";
    private double _height = 100;
    private static readonly IBrush Background = Tokens.BackgroundAlt;

    public BlockLayout Layout { get; } = new();
    public BlockScriptDocument? Document { get; private set; }

    /// <summary>Raised when a block is pressed: (copy of the template, pointer event).</summary>
    public event Action<BlockNode, PointerPressedEventArgs>? DragStarted;
    /// <summary>Raised when the checkbox of a variable, list or dictionary is clicked (its name).</summary>
    public event Action<string>? ShowToggled;
    /// <summary>Raised when a variable, list or dictionary is right-clicked (its name).</summary>
    public event Action<string>? VariableMenuRequested;
    /// <summary>Raised with the description of the block under the pointer (or null).</summary>
    public event Action<string?>? HelpChanged;

    public void SetDocument(BlockScriptDocument? doc)
    {
        Document = doc;
        Layout.Document = doc;
        Rebuild();
    }

    /// <summary>Categories that beginners don't see until they turn on Advanced Mode. Scripts that use them still work.</summary>
    public static readonly IReadOnlySet<string> AdvancedCategories =
        new HashSet<string> { BlockCategories.Physics, BlockCategories.Motion3D, BlockCategories.Dictionaries, BlockCategories.Vectors, BlockCategories.Objects, BlockCategories.Tiles, BlockCategories.Code };

    private bool _showAdvanced = true;
    public bool ShowAdvanced
    {
        get => _showAdvanced;
        set { if (_showAdvanced != value) { _showAdvanced = value; Rebuild(); } }
    }

    public void SetFilter(string filter)
    {
        _filter = filter.Trim();
        Rebuild();
    }

    /// <summary>Y offset of a category's header (to scroll to it).</summary>
    public double OffsetOf(string category) => _categoryY.GetValueOrDefault(category);

    public void Rebuild()
    {
        _entries.Clear();
        _categoryY.Clear();
        double y = 8;
        foreach (var (category, templates) in Templates())
        {
            var visible = templates.Where(t => Matches(t.Help, t.Node)).ToList();
            if (visible.Count == 0 && (_filter.Length > 0 || category is not (BlockCategories.Variables or BlockCategories.Lists or BlockCategories.Functions))) continue;
            _categoryY[category] = y;
            _entries.Add(new Entry(category, null, null, y, ""));
            y += 26;
            foreach (var (node, help) in visible)
            {
                var l = Layout.Build(node);
                double top = l.Shape == BlockShape.Hat ? y + BlockLayout.HatBump : y;
                var variable = node.Block == "variables.get" && node.Inputs.TryGetValue("variable", out var named)
                    ? Document?.Variables.FirstOrDefault(v => v.Name == named.Literal?.AsText()) : null;
                BlockLayout.Place(l, variable is null ? 10 : 33, top);
                _entries.Add(new Entry(null, node, l, y, help, variable));
                y = l.Bounds.Bottom + 10;
            }
            if (visible.Count == 0)
            {
                _entries.Add(new Entry(category switch
                {
                    BlockCategories.Variables => "  (use 'Make a Variable' above)",
                    BlockCategories.Lists => "  (use 'Make a List' above)",
                    BlockCategories.Dictionaries => "  (use 'Make a Dictionary' above)",
                    BlockCategories.Code => "  (none: this project has no C# extensions)",
                    _ => "  (use 'Make a Block' above)",
                }, null, null, y, ""));
                y += 24;
            }
            y += 8;
        }
        _height = y + 20;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private bool Matches(string help, BlockNode node)
    {
        if (_filter.Length == 0) return true;
        var def = BlockLibrary.Default.Get(node.Block);
        return node.Block.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || (def?.Label.Contains(_filter, StringComparison.OrdinalIgnoreCase) ?? false)
            || (node.Function?.Contains(_filter, StringComparison.OrdinalIgnoreCase) ?? false)
            || (node.Parameter?.Contains(_filter, StringComparison.OrdinalIgnoreCase) ?? false)
            || help.Contains(_filter, StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<(string Category, List<(BlockNode Node, string Help)> Items)> Templates()
    {
        var byCategory = BlockLibrary.Default.All.GroupBy(d => d.Category).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var category in BlockCategories.Order)
        {
            if (!ShowAdvanced && AdvancedCategories.Contains(category)) continue;
            var items = new List<(BlockNode, string)>();
            if (category == BlockCategories.Variables)
            {
                var names = Document is null ? [] : Document.Variables.Where(v => v.Container == BlockType.None).Select(v => v.Name).ToList();
                foreach (var name in names.Take(200))
                {
                    var get = new BlockNode("variables.get");
                    get.Inputs["variable"] = new BlockArg(BlockValue.Text(name));
                    items.Add((get, $"The value of variable '{name}'. The checkbox shows it on the screen while the game runs. Right-click to rename or delete it."));
                }
                if (names.Count > 0)
                    foreach (var id in new[] { "variables.set", "variables.change", "variables.show", "variables.hide" })
                    {
                        var n = new BlockNode(id);
                        n.Inputs["variable"] = new BlockArg(BlockValue.Text(names[0]));
                        items.Add((n, BlockLibrary.Default.Get(id)?.Description ?? ""));
                    }
            }
            else if (category is BlockCategories.Lists or BlockCategories.Dictionaries)
            {
                // Like variables: the blocks appear once the script has a list (or dictionary) to use them on.
                var kind = category == BlockCategories.Lists ? BlockType.List : BlockType.Dictionary;
                var mine = Document is null ? [] : Document.Variables.Where(v => v.Container == kind).Select(v => v.Name).ToList();
                var lists = Document is null ? [] : Document.Variables.Where(v => v.IsList).Select(v => v.Name).ToList();
                var plain = Document is null ? [] : Document.Variables.Where(v => v.Container == BlockType.None).Select(v => v.Name).ToList();
                foreach (var name in mine.Take(200))
                {
                    var get = new BlockNode("variables.get");
                    get.Inputs["variable"] = new BlockArg(BlockValue.Text(name));
                    items.Add((get, (kind == BlockType.List ? $"Everything in list '{name}' as one text." : $"Everything in dictionary '{name}' as one text.") + " The checkbox shows it on the screen while the game runs. Right-click to rename or delete it."));
                }
                if (mine.Count > 0 && byCategory.TryGetValue(category, out var containerBlocks))
                    foreach (var d in containerBlocks)
                    {
                        var n = new BlockNode(d.Id);
                        foreach (var input in d.Inputs)
                        {
                            var pick = input.Kind switch
                            {
                                InputKind.List => lists.FirstOrDefault(),
                                InputKind.Dictionary => mine.FirstOrDefault(),
                                InputKind.Variable => plain.FirstOrDefault(),
                                _ => null,
                            };
                            if (pick is not null) n.Inputs[input.Name] = new BlockArg(BlockValue.Text(pick));
                        }
                        items.Add((n, d.Description));
                    }
            }
            else if (category == BlockCategories.Functions)
            {
                if (Document is not null)
                    foreach (var f in Document.Functions)
                    {
                        items.Add((new BlockNode("functions.call") { Function = f.Name }, $"Runs your custom block '{f.Name}'."));
                        foreach (var p in f.Parameters)
                            items.Add((new BlockNode("functions.parameter") { Parameter = p.Name }, $"Parameter '{p.Name}' of '{f.Name}' (use inside its definition)."));
                    }
                if (Document?.Functions.Count > 0) items.Add((new BlockNode("functions.return"), BlockLibrary.Default.Get("functions.return")?.Description ?? ""));
            }
            else if (byCategory.TryGetValue(category, out var defs))
            {
                foreach (var d in defs) items.Add((new BlockNode(d.Id), d.Description));
            }
            yield return (category, items);
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(Math.Max(220, _entries.Where(e => e.Layout is not null).Select(e => e.Layout!.Bounds.Right + 10).DefaultIfEmpty(220).Max()), _height);

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Background, new Rect(Bounds.Size));
        foreach (var e in _entries)
        {
            if (e.Header is { } h)
            {
                bool isCategory = !h.StartsWith(' ');
                var color = isCategory ? new SolidColorBrush(BlockLayout.ColorOf(h)) : (IBrush)Tokens.Muted;
                if (isCategory) ctx.DrawEllipse(color, null, new Point(16, e.Y + 9), 6, 6);
                var ft = new FormattedText(h, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Inter, Segoe UI, sans-serif", FontStyle.Normal, isCategory ? FontWeight.Bold : FontWeight.Normal), isCategory ? 13 : 11,
                    isCategory ? Brushes.White : Tokens.Muted);
                ctx.DrawText(ft, new Point(isCategory ? 28 : 10, e.Y));
            }
            else if (e.Layout is { } l)
            {
                Layout.Paint(ctx, l);
                if (e.Variable is { } v) PaintCheck(ctx, e.Check, v.Show);
            }
        }
    }

    private static void PaintCheck(DrawingContext ctx, Rect r, bool on)
    {
        ctx.DrawRectangle(on ? Tokens.Text : Tokens.Background, new Pen(Tokens.Muted, 1.2), r, 3, 3);
        if (!on) return;
        var pen = new Pen(Tokens.Background, 2, lineCap: PenLineCap.Round);
        ctx.DrawLine(pen, new Point(r.X + 3.5, r.Y + 8), new Point(r.X + 6.5, r.Y + 11));
        ctx.DrawLine(pen, new Point(r.X + 6.5, r.Y + 11), new Point(r.X + 11.5, r.Y + 4.5));
    }

    private Entry? HitCheck(Point p) => _entries.FirstOrDefault(e => e.Variable is not null && e.Check.Inflate(4).Contains(p));

    /// <summary>Where a variable's checkbox and block are, for tests. Null when the palette doesn't show it.</summary>
    public (Rect Check, Rect Block)? VariableAt(string name) => _entries.FirstOrDefault(e => e.Variable?.Name == name) is { } e ? (e.Check, e.Layout!.Bounds) : null;

    /// <summary>Where the first block with this definition id is. Null when the palette doesn't show it.</summary>
    public Rect? BlockAt(string id) => _entries.FirstOrDefault(e => e.Template?.Block == id)?.Layout?.Bounds;

    private Entry? Hit(Point p) => _entries.FirstOrDefault(e => e.Layout is { } l && l.Bounds.Contains(p));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var properties = e.GetCurrentPoint(this).Properties;
        var check = HitCheck(e.GetPosition(this));
        if (properties.IsRightButtonPressed && (check ?? Hit(e.GetPosition(this))) is { Variable: { } v })
        {
            VariableMenuRequested?.Invoke(v.Name);
            e.Handled = true;
        }
        if (!properties.IsLeftButtonPressed) return;
        if (check is not null)
        {
            ShowToggled?.Invoke(check.Variable!.Name);
            e.Handled = true;
        }
        else if (Hit(e.GetPosition(this)) is { Template: { } t })
        {
            DragStarted?.Invoke(t.Clone(), e);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var hit = HitCheck(e.GetPosition(this)) ?? Hit(e.GetPosition(this));
        HelpChanged?.Invoke(hit?.Help);
        Cursor = hit is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        HelpChanged?.Invoke(null);
    }
}
