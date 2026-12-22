using System.Text.Json.Nodes;
using Tessera.Validation;
using Kind = Tessera.VisualScripting.BlockCodeTokenKind;

namespace Tessera.VisualScripting;

/// <summary>What <see cref="BlockCode.Parse"/> read.</summary>
public sealed class BlockCodeResult
{
    /// <summary>The program, or null when the code can't be read. It can still have errors of meaning, such as an unknown variable.</summary>
    public BlockScriptDocument? Document { get; init; }
    /// <summary>Every problem, in the order of the text.</summary>
    public required IReadOnlyList<BlockCodeIssue> Issues { get; init; }
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
    /// <summary>Line and column of every script, custom block, variable and block, by its document path ("scripts[0].body[2]").</summary>
    public IReadOnlyDictionary<string, (int Line, int Column)> Places { get; init; } = new Dictionary<string, (int, int)>();

    /// <summary>The place of a document path, or of the closest thing around it.</summary>
    public (int Line, int Column) PlaceOf(string? path)
    {
        for (var p = path; !string.IsNullOrEmpty(p);)
        {
            if (Places.TryGetValue(p, out var place)) return place;
            int cut = Math.Max(p.LastIndexOf('.'), p.LastIndexOf('['));
            p = cut > 0 ? p[..cut] : null;
        }
        return (1, 1);
    }
}

public static partial class BlockCode
{
    /// <summary>Longest code that is read. Larger scripts have to be split.</summary>
    public const int MaxLength = 4_000_000;

    /// <summary>
    /// Reads block code. Ids, canvas positions and collapsed stacks are taken over from <paramref name="previous"/> (which is not
    /// changed), so editing the code does not move the blocks around.
    /// </summary>
    public static BlockCodeResult Parse(string text, BlockScriptDocument? previous = null, BlockLibrary? library = null) =>
        new Parser(library ?? BlockLibrary.Default, previous).Run(text);

    /// <summary>
    /// True when the code form holds everything in the document, so that going to code and back loses nothing. It is false for
    /// damaged documents only, for example one where two scripts share an id.
    /// </summary>
    public static bool CanShow(BlockScriptDocument doc, BlockLibrary? library = null) =>
        !doc.HasDamage && Parse(Print(doc, library), doc, library).Document is { } back && SameProgram(doc, back);

    /// <summary>True when two documents mean and show the same.</summary>
    public static bool SameProgram(BlockScriptDocument a, BlockScriptDocument b) => Comparable(a) == Comparable(b);

    /// <summary>The document as JSON without differences that have no meaning: empty branches and the line endings of comments.</summary>
    internal static string Comparable(BlockScriptDocument doc)
    {
        var root = doc.ToJson();
        Clean(root);
        return Serialization.Json.Format(root);

        static void Clean(JsonNode? node)
        {
            if (node is JsonArray items) { foreach (var i in items) Clean(i); return; }
            if (node is not JsonObject o) return;
            foreach (var (_, child) in o) Clean(child);
            if (o["branches"] is JsonObject branches)
            {
                foreach (var empty in branches.Where(b => b.Value is JsonArray { Count: 0 }).Select(b => b.Key).ToList()) branches.Remove(empty);
                if (branches.Count == 0) o.Remove("branches");
            }
            if (o["comment"] is JsonValue v && v.TryGetValue<string>(out var text)) o["comment"] = string.Join('\n', Lines(text));
        }
    }

    /// <summary>How a block is written with its input types: "movement.moveBy(dx: number, dy: number)".</summary>
    public static string Signature(BlockDefinition d) =>
        (d.Shape == BlockShape.Hat ? "when " + EventName(d.Id) : Id(d.Id)) +
        (d.Shape == BlockShape.Hat && d.Inputs.Count == 0 ? "" : $"({string.Join(", ", d.Inputs.Select(i => $"{Name(i.Name)}: {i.Type.ToString().ToLowerInvariant()}"))})");

    /// <summary>Ready-to-edit code for a block with its starting values, as it would look after dragging it from the palette.</summary>
    public static string Example(BlockDefinition d)
    {
        var node = new BlockNode(d.Id);
        foreach (var i in d.Inputs) node.Inputs[i.Name] = new BlockArg(i.Kind switch { InputKind.Variable => BlockValue.Text("score"), InputKind.List => BlockValue.Text("items"), InputKind.Dictionary => BlockValue.Text("table"), _ => i.Default });
        var doc = new BlockScriptDocument { Name = "x" };
        if (d.Shape == BlockShape.Hat) doc.Scripts.Add(new BlockStack { Event = node });
        else if (d.IsStatement) doc.Scripts.Add(new BlockStack { Event = null, Body = { node } });
        else
        {
            var debug = new BlockNode("debug.log");
            debug.Inputs["text"] = new BlockArg(node);
            doc.Scripts.Add(new BlockStack { Event = null, Body = { debug } });
        }
        var lines = Print(doc).TrimEnd().Split('\n')[2..]; // after the script line and a blank line
        if (d.Shape == BlockShape.Hat) return string.Join('\n', lines);
        var body = string.Join('\n', lines[1..^1].Select(l => l.Length > 4 ? l[4..] : ""));
        return d.IsStatement ? body : body["debug.log(".Length..^1];
    }

