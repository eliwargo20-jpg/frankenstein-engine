using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Indentation;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Tessera.Editor.CodeEditor;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>
/// The text side of the Visual Scripts workspace: block code with highlighting, folding, search, completion, explanations
/// and underlined mistakes. It only edits text; <see cref="BlockWorkspace"/> turns the text into the program.
/// </summary>
public sealed class BlockCodeView : UserControl
{
    private readonly TextEditor _editor = new()
    {
        ShowLineNumbers = true,
        FontFamily = Tokens.Mono,
        FontSize = 13,
        Background = Tokens.Background,
        Foreground = Tokens.Text,
        LineNumbersForeground = Tokens.Muted,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = Tokens.Warning, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _banner;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly SquiggleRenderer _squiggles;
    private readonly FoldingManager _folding;
    private IReadOnlyList<BlockCodeIssue> _issues = [];
    private IReadOnlyList<BlockCodeToken> _tokens = [];
    private CompletionWindow? _completion;
    private bool _loading;

    /// <summary>Raised shortly after the user stopped typing.</summary>
    public event Action? Edited;
    /// <summary>Raised on every change of the text.</summary>
    public event Action? Typed;
    /// <summary>Raised when the user gives up broken code for the last working version.</summary>
    public event Action? RevertRequested;

    /// <summary>The program the code stands for, for completion of its variables and custom blocks.</summary>
    public BlockScriptDocument? Program { get; set; }

    public BlockCodeView()
    {
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.IndentationSize = 4;
        _editor.Options.HighlightCurrentLine = true;
        _editor.Options.EnableHyperlinks = _editor.Options.EnableEmailHyperlinks = false;
        _editor.TextArea.TextView.CurrentLineBackground = Tokens.BackgroundAlt;
        _editor.TextArea.SelectionBrush = Tokens.Tint(Tokens.AccentHex, 0.3);
        _editor.TextArea.IndentationStrategy = new Indenter();
        _editor.TextArea.TextView.LineTransformers.Add(new Colorizer(this));
        _squiggles = new SquiggleRenderer(_editor, () => _issues.Select(i => new Squiggle(i.Line, i.Column, i.Length, i.Severity == IssueSeverity.Error)));
        _editor.TextArea.TextView.BackgroundRenderers.Add(_squiggles);
        _folding = FoldingManager.Install(_editor.TextArea);
        foreach (var margin in _editor.TextArea.LeftMargins.OfType<FoldingMargin>())
        {
            margin.SetValue(FoldingMargin.FoldingMarkerBrushProperty, Tokens.Muted);
            margin.SetValue(FoldingMargin.FoldingMarkerBackgroundBrushProperty, Tokens.Background);
            margin.SetValue(FoldingMargin.SelectedFoldingMarkerBrushProperty, Tokens.Accent);
            margin.SetValue(FoldingMargin.SelectedFoldingMarkerBackgroundBrushProperty, Tokens.Background);
        }
        SearchPanel.Install(_editor);

        _editor.TextChanged += (_, _) =>
        {
            _tokens = BlockCode.Tokenize(_editor.Text);
            UpdateFolding();
            if (_loading) return;
            _timer.Stop();
            _timer.Start();
            Typed?.Invoke();
        };
        _timer.Tick += (_, _) => Flush();
        _editor.TextArea.TextEntered += OnTextEntered;
        _editor.TextArea.TextEntering += (_, e) =>
        {
            // A character that can't be part of a name ends the suggestions without taking one.
            if (_completion is not null && e.Text is { Length: > 0 } t && !char.IsLetterOrDigit(t[0]) && t[0] is not ('_' or '.')) _completion.Close();
        };
        _editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Space || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            e.Handled = true;
            ShowCompletion();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _editor.PointerHover += OnHover;
        _editor.PointerHoverStopped += (_, _) => ToolTip.SetIsOpen(_editor, false);
        ToolTip.SetShowDelay(_editor, int.MaxValue); // opened by OnHover only
        ToolTip.SetPlacement(_editor, PlacementMode.Pointer);

        var revert = new Button { Content = "Go back to the working code", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(revert, "Replaces this text with the last version without mistakes (Ctrl+Z brings the text back)");
        revert.Click += (_, _) => RevertRequested?.Invoke();
        var dock = new DockPanel();
        DockPanel.SetDock(revert, Dock.Right);
        dock.Children.Add(revert);
        dock.Children.Add(_message);
        _banner = new Border { Background = Tokens.Tint(Tokens.WarningHex, 0.15), Padding = new Thickness(10, 6), IsVisible = false, Child = dock };
        var root = new DockPanel();
        DockPanel.SetDock(_banner, Dock.Top);
        root.Children.Add(_banner);
        root.Children.Add(_editor);
        Content = root;
    }

    public TextEditor TextEditor => _editor;
    public string Text => _editor.Text;
    /// <summary>The user typed something that <see cref="Edited"/> has not been raised for yet.</summary>
    public bool HasPendingEdit => _timer.IsEnabled;
    public bool CanUndo => _editor.CanUndo;
    public bool CanRedo => _editor.CanRedo;
    public void Undo() => _editor.Undo();
    public void Redo() => _editor.Redo();
    /// <summary>The explanation above the code, or null when there is none.</summary>
    public string? Message => _banner.IsVisible ? _message.Text : null;

    /// <summary>Shows another program. The text undo history starts again.</summary>
    public void Load(string text)
    {
        _completion?.Close();
        _timer.Stop();
        _loading = true;
        _editor.Text = text;
        _editor.Document.UndoStack.ClearAll();
        _editor.ScrollToHome();
        _loading = false;
        ShowIssues([]);
        ShowMessage(null);
    }

    /// <summary>Replaces the text as an edit that the user can undo.</summary>
    public void Replace(string text)
    {
        if (text == _editor.Text) return;
        int line = _editor.TextArea.Caret.Line;
        _editor.Document.Replace(0, _editor.Document.TextLength, text);
        _editor.TextArea.Caret.Line = Math.Min(line, _editor.Document.LineCount);
        _editor.TextArea.Caret.BringCaretToView();
    }

    /// <summary>Hands over an edit that is still waiting for a pause in typing.</summary>
    public void Flush()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        Edited?.Invoke();
    }

    /// <summary>Forgets an edit that is still waiting. The text stays; changing it in a hidden view makes the text control fail to draw.</summary>
    public void DropPendingEdit()
    {
        _completion?.Close();
        _timer.Stop();
    }

    public void ShowIssues(IReadOnlyList<BlockCodeIssue> issues)
    {
        _issues = issues;
        _squiggles.Refresh();
    }

    public void ShowMessage(string? message)
    {
        _message.Text = message;
        _banner.IsVisible = message is not null;
    }

    public void GoTo(int line, int column)
    {
        _completion?.Close();
        if (line < 1 || line > _editor.Document.LineCount) return;
        var l = _editor.Document.GetLineByNumber(line);
        _editor.CaretOffset = Math.Min(l.Offset + Math.Max(column - 1, 0), l.EndOffset);
        _editor.ScrollTo(line, column);
        _editor.TextArea.Focus();
    }

    /// <summary>Puts the keyboard into the text, after a view that was just shown has been laid out.</summary>
    public void FocusText() => Dispatcher.UIThread.Post(() => _editor.TextArea.Focus(), DispatcherPriority.Loaded);

    // ================================================================================================ folding

    private void UpdateFolding()
    {
        var folds = new List<NewFolding>();
        var open = new Stack<BlockCodeToken>();
        foreach (var t in _tokens)
        {
            if (t.Kind == BlockCodeTokenKind.Comment && t.EndLine > t.Line) folds.Add(new NewFolding(t.Start, t.Start + t.Length) { Name = "/* … */" });
            if (t.Kind != BlockCodeTokenKind.Symbol) continue;
            if (t.Text == "{") open.Push(t);
            else if (t.Text == "}" && open.TryPop(out var from) && t.Line > from.Line) folds.Add(new NewFolding(from.Start, t.Start + 1) { Name = "{ … }" });
        }
        _folding.UpdateFoldings(folds.OrderBy(f => f.StartOffset), -1);
    }

    // ================================================================================================ explanations

    private BlockCodeToken? TokenAt(int offset)
    {
        int low = 0, high = _tokens.Count - 1;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            var t = _tokens[mid];
            if (offset < t.Start) high = mid - 1;
            else if (offset >= t.Start + t.Length) low = mid + 1;
            else return t;
        }
        return null;
    }

