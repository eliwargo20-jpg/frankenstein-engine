using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tessera.VisualScripting;

/// <summary>
/// The text form of block scripts ("code mode", described in docs/ai/CODE_MODE.md). A <see cref="BlockScriptDocument"/> is the
/// only source of truth: <see cref="Print"/> shows it as code and <see cref="Parse"/> reads code back into a document.
/// Canvas positions, ids and collapsed stacks are not part of the code; they are taken over from the previous document.
/// </summary>
public static partial class BlockCode
{
    /// <summary>Words that can't be used as plain names; a name like this is written in `backquotes`.</summary>
    public static readonly IReadOnlySet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "script", "description", "note", "var", "scene", "global", "define", "returns", "instant", "when", "loose",
        "if", "else", "repeat", "until", "forever", "wait", "stop", "return", "and", "or", "not", "true", "false", "_",
    };

    /// <summary>Loops of other languages. Called like a custom block they are explained as a mistake, so as names they need `backquotes`.</summary>
    private static readonly HashSet<string> Loops = new(StringComparer.Ordinal) { "while", "for", "foreach", "switch" };

    /// <summary>Operators by block id. Each has the inputs "a" and "b". A higher level binds tighter.</summary>
    internal static readonly (string Block, string Symbol, int Level)[] Operators =
    [
        ("logic.or", "or", 1), ("logic.and", "and", 2),
        ("logic.equals", "==", 4), ("logic.lessThan", "<", 4), ("logic.greaterThan", ">", 4),
        ("math.join", "&", 5),
        ("math.add", "+", 6), ("math.subtract", "-", 6),
        ("math.multiply", "*", 7), ("math.divide", "/", 7), ("math.modulo", "%", 7),
        ("math.power", "^", 8),
    ];

    /// <summary>Comparisons written as "not" around another comparison: a != b is not (a == b).</summary>
    internal static readonly (string Symbol, string Inner)[] Negated = [("!=", "logic.equals"), (">=", "logic.lessThan"), ("<=", "logic.greaterThan")];

    internal const int NotLevel = 3, CompareLevel = 4, PowerLevel = 8, PrimaryLevel = 10;

    [GeneratedRegex(@"^[\p{L}_][\p{L}\p{N}_]*$")]
    private static partial Regex PlainName();

    [GeneratedRegex(@"^[\p{L}_][\p{L}\p{N}_]*(\.[\p{L}_][\p{L}\p{N}_]*)+$")]
    private static partial Regex DottedName();

    [GeneratedRegex(@"^events\.when[A-Z][\p{L}\p{N}_]*$")]
    private static partial Regex ShortEvent();

    /// <summary>A name as it is written in code: plain, or in `backquotes` when it has spaces, symbols or is a keyword.</summary>
    public static string Name(string name) =>
        PlainName().IsMatch(name) && !name.EndsWith('\n') && !Keywords.Contains(name) && !Loops.Contains(name) ? name : "`" + Escape(name).Replace("`", "\\`") + "`";

    /// <summary>The event as written after "when": "events.whenKeyPressed" is keyPressed.</summary>
    public static string EventName(string blockId) =>
        ShortEvent().IsMatch(blockId) && !blockId.EndsWith('\n') ? char.ToLowerInvariant(blockId[11]) + blockId[12..] : Id(blockId);

    internal static string Id(string id) => DottedName().IsMatch(id) && !id.EndsWith('\n') ? id : "@" + Quote(id);

    internal static string Quote(string s) => "\"" + Escape(s).Replace("\"", "\\\"") + "\"";

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            _ = c switch
            {
                '\\' => sb.Append("\\\\"),
                '\n' => sb.Append("\\n"),
                '\r' => sb.Append("\\r"),
                '\t' => sb.Append("\\t"),
                _ when char.IsControl(c) || c is '\u2028' or '\u2029' => sb.Append("\\u").Append(((int)c).ToString("x4")),
                _ => sb.Append(c),
            };
        return sb.ToString();
    }

    internal static string Literal(BlockValue v) => v.Type switch
    {
        BlockType.Number => v.AsNumber().ToString("R", CultureInfo.InvariantCulture),
        BlockType.Boolean => v.AsBool() ? "true" : "false",
        BlockType.List => "[" + string.Join(", ", v.AsList()!.Items.Select(Literal)) + "]",
        BlockType.Dictionary => "{" + string.Join(", ", v.AsDictionary()!.Items.Select(e => Quote(e.Key) + ": " + Literal(e.Value))) + "}",
        _ => Quote(v.AsText()),
    };

    /// <summary>Shows a document as code. The result is deterministic and ends with a newline.</summary>
    public static string Print(BlockScriptDocument doc, BlockLibrary? library = null) => new Printer(doc, library ?? BlockLibrary.Default).Run();

    private sealed class Printer(BlockScriptDocument doc, BlockLibrary lib)
    {
        private readonly StringBuilder _out = new();
        private int _indent;
        private HashSet<string> _params = new(StringComparer.OrdinalIgnoreCase);

        public string Run()
        {
            Line("script " + Quote(doc.Name));
            if (doc.Description.Length > 0) Line("description " + Quote(doc.Description));
            var stacks = doc.Scripts.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var free = doc.Comments.Where(c => c.AttachedTo is null || !stacks.Contains(c.AttachedTo)).ToList();
            if (free.Count > 0) Line("");
            foreach (var c in free) Line("note " + Quote(c.Text));
            if (doc.Variables.Count > 0) Line("");
            foreach (var v in doc.Variables) Variable(v);
            foreach (var f in doc.Functions) Function(f);
            foreach (var s in doc.Scripts) Stack(s);
            return _out.ToString();
        }

        private void Line(string text)
        {
            if (text.Length > 0) _out.Append(' ', _indent * 4).Append(text);
            _out.Append('\n');
        }

        private void Variable(BlockVariable v) =>
            Line((v.Scope switch { VariableScope.Scene => "scene ", VariableScope.Global => "global ", _ => "" }) + $"var {Name(v.Name)} = {Literal(v.Default)}" + (v.Show ? " shown" : ""));

        private static string TypeName(BlockType t) => t.ToString().ToLowerInvariant();

        private void Function(BlockFunction f)
        {
            Line("");
            var ps = f.Parameters.Select(p => Name(p.Name) + (p.Type == BlockType.Any ? "" : ": " + TypeName(p.Type)));
            Line($"define {Name(f.Name)}({string.Join(", ", ps)})" + (f.Returns == BlockType.None ? "" : " returns " + TypeName(f.Returns)) + (f.Instant ? " instant" : "") + " {");
            _params = f.Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _indent++;
            foreach (var l in f.Locals) Variable(l);
            Statements(f.Body);
            _indent--;
            _params = new(StringComparer.OrdinalIgnoreCase);
            Line("}");
        }

        private void Stack(BlockStack s)
        {
            Line("");
            if (s.Event is { } e)
            {
                Comment(e);
                Line($"when {EventName(e.Block)}{(e.Inputs.Count > 0 ? Arguments(e) : "")} {{");
            }
            else Line("loose {");
            _indent++;
            foreach (var c in doc.Comments.Where(c => c.AttachedTo == s.Id)) Line("note " + Quote(c.Text));
            Statements(s.Body);
            _indent--;
            Line("}");
        }

        private void Comment(BlockNode n)
        {
            if (string.IsNullOrEmpty(n.Comment)) return;
            foreach (var line in Lines(n.Comment)) Line(line.Length == 0 ? "//" : "// " + line);
        }

        // ---- statements

        private void Statements(List<BlockNode> nodes)
        {
            foreach (var n in nodes) { Comment(n); Line(Statement(n)); }
        }

        /// <summary>Text of a nested stack, from its "{" to its "}".</summary>
        private string Body(BlockNode n, string branch)
        {
            if (!n.Branches.TryGetValue(branch, out var list) || list.Count == 0) return "{\n" + new string(' ', _indent * 4) + "}";
            int start = _out.Length;
            _indent++;
            Statements(list);
            _indent--;
            var inner = _out.ToString(start, _out.Length - start);
            _out.Length = start;
            return "{\n" + inner + new string(' ', _indent * 4) + "}";
        }

        private static bool Plain(BlockNode n) => n.Function is null && n.Parameter is null;
        private static bool OnlyInputs(BlockNode n, params string[] names) => Plain(n) && InOrder(n.Inputs.Keys, names);
        private static bool InOrder(IEnumerable<string> keys, IReadOnlyList<string> names)
        {
            int at = 0;
            foreach (var k in keys)
            {
                while (at < names.Count && names[at] != k) at++;
                if (at++ >= names.Count) return false;
            }
            return true;
        }

        private string Input(BlockNode n, string name, int level = 0) => n.Inputs.TryGetValue(name, out var a) ? Argument(a, level) : "_";

        private string Statement(BlockNode n)
        {
            var def = lib.Get(n.Block);
            bool branches = InOrder(n.Branches.Keys, def?.Branches ?? []);
            if (branches && def is not null)
                switch (def.Control)
                {
                    case BlockControl.If when OnlyInputs(n, "condition"):
                        return $"if {Input(n, "condition")} {Body(n, "then")}";
                    case BlockControl.IfElse when OnlyInputs(n, "condition"):
                    {
                        var first = $"if {Input(n, "condition")} {Body(n, "then")} else ";
                        if (n.Branches.GetValueOrDefault("else") is [var only] && string.IsNullOrEmpty(only.Comment) &&
                            only.Block is "logic.if" or "logic.ifElse" && Statement(only) is var inner && inner.StartsWith("if ", StringComparison.Ordinal))
                            return first + inner;
                        return first + Body(n, "else");
                    }
                    case BlockControl.Repeat when OnlyInputs(n, "times"):
                        return $"repeat {Input(n, "times")} {Body(n, "body")}";
                    case BlockControl.RepeatUntil when OnlyInputs(n, "condition"):
                        return $"repeat until {Input(n, "condition")} {Body(n, "body")}";
                    case BlockControl.Forever when OnlyInputs(n):
                        return $"forever {Body(n, "body")}";
                    case BlockControl.Wait when OnlyInputs(n, "seconds"):
                        return $"wait {Input(n, "seconds")}";
                    case BlockControl.WaitUntil when OnlyInputs(n, "condition"):
                        return $"wait until {Input(n, "condition")}";
                    case BlockControl.Stop when OnlyInputs(n):
                        return "stop";
                    case BlockControl.Return when OnlyInputs(n, "value"):
                        return n.Inputs.Count == 0 ? "return" : $"return {Input(n, "value")}";
                    case BlockControl.SetVariable when OnlyInputs(n, "variable", "value") && VariableName(n) is { } set:
                        return $"{Name(set)} = {Input(n, "value")}";
                    case BlockControl.ChangeVariable when OnlyInputs(n, "variable", "amount") && VariableName(n) is { } change:
                        return n.Inputs.GetValueOrDefault("amount")?.Literal is { Type: BlockType.Number } by && by.AsNumber() < 0
                            ? $"{Name(change)} -= {Literal(BlockValue.Number(-by.AsNumber()))}"
                            : $"{Name(change)} += {Input(n, "amount")}";
                }
            var call = Call(n);
            foreach (var (name, _) in n.Branches) call += $" {Name(name)} {Body(n, name)}";
            return call;
        }

        private static string? VariableName(BlockNode n) =>
            n.Inputs.GetValueOrDefault("variable")?.Literal is { Type: BlockType.Text } v ? v.AsText() : null;

        // ---- values

        private string Argument(BlockArg a, int level)
        {
            if (a.Node is { } n) return Value(n, level);
            var text = Literal(a.Literal ?? BlockValue.EmptyText);
            return level > PowerLevel && text.StartsWith('-') ? $"({text})" : text; // (-2) ^ 2 is not -2 ^ 2
        }

        /// <summary>A value block. It gets parentheses when it binds less tightly than <paramref name="level"/> needs.</summary>
        private string Value(BlockNode n, int level, bool asCall = false)
        {
            var (text, own) = asCall ? (Call(n), PrimaryLevel) : Bare(n);
            if (string.IsNullOrEmpty(n.Comment)) return own < level ? $"({text})" : text;
            var note = string.Join("\n", Lines(n.Comment)).Replace("\\", "\\\\").Replace("*/", "*\\/");
            return $"/* {note} */ " + (own < PrimaryLevel ? $"({text})" : text);
        }

        private (string Text, int Level) Bare(BlockNode n)
        {
            if (n.Branches.Count == 0)
            {
                if (n.Block == "logic.not" && OnlyInputs(n, "value"))
                {
                    if (n.Inputs.GetValueOrDefault("value")?.Node is { } inner && string.IsNullOrEmpty(inner.Comment) && inner.Branches.Count == 0 && OnlyInputs(inner, "a", "b"))
                        foreach (var (symbol, block) in Negated)
                            if (inner.Block == block)
                                return ($"{Input(inner, "a", CompareLevel + 1)} {symbol} {Input(inner, "b", CompareLevel + 1)}", CompareLevel);
                    return ("not " + Input(n, "value", NotLevel), NotLevel);
                }
                if (OnlyInputs(n, "a", "b"))
                    foreach (var (block, symbol, level) in Operators)
                        if (n.Block == block)
                        {
                            // Operators group from the left, "^" from the right; comparisons don't chain.
                            int left = level == CompareLevel || block == "math.power" ? level + 1 : level;
                            int right = block == "math.power" ? level : level + 1;
                            return ($"{Input(n, "a", left)} {symbol} {Input(n, "b", right)}", level);
                        }
                if (n.Block == "variables.get" && n.Inputs.Count == 1 && Plain(n) && VariableName(n) is { } v && !_params.Contains(v)) return (Name(v), PrimaryLevel);
                if (n.Block == "functions.parameter" && n.Inputs.Count == 0 && n.Function is null && n.Parameter is { } p)
                    return (_params.Contains(p) ? Name(p) : $"functions.parameter({Name(p)})", PrimaryLevel);
            }
            return (Call(n), PrimaryLevel);
        }

        /// <summary>The general form every block has: movement.moveBy(dx: 1, dy: 0), or the name of a custom block.</summary>
        private string Call(BlockNode n) =>
            n.Block == "functions.parameter" && n.Parameter is { } p && n.Inputs.Count == 0 ? $"functions.parameter({Name(p)})"
            : (n.Block == "functions.call" && n.Function is { } f ? Name(f) : Id(n.Block)) + Arguments(n);

        private string Arguments(BlockNode n)
        {
            var def = lib.Get(n.Block);
            IReadOnlyList<string>? names = n.Block == "functions.call"
                ? doc.Functions.FirstOrDefault(x => string.Equals(x.Name, n.Function, StringComparison.OrdinalIgnoreCase))?.Parameters.Select(p => p.Name).ToList()
                : def?.Inputs.Select(i => i.Name).ToList();
            bool single = names is { Count: 1 } && n.Inputs.Count == 1 && n.Inputs.ContainsKey(names[0]); // one input needs no name
            return "(" + string.Join(", ", n.Inputs.Select(i =>
            {
                bool picksName = def?.FindInput(i.Key)?.Kind is InputKind.Variable or InputKind.List or InputKind.Dictionary;
                var value = picksName && i.Value.Literal is { Type: BlockType.Text } t && t.AsText().Length > 0 ? Name(t.AsText())
                    : picksName && i.Value.Node is { Block: "variables.get" or "functions.parameter" } get ? Value(get, 0, asCall: true)
                    : Argument(i.Value, 0);
                return single ? value : $"{Name(i.Key)}: {value}";
            })) + ")";
        }
    }

    internal static string[] Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
}