    /// <summary>Words from other languages, with what to write instead.</summary>
    private static readonly Dictionary<string, string> Foreign = new(StringComparer.Ordinal)
    {
        ["while"] = "Use \"repeat until\" with the opposite question, or \"forever\" with an \"if\" inside.",
        ["for"] = "Use \"repeat 10 { ... }\" to do something a number of times.",
        ["foreach"] = "Use \"repeat lists.length(items) { ... }\" and count with a variable.",
        ["let"] = "Make variables at the top of the script: var score = 0",
        ["const"] = "Make variables at the top of the script: var score = 0",
        ["int"] = "Variables have no type here: var score = 0",
        ["float"] = "Variables have no type here: var score = 0",
        ["double"] = "Variables have no type here: var score = 0",
        ["string"] = "Variables have no type here: var name = \"text\"",
        ["bool"] = "Variables have no type here: var ready = true",
        ["function"] = "Custom blocks are written: define name(input: number) { ... }",
        ["func"] = "Custom blocks are written: define name(input: number) { ... }",
        ["fn"] = "Custom blocks are written: define name(input: number) { ... }",
        ["def"] = "Custom blocks are written: define name(input: number) { ... }",
        ["void"] = "Custom blocks are written: define name(input: number) { ... }",
        ["public"] = "This is the block language. C# code goes in the Scripts folder (the Code workspace).",
        ["private"] = "This is the block language. C# code goes in the Scripts folder (the Code workspace).",
        ["class"] = "This is the block language. C# code goes in the Scripts folder (the Code workspace).",
        ["using"] = "This is the block language. C# code goes in the Scripts folder (the Code workspace).",
        ["import"] = "Nothing has to be imported here; every block is available.",
        ["elif"] = "Write \"} else if ... {\".",
        ["elseif"] = "Write \"} else if ... {\".",
        ["switch"] = "Use \"if ... { } else if ... { }\".",
        ["break"] = "Use \"repeat until\" to leave a loop, or \"stop\" to end this script.",
        ["continue"] = "Put the rest of the loop inside an \"if\".",
        ["async"] = "Scripts already run at the same time; use \"wait\" to pause one.",
        ["await"] = "Scripts already run at the same time; use \"wait\" to pause one.",
    };