    private void OnHover(object? sender, PointerEventArgs e)
    {
        if (_editor.GetPositionFromPoint(e.GetPosition(_editor)) is not { } at) return;
        if (Explain(_editor.Document.GetOffset(at.Location)) is not { } text) return;
        ToolTip.SetTip(_editor, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        ToolTip.SetIsOpen(_editor, true);
    }

    /// <summary>What the word at a place in the text means: its mistake if it has one, else the help of the block.</summary>
    public string? Explain(int offset)
    {
        foreach (var i in _issues)
            if (SquiggleRenderer.SegmentOf(_editor.Document, new Squiggle(i.Line, i.Column, i.Length, true)) is { } s && offset >= s.StartOffset && offset < s.EndOffset)
                return i.Hint is null ? i.Message : i.Message + "\n" + i.Hint;
        if (TokenAt(offset) is not { } t) return null;
        if (t.Kind == BlockCodeTokenKind.Keyword) return KeywordHelp.GetValueOrDefault(t.Text);
        if (t.Kind == BlockCodeTokenKind.Block) return BlockLibrary.Default.Get(t.Text) is { } d ? Help(d) : null;
        if (t.Kind != BlockCodeTokenKind.Name) return null;
        if (Previous(t)?.Text == "when" && BlockLibrary.Default.All.FirstOrDefault(d => d.Shape == BlockShape.Hat && BlockCode.EventName(d.Id) == t.Text) is { } hat) return Help(hat);
        if (Program?.Functions.FirstOrDefault(f => Same(f.Name, t.Text)) is { } f)
            return $"Custom block {BlockCode.Name(f.Name)}({string.Join(", ", f.Parameters.Select(p => $"{BlockCode.Name(p.Name)}: {p.Type.ToString().ToLowerInvariant()}"))})" + (f.Returns == BlockType.None ? "" : $" that reports a {f.Returns.ToString().ToLowerInvariant()}");
        if (Program?.Variables.FirstOrDefault(v => Same(v.Name, t.Text)) is { } v)
            return $"{(v.IsList ? "List" : "Variable")} of {v.Scope switch { VariableScope.Scene => "the scene", VariableScope.Global => "the whole game", _ => "this object" }}. It starts as {(v.Default.AsText().Length == 0 ? "empty" : v.Default.AsText())}.";
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Help(BlockDefinition d) => $"{BlockCode.Signature(d)}\n{d.Description}".TrimEnd();

    private BlockCodeToken? Previous(BlockCodeToken token)
    {
        BlockCodeToken? last = null;
        foreach (var t in _tokens)
        {
            if (t.Start >= token.Start) break;
            if (t.Kind != BlockCodeTokenKind.Comment) last = t;
        }
        return last;
    }

    private static readonly Dictionary<string, string> KeywordHelp = new()
    {
        ["script"] = "The name of this script.", ["description"] = "What this script is for.", ["note"] = "A note on the canvas of the block editor.",
        ["var"] = "Makes a variable: var score = 0. A list is written with [ ]: var items = [\"key\"].",
        ["scene"] = "scene var: the variable is shared by every script in the scene.", ["global"] = "global var: the variable is shared by the whole game.",
        ["define"] = "Makes a custom block: define jump(height: number) { ... }", ["returns"] = "The custom block reports a value of this type.",
        ["instant"] = "The custom block runs in one go, without waiting for the screen.",
        ["when"] = "Runs the steps inside when the event happens.", ["loose"] = "Blocks that are not under an event. They never run.",
        ["if"] = "Runs the steps inside only if the answer is true.", ["else"] = "Runs these steps when the answer above is false.",
        ["repeat"] = "repeat 10 runs the steps ten times; repeat until runs them until the answer is true.", ["until"] = "Goes on until the answer is true.",
        ["forever"] = "Runs the steps again and again, once per frame.", ["wait"] = "wait 1 pauses this script for a second; wait until pauses it until the answer is true.",
        ["stop"] = "Ends this script.", ["return"] = "Ends a custom block and reports a value.", ["_"] = "Leaves an input at its starting value.",
        ["and"] = "True when both sides are true.", ["or"] = "True when at least one side is true.", ["not"] = "Turns true into false and false into true.",
    };

    // ================================================================================================ completion

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not { Length: > 0 } text) return;
        if (text == "}") Outdent();
        if (_completion is null && (char.IsLetter(text[0]) || text[0] == '.')) ShowCompletion();
        if (_completion is not null && Word() is { } word && BlockCode.Keywords.Contains(_editor.Document.GetText(word))) _completion.Close(); // Enter after a whole word starts a new line
    }

    private void Outdent()
    {
        var line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
        if (_editor.Document.GetText(line).Trim() == "}") _editor.TextArea.IndentationStrategy!.IndentLine(_editor.Document, line);
    }

    /// <summary>The name in front of the caret, with its dots.</summary>
    private TextSegment? Word()
    {
        int end = _editor.CaretOffset, start = end;
        while (start > 0 && (char.IsLetterOrDigit(_editor.Document.GetCharAt(start - 1)) || _editor.Document.GetCharAt(start - 1) is '_' or '.')) start--;
        return start == end ? null : new TextSegment { StartOffset = start, EndOffset = end };
    }

    /// <summary>Suggests what fits at the caret: events, steps or values.</summary>
    public void ShowCompletion()
    {
        _completion?.Close();
        int start = Word()?.StartOffset ?? _editor.CaretOffset;
        var items = Suggestions(start);
        if (items.Count == 0) return;
        var w = new CompletionWindow(_editor.TextArea) { StartOffset = start, EndOffset = _editor.CaretOffset, MinWidth = 320, CloseWhenCaretAtBeginning = false };
        foreach (var i in items) w.CompletionList.CompletionData.Add(i);
        w.Closed += (_, _) => { if (_completion == w) _completion = null; };
        _completion = w;
        w.Show();
        if (start < _editor.CaretOffset)
        {
            w.CompletionList.SelectItem(_editor.Document.GetText(start, _editor.CaretOffset - start));
            if (w.CompletionList.CurrentList is { Count: 0 }) w.Close();
        }
    }