    private static readonly Dictionary<string, string> OtherNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["print"] = "debug.log", ["log"] = "debug.log", ["echo"] = "debug.log", ["random"] = "math.random", ["sleep"] = "logic.wait",
        ["destroy"] = "scene.destroySelf", ["spawn"] = "scene.spawnCopy", ["move"] = "movement.moveBy", ["rotate"] = "transform.rotateBy",
    };

    private sealed class Stop : Exception;

    private sealed class Parser(BlockLibrary lib, BlockScriptDocument? previous)
    {
        private const int MaxErrors = 50;

        private sealed record Input(string? Name, BlockArg? Value, BlockCodeToken At, string? BareName);

        private readonly List<BlockCodeIssue> _issues = new();
        private readonly BlockScriptDocument _doc = new();
        private readonly List<BlockCodeToken> _tokens = new();
        private int _at, _depth, _unreadable;
        private BlockCodeToken? _last;
        private List<string> _stray = new();
        private HashSet<string> _params = new(StringComparer.OrdinalIgnoreCase);
        private List<string> _notes = new();
        private readonly List<string> _free = new();
        private readonly Dictionary<BlockStack, List<string>> _attached = new();
        private readonly Dictionary<object, (int, int)> _where = new(ReferenceEqualityComparer.Instance);
        private readonly List<(BlockNode Node, List<Input> Inputs)> _calls = new();

        // ---- entry

        public BlockCodeResult Run(string text)
        {
            if (text.Length > MaxLength)
                return Failed(new BlockCodeIssue(IssueSeverity.Error, VisualScriptIssueCodes.TooLarge, 1, 1, 1, $"This code is longer than {MaxLength} characters.", "Split the script into several scripts."));
            var comments = new List<BlockCodeToken>();
            foreach (var t in Lex(text, _issues))
            {
                if (t.Kind == Kind.Comment) { comments.Add(t); continue; }
                t.Comments.AddRange(comments);
                comments.Clear();
                _tokens.Add(t);
            }
            _unreadable = _issues.Count;
            _doc.Name = previous?.Name ?? _doc.Name;
            TopLevel();
            foreach (var (node, inputs) in _calls) FillCall(node, inputs);
            if (_issues.Count > _unreadable && _unreadable > 0) _issues.RemoveRange(_unreadable, _issues.Count - _unreadable); // mistakes caused by an unclosed text
            CheckDepth();
            if (_issues.Count > 0) return Failed();

            TakeOver();
            return Check();
        }

        private BlockCodeResult Failed(BlockCodeIssue? only = null)
        {
            if (only is not null) _issues.Add(only);
            // A mistake often causes more of them further on in the line, so only the first one of each line is shown.
            return new BlockCodeResult
            {
                Issues = _issues.OrderBy(i => i.Line).ThenBy(i => i.Column).GroupBy(i => i.Line).Select(g => g.First()).Take(MaxErrors).ToList(),
            };
        }

        private BlockCodeResult Check()
        {
            _doc.AssignPaths();
            var places = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            for (int i = 0; i < _doc.Variables.Count; i++) places[$"variables[{i}]"] = _where[_doc.Variables[i]];
            foreach (var f in _doc.Functions)
            {
                places[f.Path] = _where[f];
                for (int i = 0; i < f.Locals.Count; i++) places[$"{f.Path}.locals[{i}]"] = _where[f.Locals[i]];
            }
            foreach (var s in _doc.Scripts) places[s.Path] = _where[s];
            foreach (var n in _doc.AllNodes())
                if (_where.TryGetValue(n, out var place)) places[n.Path] = place;
            var result = new BlockCodeResult { Document = _doc, Issues = _issues, Places = places };

            // The file this program is saved as must be readable again (sizes, nesting, text lengths).
            var limits = new IssueList();
            BlockScriptDocument.Deserialize(_doc.Serialize(), limits);
            if (limits.HasErrors)
            {
                Report(limits.Items.Where(i => i.Severity == IssueSeverity.Error));
                return Failed();
            }
            Report(BlockCompiler.Compile(_doc, new IssueList(), lib).Issues);
            _issues.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));
            return result;

            void Report(IEnumerable<ValidationIssue> issues)
            {
                foreach (var i in issues)
                {
                    var (line, column) = result.PlaceOf(i.JsonPath);
                    var token = _tokens.FirstOrDefault(t => t.Line == line && t.Column == column);
                    _issues.Add(new BlockCodeIssue(i.Severity, i.Code, line, column, token?.Length ?? 1, i.Message, CodeHint(i, token)));
                }
            }
        }

        /// <summary>Finds blocks nested deeper than a script file allows.</summary>
        private void CheckDepth()
        {
            foreach (var f in _doc.Functions) f.Body.ForEach(n => Walk(n, 0, null));
            foreach (var s in _doc.Scripts) s.Body.ForEach(n => Walk(n, 0, null));

            bool Walk(BlockNode node, int depth, (int Line, int Column)? place)
            {
                if (_where.TryGetValue(node, out var own)) place = own;
                if (depth > BlockScriptDocument.MaxDepth)
                {
                    _issues.Add(new(IssueSeverity.Error, VisualScriptIssueCodes.TooLarge, place?.Line ?? 1, place?.Column ?? 1, 1,
                        $"Blocks are nested more than {BlockScriptDocument.MaxDepth} levels deep here.", "Move a part into a custom block (define), or into a variable."));
                    return false;
                }
                return node.Inputs.Values.All(a => a.Node is not { } n || Walk(n, depth + 1, place)) &&
                       node.Branches.Values.All(b => b.All(n => Walk(n, depth + 1, place)));
            }
        }

        /// <summary>The compiler's hints explain the script file. These say the same for code.</summary>
        private string? CodeHint(ValidationIssue issue, BlockCodeToken? at)
        {
            var name = at is { Kind: Kind.Name } ? at.Text : null;
            switch (issue.Code)
            {
                case VisualScriptIssueCodes.MissingEvent:
                    return "Replace \"loose\" with an event, for example: when gameStarts";
                case VisualScriptIssueCodes.UnknownFunction when name is not null:
                    return Closest(_doc.Functions.Select(f => f.Name)) is { } f ? $"Did you mean {Name(f)}?"
                        : SuggestBlock(name) is { } d ? $"Did you mean {Signature(d)}?" : $"Make it with: define {Name(name)}() {{ ... }}";
                case VisualScriptIssueCodes.UnknownVariable when issue.Message.Split('\'', 2) is [_, var rest] && rest.LastIndexOf('\'') is > 0 and var end:
                    name = rest[..end];
                    return Closest(_doc.Variables.Select(v => v.Name)) is { } v ? $"Did you mean {Name(v)}?"
                        : $"Make it at the top of the script: var {Name(name)} = {(issue.Message.StartsWith("Unknown list", StringComparison.Ordinal) ? "[]" : issue.Message.StartsWith("Unknown dictionary", StringComparison.Ordinal) ? "{}" : "0")}";
                case VisualScriptIssueCodes.UnknownVariable:
                    return "Write the name of a variable or list that is made at the top of the script with \"var\".";
                case VisualScriptIssueCodes.UnknownBlock when at is not null && SuggestBlock(at.Text[(at.Text.LastIndexOf('.') + 1)..]) is { } b:
                    return $"Did you mean {Signature(b)}?";
                case VisualScriptIssueCodes.UnknownBlock when at is { Kind: Kind.Name }:
                    return "The events are: " + string.Join(", ", lib.All.Where(d => d.Shape == BlockShape.Hat).Select(d => EventName(d.Id))) + ".";
                case VisualScriptIssueCodes.WrongShape when issue.Message.Contains("is a step"):
                    return "Write it on a line of its own.";
                case VisualScriptIssueCodes.WaitInInstant:
                    return "Remove the waiting step, or take \"instant\" and \"returns\" away from the custom block.";
                case VisualScriptIssueCodes.UnknownParameter when issue.Hint?.Contains('"') == true:
                    return "Add it between ( and ) of the custom block.";
                case VisualScriptIssueCodes.TypeMismatch when issue.Message.Contains("is not a list"):
                    return "Choose a list, or start the variable as one: = []";
                default:
                    return issue.Hint;
            }

            string? Closest(IEnumerable<string> names) =>
                names.Select(n => (Name: n, Far: Serialization.Json.Distance(n.ToLowerInvariant(), name!.ToLowerInvariant())))
                    .Where(n => n.Far <= Math.Min(3, name!.Length / 2)).OrderBy(n => n.Far).Select(n => n.Name).FirstOrDefault();
        }

        private BlockDefinition? SuggestBlock(string name) =>
            lib.Get(OtherNames.GetValueOrDefault(name)) ??
            lib.All.FirstOrDefault(d => string.Equals(d.Id[(d.Id.LastIndexOf('.') + 1)..], name, StringComparison.OrdinalIgnoreCase));

        // ---- tokens

        private BlockCodeToken Cur => _tokens[_at];
        private BlockCodeToken Next => _tokens[Math.Min(_at + 1, _tokens.Count - 1)];

        private BlockCodeToken Take()
        {
            var t = Cur;
            _stray.AddRange(Claim(t)); // a comment in a place no block owns goes to the step it is in
            _last = t;
            if (t.Kind != Kind.End) _at++;
            return t;
        }

        private static List<string> Claim(BlockCodeToken t, Func<BlockCodeToken, bool>? which = null)
        {
            var taken = t.Comments.Where(c => which?.Invoke(c) ?? true).ToList();
            foreach (var c in taken) t.Comments.Remove(c);
            return taken.Select(c => c.Text).ToList();
        }

        /// <summary>Comments after the last token, on the same line.</summary>
        private List<string> ClaimTrailing() => _last is { } l && Cur.Comments.Count > 0 ? Claim(Cur, c => c.Line == l.EndLine) : [];

        private static string? Joined(IReadOnlyCollection<string> comments) => comments.Count == 0 ? null : string.Join('\n', comments);

        private static void Append(BlockNode node, IReadOnlyCollection<string> comments)
        {
            if (Joined(comments) is { Length: > 0 } text) node.Comment = string.IsNullOrEmpty(node.Comment) ? text : node.Comment + "\n" + text;
        }

        private bool Accept(string symbol)
        {
            if (!Cur.Is(symbol)) return false;
            Take();
            return true;
        }

        private void Expect(string symbol, string message, string? hint = null)
        {
            if (!Accept(symbol)) throw Unexpected(message, hint);
        }

        private string ExpectName(string what)
        {
            if (Cur.Kind == Kind.Name) return Take().Text;
            throw Unexpected($"A name for the {what} is needed here.", Cur.Kind == Kind.Keyword ? $"\"{Cur.Text}\" has a special meaning. Pick another name, or write `{Cur.Text}`." : null);
        }

        private Stop Error(BlockCodeToken at, string message, string? hint = null, string code = VisualScriptIssueCodes.CodeSyntax)
        {
            _issues.Add(new BlockCodeIssue(IssueSeverity.Error, code, at.Line, at.Column, Math.Max(at.Line == at.EndLine ? at.Length : 1, 1), message, hint));
            return new Stop();
        }

        /// <summary>Reports the current token. Things people know from other languages get their own explanation.</summary>
        private Stop Unexpected(string message, string? hint = null)
        {
            var t = Cur;
            string? other = t.Kind == Kind.Symbol ? t.Text switch
            {
                "=" => "\"=\" changes a variable. To ask whether two things are the same, write \"==\".",
                "&&" => "Write \"and\".",
                "||" => "Write \"or\".",
                "!" => "Write \"not\".",
                ";" => "Lines don't end with \";\" here. Remove it.",
                "++" => "Write: score += 1",
                "--" => "Write: score -= 1",
                "*=" => "Write: score = score * 2",
                "/=" => "Write: score = score / 2",
                _ => null,
            } : null;
            if (other is not null) return Error(t, $"\"{t.Text}\" is not part of the block language here.", other, VisualScriptIssueCodes.CodeUnsupported);
            return Error(t, message + (t.Kind == Kind.End ? " The code ends too early." : ""), hint);
        }

        private void Deeper(BlockCodeToken at)
        {
            // Only guards this parser: Check finds programs that are nested too deeply to be saved.
            if (++_depth > 2 * BlockScriptDocument.MaxDepth + 8)
                throw Error(at, $"This is nested more than {BlockScriptDocument.MaxDepth} levels deep.", "Move a part into a custom block (define).", VisualScriptIssueCodes.TooLarge);
        }

        /// <summary>After a mistake: continues at the next line of the same block, so that one mistake does not hide others.</summary>
        private void SkipLine(int start)
        {
            int braces = 0;
            while (Cur.Kind != Kind.End)
            {
                if (_at > start && braces == 0 && Cur.NewLine) return;
                if (Cur.Is("{")) braces++;
                if (Cur.Is("}"))
                {
                    if (braces == 0) return;
                    braces--;
                }
                _last = Cur;
                _at++;
            }
        }

        private void NewLineNeeded()
        {
            if (Cur.Kind != Kind.End && !Cur.Is("}") && !Cur.NewLine) throw Unexpected("Put this on its own line.", "Each step goes on its own line.");
        }

        // ---- script, variables, custom blocks and events

        private void TopLevel()
        {
            bool named = false;
            while (true)
            {
                _stray = new();
                _depth = 0;
                var t = Cur;
                int start = _at;
                var before = Claim(t);
                if (t.Kind == Kind.End) { AddFree(before); return; }
                try
                {
                    switch (t.Kind == Kind.Keyword ? t.Text : "")
                    {
                        case "when" or "loose":
                            Stack(before);
                            before = [];
                            break;
                        case "define":
                            Function();
                            break;
                        case "var" or "scene" or "global":
                            _doc.Variables.Add(Variable());
                            break;
                        case "script":
                            Take();
                            if (named) throw Error(t, "The script already has a name.", "Remove this line.");
                            named = true;
                            _doc.Name = ExpectText("The script's name goes here, between quotes.", "script \"Player Controls\"");
                            break;
                        case "description":
                            Take();
                            if (_doc.Description.Length > 0) throw Error(t, "The script already has a description.", "Remove this line.");
                            _doc.Description = ExpectText("The description goes here, between quotes.", "description \"What this script does\"");
                            break;
                        case "note":
                            Take();
                            _free.Add(ExpectText("The note goes here, between quotes.", "note \"Remember this\""));
                            break;
                        default:
                            if (OtherLanguage(t) is { } other) throw other;
                            if (_issues.Count > 0) { _at++; throw new Stop(); } // an earlier mistake is the likely cause
                            if (t.Is("}")) { Take(); throw Error(t, "This } has no { that belongs to it.", "Remove it."); }
                            throw Unexpected("Steps have to be inside an event or a custom block.", "Put them inside: when gameStarts { ... }");
                    }
                    if (Cur.Kind != Kind.End) NewLineNeeded();
                }
                catch (Stop) { SkipLine(start); }
                before.AddRange(ClaimTrailing());
                before.AddRange(_stray);
                AddFree(before);
            }
        }

        /// <summary>A comment that stands on its own becomes a note on the canvas, so it is never lost.</summary>
        private void AddFree(List<string> comments)
        {
            if (Joined(comments) is { } text && text.Trim().Length > 0) _free.Add(text);
        }

        private string ExpectText(string message, string example) =>
            Cur.Kind == Kind.Text ? Take().Text : throw Unexpected(message, "For example: " + example);

        private Stop? OtherLanguage(BlockCodeToken t)
        {
            if (t.Kind != Kind.Name || t.Length != t.Text.Length || !Foreign.TryGetValue(t.Text, out var hint)) return null;
            return Error(t, $"\"{t.Text}\" is not part of the block language.", hint, VisualScriptIssueCodes.CodeUnsupported);
        }

        private string Declared(string what)
        {
            var at = Cur;
            var name = ExpectName(what).Trim();
            return name.Length > 0 ? name : throw Error(at, $"The {what} needs a name.");
        }

        private BlockVariable Variable()
        {
            var at = Cur;
            var scope = Accept("scene") ? VariableScope.Scene : Accept("global") ? VariableScope.Global : VariableScope.Object;
            Expect("var", "\"var\" is needed here.", "For example: global var score = 0");
            var v = new BlockVariable { Scope = scope, Name = Declared("variable") };
            _where[v] = (at.Line, at.Column);
            if (Accept("=")) v.Default = VariableStart();
            if (Cur is { Kind: Kind.Name, Text: "shown", NewLine: false }) // not a keyword: it stays usable as a name
            {
                Take();
                v.Show = true;
            }
            return v;
        }

        private BlockValue VariableStart()
        {
            if (Cur.Is("["))
            {
                Take();
                var items = new List<BlockValue>();
                while (!Cur.Is("]"))
                {
                    items.Add(StartValue());
                    if (items.Count > BlockList.MaxItems) throw Error(Cur, $"A list can hold at most {BlockList.MaxItems} items.", null, VisualScriptIssueCodes.TooLarge);
                    if (!Accept(",")) break;
                }
                Expect("]", "The list needs a \"]\" at its end.", "For example: var items = [\"key\", 3]");
                return BlockValue.List(new BlockList(items));
            }
            if (Cur.Is("{"))
            {
                Take();
                var dict = new BlockDictionary();
                while (!Cur.Is("}"))
                {
                    var key = StartValue().AsText();
                    Expect(":", "A key needs a \":\" and then its value.", "For example: var inventory = {\"sword\": 1, \"coins\": 50}");
                    if (!dict.Set(key, StartValue())) throw Error(Cur, $"A dictionary can hold at most {BlockDictionary.MaxItems} keys.", null, VisualScriptIssueCodes.TooLarge);
                    if (!Accept(",")) break;
                }
                Expect("}", "The dictionary needs a \"}\" at its end.", "For example: var inventory = {\"sword\": 1, \"coins\": 50}");
                return BlockValue.Dictionary(dict);
            }
            return StartValue();
        }

        private BlockValue StartValue()
        {
            bool minus = Cur.Is("-") && Next.Kind == Kind.Number;
            if (minus) Take();
            if (Cur.Kind == Kind.Number) return BlockValue.Number(minus ? -Take().Number : Take().Number);
            if (Cur.Kind == Kind.Text) return BlockValue.Text(Take().Text);
            if (Cur.Is("true") || Cur.Is("false")) return BlockValue.Boolean(Take().Text == "true");
            throw Unexpected("A variable starts as a plain number, \"text\", true, false or a [list].", "Work it out in a step instead, for example at the start of: when gameStarts { ... }");
        }

        private BlockType Type(bool result)
        {
            var t = Cur;
            var name = ExpectName("type");
            return name switch
            {
                "number" => BlockType.Number,
                "text" => BlockType.Text,
                "boolean" => BlockType.Boolean,
                "any" => BlockType.Any,
                "none" => BlockType.None,
                _ => throw Error(t, $"There is no type \"{name}\".", "Use number, text, boolean or any" + (result ? "." : ", or leave the type out.")),
            };
        }

        private void Function()
        {
            var at = Take();
            var f = new BlockFunction { Name = Declared("custom block") };
            _where[f] = (at.Line, at.Column);
            _doc.Functions.Add(f);
            Expect("(", "The inputs go here, between ( and ).", $"For example: define {Name(f.Name)}(speed: number) {{");
            while (!Cur.Is(")"))
            {
                var name = Declared("input");
                f.Parameters.Add(new BlockParameter(name, Accept(":") ? Type(result: false) : BlockType.Any));
                if (!Accept(",")) break;
            }
            Expect(")", "The inputs need a \")\" at their end.");
            while (Cur.Is("returns") || Cur.Is("instant"))
                if (Take().Text == "instant") f.Instant = true;
                else f.Returns = Type(result: true);
            _params = f.Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _notes = _free;
            Body(f.Body, f.Locals);
            _params = new(StringComparer.OrdinalIgnoreCase);
        }

        private void Stack(List<string> before)
        {
            var at = Take();
            var s = new BlockStack { Event = null };
            _where[s] = (at.Line, at.Column);
            if (at.Text == "when")
            {
                var name = Cur;
                if (name.Kind is not (Kind.Name or Kind.Block))
                    throw Unexpected("The event goes here.", "For example: when gameStarts { ... } or when keyPressed(\"Space\") { ... }");
                Take();
                s.Event = new BlockNode(name.Kind == Kind.Block || name.Text.Length == 0 ? name.Text : "events.when" + char.ToUpperInvariant(name.Text[0]) + name.Text[1..]);
                _where[s.Event] = (name.Line, name.Column);
                if (Cur.Is("(")) Fill(s.Event, Inputs(), lib.Get(s.Event.Block)?.Inputs);
            }
            _doc.Scripts.Add(s);
            _attached[s] = _notes = new();
            var trailing = new List<string>();
            try { Body(s.Body, null); }
            finally
            {
                trailing.AddRange(_stray);
                _stray = new();
                trailing.AddRange(ClaimTrailing());
                before.AddRange(trailing);
                if (s.Event is not null) Append(s.Event, before);
                else if (Joined(before) is { Length: > 0 } text) _notes.Add(text);
            }
        }

        // ---- steps

        private void Body(List<BlockNode> into, List<BlockVariable>? locals)
        {
            var open = Cur;
            if (!open.Is("{"))
                throw Unexpected("The steps go here, between { and }.", "Put a \"{\" at the end of the line and a \"}\" on its own line after the steps.");
            Deeper(open);
            Take();
            int depth = _depth;
            while (!Cur.Is("}"))
            {
                if (Cur.Kind == Kind.End && _issues.Count > 0) throw new Stop(); // an earlier mistake is the likely cause
                if (Cur.Kind == Kind.End) throw Error(open, "This { has no } that belongs to it.", "Add a \"}\" after the last step inside.");
                int start = _at;
                try
                {
                    if (Cur.Is("note"))
                    {
                        Take();
                        _notes.Add(ExpectText("The note goes here, between quotes.", "note \"Remember this\""));
                    }
                    else if (Cur.Is("var") || Cur.Is("scene") || Cur.Is("global"))
                    {
                        if (locals is null) throw Error(Cur, "Variables are made at the top of the script, outside the events.", "Move this line above the first \"when\".");
                        if (into.Count > 0) throw Error(Cur, "The variables of a custom block go before its steps.", "Move this line to the top of the custom block.");
                        locals.Add(Variable());
                    }
                    else into.Add(Step());
                    NewLineNeeded();
                }
                catch (Stop) { _depth = depth; SkipLine(start); }
            }
            var rest = Claim(Cur);
            Take();
            _depth--;
            if (rest.Count == 0) return;
            if (into.Count > 0) Append(into[^1], rest);
            else _stray.AddRange(rest);
        }

        private BlockNode Step()
        {
            var first = Cur;
            var comments = Claim(first);
            var outer = _stray;
            _stray = new();
            try
            {
                var node = StepCore();
                _where.TryAdd(node, (first.Line, first.Column));
                comments.AddRange(_stray);
                comments.AddRange(ClaimTrailing());
                Append(node, comments);
                return node;
            }
            finally { _stray = outer; }
        }

        private BlockNode StepCore()
        {
            var t = Cur;
            if (t.Kind == Kind.Keyword)
                switch (t.Text)
                {
                    case "if":
                        return If();
                    case "repeat":
                    {
                        Take();
                        bool until = Accept("until");
                        var n = new BlockNode(until ? "logic.repeatUntil" : "logic.repeat");
                        Put(n, until ? "condition" : "times", Value());
                        Branch(n, "body");
                        return n;
                    }
                    case "forever":
                    {
                        Take();
                        var n = new BlockNode("logic.forever");
                        Branch(n, "body");
                        return n;
                    }
                    case "wait":
                    {
                        Take();
                        bool until = Accept("until");
                        var n = new BlockNode(until ? "logic.waitUntil" : "logic.wait");
                        Put(n, until ? "condition" : "seconds", Value());
                        return n;
                    }
                    case "stop":
                        Take();
                        return new BlockNode("logic.stop");
                    case "return":
                    {
                        Take();
                        var n = new BlockNode("functions.return");
                        if (!Cur.NewLine && !Cur.Is("}") && Cur.Kind != Kind.End) Put(n, "value", Value());
                        return n;
                    }
                    case "else":
                        throw Error(t, "This \"else\" has no \"if\" in front of it.", "Write it after the \"}\" of an \"if\", on the same line: } else {");
                    case "when" or "define" or "loose":
                        throw Error(t, $"\"{t.Text}\" can't be inside another event or custom block.", "Is a \"}\" missing above this line?");
                }
            if (t.Kind == Kind.Block) return Branches(BlockCall());
            if (t.Kind == Kind.Name)
            {
                if (Next.Is("(") && !Next.NewLine) return Branches(NamedCall());
                if (Next.Is("=") || Next.Is("+=") || Next.Is("-="))
                {
                    var name = Take().Text;
                    var symbol = Take().Text;
                    var n = new BlockNode(symbol == "=" ? "variables.set" : "variables.change");
                    n.Inputs["variable"] = new BlockArg(BlockValue.Text(name));
                    var value = Value();
                    if (symbol == "-=") value = Minus(value, t);
                    Put(n, symbol == "=" ? "value" : "amount", value);
                    return n;
                }
                if (OtherLanguage(t) is { } other) throw other;
                Take();
                if (Cur.Kind == Kind.Symbol && !Cur.NewLine) throw Unexpected("This step is not complete.", $"Change a variable with {Name(t.Text)} = 1, or run a block with {Name(t.Text)}().");
                throw Error(t, $"\"{t.Text}\" is not a step on its own.", $"Change a variable with {Name(t.Text)} = 1, or run a block with {Name(t.Text)}().");
            }
            throw Unexpected("A step is needed here.", "For example: movement.moveBy(dx: 1, dy: 0)");
        }

        private static BlockArg Minus(BlockArg? value, BlockCodeToken at)
        {
            if (value?.Literal is { Type: BlockType.Number } n) return new BlockArg(BlockValue.Number(-n.AsNumber()));
            var node = new BlockNode("math.subtract");
            node.Inputs["a"] = new BlockArg(BlockValue.Zero);
            if (value is not null) node.Inputs["b"] = value;
            return new BlockArg(node);
        }

        private BlockNode If()
        {
            var at = Take();
            var n = new BlockNode("logic.if");
            _where[n] = (at.Line, at.Column);
            Put(n, "condition", Value());
            Branch(n, "then");
            if (!Cur.Is("else")) return n;
            n.Block = "logic.ifElse";
            Take();
            if (Cur.Is("if"))
            {
                Deeper(Cur);
                n.Branches["else"] = [If()];
                _depth--;
            }
            else Branch(n, "else");
            return n;
        }

        private void Branch(BlockNode node, string name)
        {
            var list = new List<BlockNode>();
            node.Branches[name] = list;
            Body(list, null);
        }

        /// <summary>Nested steps after a block in its general form: some.block(x: 1) then { ... } `else` { ... }.</summary>
        private BlockNode Branches(BlockNode node)
        {
            if (Cur.Is("{") && lib.Get(node.Block)?.Branches is [var only]) Branch(node, only);
            while (Cur.Kind is Kind.Name or Kind.Keyword && Next.Is("{") && !Cur.NewLine)
            {
                var name = Take();
                if (node.Branches.ContainsKey(name.Text)) throw Error(name, $"\"{name.Text}\" is here twice.");
                Branch(node, name.Text);
            }
            return node;
        }

        // ---- values

        private static void Put(BlockNode node, string input, BlockArg? value)
        {
            if (value is not null) node.Inputs[input] = value;
        }

        /// <summary>A whole value, or null for "_" (an input left at its starting value).</summary>
        private BlockArg? Value() => Operation(1);

        private BlockArg Joined(string block, BlockArg? a, BlockArg? b, BlockCodeToken at)
        {
            var n = new BlockNode(block);
            Put(n, "a", a);
            Put(n, "b", b);
            _where[n] = (at.Line, at.Column);
            return new BlockArg(n);
        }

        private BlockArg? Operation(int level)
        {
            switch (level)
            {
                case NotLevel:
                {
                    if (!Cur.Is("not")) return Operation(CompareLevel);
                    var at = Take();
                    Deeper(at);
                    var value = Operation(NotLevel);
                    _depth--;
                    return Not(value, at);
                }
                case CompareLevel:
                {
                    var left = Operation(CompareLevel + 1);
                    if (Comparison() is not { } compare) return left;
                    var at = Take();
                    var right = Operation(CompareLevel + 1);
                    if (Comparison() is not null)
                        throw Error(Cur, "Only two things can be compared at a time.", "Join two comparisons with \"and\": 0 < x and x < 10");
                    var node = Joined(compare.Block, left, right, at);
                    return compare.Not ? Not(node, at) : node;
                }
                case PowerLevel:
                {
                    if (Cur.Is("-") && !(Next.Kind == Kind.Number && !_tokens[Math.Min(_at + 2, _tokens.Count - 1)].Is("^")))
                    {
                        var at = Take();
                        Deeper(at);
                        var value = Minus(Operation(PowerLevel), at);
                        _depth--;
                        if (value.Node is { } n) _where[n] = (at.Line, at.Column);
                        return value;
                    }
                    var left = Primary();
                    if (!Cur.Is("^")) return left;
                    var power = Take();
                    Deeper(power);
                    var right = Operation(PowerLevel);
                    _depth--;
                    return Joined("math.power", left, right, power);
                }
                default:
                {
                    var left = Operation(level + 1);
                    for (int count = 0; Operator(level) is { } block; count++)
                    {
                        var at = Take();
                        if (count >= BlockScriptDocument.MaxDepth)
                            throw Error(at, $"More than {BlockScriptDocument.MaxDepth} values are joined here.", "Split it into several steps with a variable.", VisualScriptIssueCodes.TooLarge);
                        left = Joined(block, left, Operation(level + 1), at);
                    }
                    return left;
                }
            }
        }

        private BlockArg Not(BlockArg? value, BlockCodeToken at)
        {
            var n = new BlockNode("logic.not");
            Put(n, "value", value);
            _where[n] = (at.Line, at.Column);
            return new BlockArg(n);
        }

        private string? Operator(int level)
        {
            if (Cur.Kind is not (Kind.Symbol or Kind.Keyword)) return null;
            foreach (var (block, symbol, l) in Operators)
                if (l == level && Cur.Text == symbol) return block;
            return null;
        }

        private (string Block, bool Not)? Comparison()
        {
            if (Operator(CompareLevel) is { } block) return (block, false);
            foreach (var (symbol, inner) in Negated)
                if (Cur.Is(symbol)) return (inner, true);
            return null;
        }

        private BlockArg? Primary()
        {
            var t = Cur;
            var comments = Claim(t);
            var value = PrimaryCore(t);
            if (value?.Node is { } n)
            {
                _where.TryAdd(n, (t.Line, t.Column));
                if (Joined(comments) is { Length: > 0 } text) n.Comment = string.IsNullOrEmpty(n.Comment) ? text : text + "\n" + n.Comment;
            }
            else _stray.AddRange(comments);
            return value;
        }

        private BlockArg? PrimaryCore(BlockCodeToken t)
        {
            switch (t.Kind)
            {
                case Kind.Number:
                    return new BlockArg(BlockValue.Number(Take().Number));
                case Kind.Text:
                    return new BlockArg(BlockValue.Text(Take().Text));
                case Kind.Block:
                    return new BlockArg(BlockCall());
                case Kind.Name:
                    if (Next.Is("(") && !Next.NewLine) return new BlockArg(NamedCall());
                    Take();
                    if (_params.Contains(t.Text)) return new BlockArg(new BlockNode("functions.parameter") { Parameter = t.Text });
                    var get = new BlockNode("variables.get");
                    get.Inputs["variable"] = new BlockArg(BlockValue.Text(t.Text));
                    return new BlockArg(get);
            }
            if (t.Is("true") || t.Is("false")) return new BlockArg(BlockValue.Boolean(Take().Text == "true"));
            if (t.Is("_")) { Take(); return null; }
            if (t.Is("-")) // a negative number; Operation handles every other minus
            {
                Take();
                return new BlockArg(BlockValue.Number(-Take().Number));
            }
            if (t.Is("("))
            {
                Take();
                Deeper(t);
                var inner = Value();
                _depth--;
                Expect(")", "A \")\" is needed here.", "Every \"(\" needs a \")\".");
                return inner;
            }
            if (t.Is("["))
                throw Error(t, "A list can't be written here.", "Make it at the top of the script: var items = [1, 2, 3]", VisualScriptIssueCodes.CodeUnsupported);
            if (t.Is("not"))
                throw Error(t, "Put \"not\" and what it belongs to between ( and ) here.", "For example: ready == (not done)");
            throw Unexpected("A value is needed here.", "Write a number, \"text\", a variable, or a block such as movement.x()");
        }

        // ---- blocks with inputs

        private BlockNode BlockCall()
        {
            var t = Take();
            var node = new BlockNode(t.Text);
            _where[node] = (t.Line, t.Column);
            if (!Cur.Is("(") || Cur.NewLine) return node;
            if (t.Text == "functions.parameter" && Next.Kind == Kind.Name && _tokens[Math.Min(_at + 2, _tokens.Count - 1)].Is(")"))
            {
                Take();
                node.Parameter = Take().Text;
                Take();
                return node;
            }
            Fill(node, Inputs(), lib.Get(t.Text)?.Inputs);
            return node;
        }

        private BlockNode NamedCall()
        {
            var t = Take();
            if (Loops.Contains(t.Text) && OtherLanguage(t) is { } other) throw other;
            var node = new BlockNode("functions.call") { Function = t.Text };
            _where[node] = (t.Line, t.Column);
            _calls.Add((node, Inputs())); // filled at the end: the custom block can be defined further down
            return node;
        }

        private List<Input> Inputs()
        {
            var open = Take();
            Deeper(open);
            var list = new List<Input>();
            while (!Cur.Is(")"))
            {
                string? name = null;
                var at = Cur;
                if (Cur.Kind is Kind.Name or Kind.Keyword && Next.Is(":")) { name = Take().Text; Take(); }
                else if (list.Any(i => i.Name is not null)) throw Unexpected("This input needs its name in front.", "For example: movement.moveBy(dx: 1, dy: 0)");
                string? bare = Cur.Kind == Kind.Name && (Next.Is(",") || Next.Is(")")) ? Cur.Text : null;
                list.Add(new Input(name, Value(), at, bare));
                if (!Accept(",")) break;
            }
            Expect(")", "A \",\" or \")\" is needed here.", "Inputs are separated by \",\" and end with \")\".");
            _depth--;
            return list;
        }

        private void Fill(BlockNode node, List<Input> inputs, IReadOnlyList<BlockInput>? known)
        {
            for (int i = 0; i < inputs.Count; i++)
            {
                var (name, value, at, bare) = inputs[i];
                if (name is null)
                {
                    if (known is null)
                        throw Error(at, $"There is no {(node.Block.StartsWith("events.when", StringComparison.Ordinal) ? "event" : "block")} \"{EventName(node.Block)}\".",
                            lib.Get(lib.Suggest(node.Block)) is { } s ? $"Did you mean {Signature(s)}?" : "If it is a C# block that is not loaded, write the names of its inputs: block(name: 1)",
                            VisualScriptIssueCodes.UnknownBlock);
                    if (i >= known.Count)
                        throw Error(at, known.Count == 0 ? $"\"{node.Block}\" has no inputs." : $"\"{node.Block}\" has only {known.Count} input{(known.Count == 1 ? "" : "s")}.",
                            lib.Get(node.Block) is { } d ? "It is written " + Signature(d) : null);
                    name = known[i].Name;
                }
                if (node.Inputs.ContainsKey(name)) throw Error(at, $"The input \"{name}\" is here twice.");
                if (bare is not null && value?.Node is { } read && known?.FirstOrDefault(k => k.Name == name)?.Kind is InputKind.Variable or InputKind.List or InputKind.Dictionary)
                {
                    if (!string.IsNullOrEmpty(read.Comment)) _stray.Add(read.Comment);
                    value = new BlockArg(BlockValue.Text(bare)); // the variable itself, not its value
                }
                Put(node, name, value);
            }
        }

        private void FillCall(BlockNode node, List<Input> inputs)
        {
            var f = _doc.Functions.FirstOrDefault(f => string.Equals(f.Name, node.Function, StringComparison.OrdinalIgnoreCase));
            try
            {
                for (int i = 0; i < inputs.Count; i++)
                {
                    var (name, value, at, _) = inputs[i];
                    if (name is null)
                    {
                        if (f is null)
                            throw Error(at, $"There is no custom block \"{node.Function}\".", SuggestBlock(node.Function!) is { } d ? $"Did you mean {Signature(d)}?" : "Make it with: define " + Name(node.Function!) + "(...) { ... }",
                                VisualScriptIssueCodes.UnknownFunction);
                        if (i >= f.Parameters.Count)
                            throw Error(at, f.Parameters.Count == 0 ? $"\"{f.Name}\" has no inputs." : $"\"{f.Name}\" has only {f.Parameters.Count} input{(f.Parameters.Count == 1 ? "" : "s")}.");
                        name = f.Parameters[i].Name;
                    }
                    if (node.Inputs.ContainsKey(name)) throw Error(at, $"The input \"{name}\" is here twice.");
                    Put(node, name, value);
                }
            }
            catch (Stop) { }
        }

        // ---- ids and positions from the previous version

        private void TakeOver()
        {
            float bottom = 40;
            if (previous is not null)
            {
                _doc.Id = previous.Id;
                _doc.RelativePath = previous.RelativePath;
                foreach (var s in previous.Scripts) bottom = Math.Max(bottom, s.Position.Y + Height(s.Body) + 60);
                foreach (var f in previous.Functions) bottom = Math.Max(bottom, f.Position.Y + Height(f.Body) + 60);
            }

            var functions = Match(_doc.Functions, previous?.Functions ?? [], f => f.Name.ToLowerInvariant(), _ => "");
            foreach (var f in _doc.Functions)
                if (functions.TryGetValue(f, out var old)) (f.Position, f.Collapsed) = (old.Position, old.Collapsed);
                else { f.Position = new(40, bottom); bottom += Height(f.Body) + 60; }

            var stacks = Match(_doc.Scripts, previous?.Scripts ?? [], s => Shown(s.Event, s.Body), s => Shown(s.Event, []), s => Shown(null, s.Body), s => s.Event?.Block ?? "");
            foreach (var s in _doc.Scripts)
                if (stacks.TryGetValue(s, out var old)) (s.Id, s.Position, s.Collapsed) = (old.Id, old.Position, old.Collapsed);
                else { s.Position = new(40, bottom); bottom += Height(s.Body) + 60; }

            var kept = new Dictionary<BlockComment, BlockComment>();
            var ids = _doc.Scripts.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var before = previous?.Comments ?? [];
            Notes(_free, null, before.Where(c => c.AttachedTo is null || previous!.Scripts.All(s => s.Id != c.AttachedTo)).ToList());
            foreach (var (s, notes) in _attached) Notes(notes, s, before.Where(c => c.AttachedTo == s.Id).ToList());
            var order = _doc.Comments.OrderBy(c => kept.TryGetValue(c, out var old) ? before.IndexOf(old) : int.MaxValue).ToList();
            _doc.Comments.Clear();
            _doc.Comments.AddRange(order);

            void Notes(List<string> texts, BlockStack? stack, List<BlockComment> old)
            {
                var made = texts.Select(t => new BlockComment { Text = t, AttachedTo = stack?.Id }).ToList();
                var same = Match(made, old, c => c.Text, _ => "");
                foreach (var c in made)
                {
                    _doc.Comments.Add(c);
                    if (same.TryGetValue(c, out var o)) { (c.Id, c.Position, c.AttachedTo) = (o.Id, o.Position, o.AttachedTo); kept[c] = o; }
                    else if (stack is not null) c.Position = stack.Position + new System.Numerics.Vector2(320, 0);
                    else { c.Position = new(40, bottom); bottom += 100; }
                }
            }
        }

        private static float Height(List<BlockNode> body) => 60 + 44 * body.Sum(Rows);
        private static int Rows(BlockNode n) => 1 + n.Branches.Values.Sum(b => 1 + b.Sum(Rows));

        private static string Shown(BlockNode? hat, List<BlockNode> body)
        {
            var doc = new BlockScriptDocument { Id = "x" };
            var copy = new BlockStack { Id = "x", Event = hat };
            copy.Body.AddRange(body);
            doc.Scripts.Add(copy);
            return Comparable(doc);
        }

        /// <summary>Pairs new items with old ones: first by the strictest key, then by looser ones, in order.</summary>
        private static Dictionary<T, T> Match<T>(List<T> made, List<T> old, params Func<T, string>[] keys) where T : class
        {
            var pairs = new Dictionary<T, T>(ReferenceEqualityComparer.Instance);
            var left = old.ToList();
            foreach (var key in keys)
            {
                if (left.Count == 0) break;
                var waiting = left.GroupBy(key).ToDictionary(g => g.Key, g => new Queue<T>(g));
                foreach (var item in made)
                    if (!pairs.ContainsKey(item) && waiting.TryGetValue(key(item), out var queue) && queue.TryDequeue(out var match))
                    {
                        pairs[item] = match;
                        left.Remove(match);
                    }
            }
            return pairs;
        }
    }
}