    /// <summary>The suggestions for a word that starts at <paramref name="offset"/>.</summary>
    public IReadOnlyList<ICompletionData> Suggestions(int offset)
    {
        if (TokenAt(Math.Max(offset - 1, 0)) is { Kind: BlockCodeTokenKind.Text or BlockCodeTokenKind.Comment } inside && offset < inside.Start + inside.Length + (inside.Kind == BlockCodeTokenKind.Comment ? 1 : 0)) return [];
        var before = _tokens.Where(t => t.Start < offset && t.Kind is not (BlockCodeTokenKind.Comment or BlockCodeTokenKind.End)).ToList();
        int depth = before.Count(t => t.Is("{")) - before.Count(t => t.Is("}"));
        var last = before.Count > 0 ? before[^1] : null;
        var line = _editor.Document.GetLineByOffset(offset);
        bool first = last is null || last.Start < line.Offset || last.Is("{");
        var list = new List<ICompletionData>();
        var blocks = BlockLibrary.Default.All;

        if (last?.Is("when") == true)
        {
            foreach (var d in blocks.Where(d => d.Shape == BlockShape.Hat)) list.Add(new Suggestion(BlockCode.EventName(d.Id), BlockCode.Example(d)["when ".Length..], Help(d)));
            return list;
        }
        if (first && depth <= 0)
        {
            foreach (var d in blocks.Where(d => d.Shape == BlockShape.Hat)) list.Add(new Suggestion("when " + BlockCode.EventName(d.Id), BlockCode.Example(d), Help(d)));
            list.Add(new Suggestion("var", "var name = 0", KeywordHelp["var"]));
            list.Add(new Suggestion("scene var", "scene var name = 0", KeywordHelp["scene"]));
            list.Add(new Suggestion("global var", "global var name = 0", KeywordHelp["global"]));
            list.Add(new Suggestion("define", "define name(input: number) {\n}", KeywordHelp["define"]));
            list.Add(new Suggestion("note", "note \"\"", KeywordHelp["note"]));
            return list;
        }
        if (first)
        {
            foreach (var (name, code) in new[]
                     {
                         ("if", "if true {\n}"), ("if else", "if true {\n} else {\n}"), ("repeat", "repeat 10 {\n}"), ("repeat until", "repeat until true {\n}"),
                         ("forever", "forever {\n}"), ("wait", "wait 1"), ("wait until", "wait until true"), ("stop", "stop"), ("return", "return 0"),
                     })
                list.Add(new Suggestion(name, code, KeywordHelp[name.Split(' ')[^1]]));
        }
        else foreach (var word in new[] { "and", "or", "not", "true", "false" }) list.Add(new Suggestion(word, word, KeywordHelp.GetValueOrDefault(word) ?? "Yes or no."));

        if (Program is { } p)
        {
            foreach (var v in p.Variables.Concat(p.Functions.SelectMany(f => f.Locals)).DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
                if (!first || !v.IsList) list.Add(new Suggestion(BlockCode.Name(v.Name), BlockCode.Name(v.Name) + (first ? " = " : ""), v.IsList ? "List" : "Variable"));
            if (!first)
                foreach (var name in p.Functions.SelectMany(f => f.Parameters).Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase)) list.Add(new Suggestion(BlockCode.Name(name), BlockCode.Name(name), "Input of a custom block"));
            foreach (var f in p.Functions.Where(f => first || f.Returns != BlockType.None))
                list.Add(new Suggestion(BlockCode.Name(f.Name), $"{BlockCode.Name(f.Name)}({string.Join(", ", f.Parameters.Select(x => $"{BlockCode.Name(x.Name)}: {(x.Type is BlockType.Text ? "\"\"" : x.Type is BlockType.Boolean ? "true" : "0")}"))})", "Custom block"));
        }
        foreach (var d in blocks)
            if ((first ? d.IsStatement : d.IsExpression) && d.Category != BlockCategories.Functions && d.Control == BlockControl.None && BlockCode.Signature(d) is var s && !s.StartsWith('@'))
                list.Add(new Suggestion(d.Id, BlockCode.Example(d) is var code && code.StartsWith(d.Id, StringComparison.Ordinal) ? code : s[..s.IndexOf('(')] + "()", Help(d)));
        return list;
    }

    public sealed class Suggestion(string text, string code, string help) : ICompletionData
    {
        public string Code => code;
        public IImage? Image => null;
        public string Text => text;
        public object Content => new TextBlock { Text = text, FontFamily = Tokens.Mono, FontSize = 12, Foreground = Tokens.Text }; // a plain string stays invisible in the list
        public object Description => help;
        public double Priority => 0;

        public void Complete(TextArea area, ISegment segment, EventArgs e)
        {
            var doc = area.Document;
            var line = doc.GetLineByOffset(segment.Offset);
            var indent = doc.GetText(TextUtilities.GetWhitespaceAfter(doc, line.Offset));
            int at = segment.Offset;
            doc.Replace(segment, code.Replace("\n", "\n" + indent));
            // The caret goes to the first thing to fill in: inside ( ) or at the end of the first line.
            int open = code.IndexOf('('), end = code.IndexOf('\n');
            area.Caret.Offset = at + (open >= 0 && (end < 0 || open < end) && code[open + 1] != ')' ? open + 1 : end < 0 ? code.Length : end);
        }
    }

    // ================================================================================================ text

    /// <summary>A new line keeps the indentation; it goes one step in after "{" and one step out for "}".</summary>
    private sealed class Indenter : IIndentationStrategy
    {
        public void IndentLine(TextDocument document, DocumentLine line)
        {
            if (line.PreviousLine is not { } previous) return;
            var above = document.GetText(previous);
            int indent = above.Length - above.TrimStart(' ').Length;
            if (above.TrimEnd().EndsWith('{')) indent += 4;
            if (document.GetText(line).TrimStart().StartsWith('}')) indent = Math.Max(0, indent - 4);
            document.Replace(TextUtilities.GetWhitespaceAfter(document, line.Offset), new string(' ', indent));
        }

        public void IndentLines(TextDocument document, int beginLine, int endLine)
        {
            for (int i = beginLine; i <= endLine; i++) IndentLine(document, document.GetLineByNumber(i));
        }
    }

    private sealed class Colorizer(BlockCodeView owner) : DocumentColorizingTransformer
    {
        // Black and white, so kinds differ in weight and slant as well as brightness.
        private static readonly (IBrush Brush, FontWeight Weight, FontStyle Style) Keyword = (Tokens.Text, FontWeight.Bold, FontStyle.Normal),
            Block = (Tokens.Text, FontWeight.Normal, FontStyle.Normal), Number = (Tokens.Warning, FontWeight.Normal, FontStyle.Normal),
            Text = (Tokens.Muted, FontWeight.Normal, FontStyle.Italic), Comment = (Tokens.Subtle, FontWeight.Normal, FontStyle.Italic);

        protected override void ColorizeLine(DocumentLine line)
        {
            var tokens = owner._tokens;
            int low = 0, high = tokens.Count; // first token that ends after the start of the line
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (tokens[mid].Start + tokens[mid].Length <= line.Offset) low = mid + 1;
                else high = mid;
            }
            for (int i = low; i < tokens.Count && tokens[i].Start < line.EndOffset; i++)
            {
                var t = tokens[i];
                (IBrush Brush, FontWeight Weight, FontStyle Style)? look = t.Kind switch
                {
                    BlockCodeTokenKind.Keyword => Keyword,
                    BlockCodeTokenKind.Text => Text,
                    BlockCodeTokenKind.Number => Number,
                    BlockCodeTokenKind.Comment => Comment,
                    BlockCodeTokenKind.Block => Block,
                    BlockCodeTokenKind.Name when i + 1 < tokens.Count && tokens[i + 1].Is("(") => Block,
                    _ => null,
                };
                int start = Math.Max(t.Start, line.Offset), end = Math.Min(t.Start + t.Length, line.EndOffset);
                if (look is { } l && end > start)
                    ChangeLinePart(start, end, e =>
                    {
                        e.TextRunProperties.SetForegroundBrush(l.Brush);
                        e.TextRunProperties.SetTypeface(new Typeface(e.TextRunProperties.Typeface.FontFamily, l.Style, l.Weight));
                    });
            }
        }
    }
}
