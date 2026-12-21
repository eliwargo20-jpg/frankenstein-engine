using System.Globalization;
using System.Text;

namespace Tessera.VisualScripting;

/// <summary>
/// Turns a block script into readable C# for the Code view. One direction only: blocks → C#. It is a faithful view of
/// what the blocks do (same engine calls, waits become coroutine yields), not a round-trippable source; editing C# never
/// rewrites blocks. Unknown blocks are emitted as comments so nothing is silently dropped.
/// </summary>
public static class BlockCodeGenerator
{
    public static string Generate(BlockScriptDocument doc, BlockLibrary? library = null) => new Writer(doc, library ?? BlockLibrary.Default).Run();

    /// <summary>Converts any text to a C# identifier in PascalCase ("perform sword attack" → "PerformSwordAttack").</summary>
    public static string Pascal(string text)
    {
        var sb = new StringBuilder();
        bool upper = true;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(upper ? char.ToUpperInvariant(ch) : ch);
                upper = false;
            }
            else upper = true;
        }
        if (sb.Length == 0) return "Unnamed";
        if (char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }

    /// <summary>camelCase identifier ("Max Health" → "maxHealth"), escaped when it is a C# keyword.</summary>
    public static string Camel(string text)
    {
        var p = Pascal(text);
        var c = char.ToLowerInvariant(p[0]) + p[1..];
        return Keywords.Contains(c) ? "@" + c : c;
    }

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal",
        "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null",
        "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte",
        "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
        "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    private sealed class Writer(BlockScriptDocument doc, BlockLibrary lib)
    {
        private readonly StringBuilder _sb = new();
        private int _indent;
        private int _loopCounter;
        private BlockFunction? _function;

        public string Run()
        {
            Line($"// Generated from {doc.RelativePath ?? doc.Name} (block script '{doc.Id}').");
            Line("// Read-only view: edit the blocks to change it. Waits and loops become coroutine yields.");
            Line("using System.Collections;");
            if (doc.Variables.Any(v => v.IsList) || doc.Functions.Any(f => f.Locals.Any(l => l.IsList))) Line("using System.Collections.Generic;");
            Line();
            Line($"public partial class {Pascal(doc.Name)} : BlockScriptBehaviour");
            Open();
            bool any = false;
            foreach (var v in doc.Variables)
            {
                var comment = v.Scope == VariableScope.Object ? "" : $" // {v.Scope.ToString().ToLowerInvariant()} variable, shared by all scripts";
                var prefix = v.Scope == VariableScope.Object ? "" : "static ";
                Line($"{prefix}{TypeOf(v.Default)} {Camel(v.Name)} = {Literal(v.Default)};{comment}");
                any = true;
            }
            foreach (var s in doc.Scripts)
            {
                if (any) Line();
                any = true;
                WriteStack(s);
            }
            foreach (var f in doc.Functions)
            {
                if (any) Line();
                any = true;
                WriteFunction(f);
            }
            Close();
            return _sb.ToString().Replace("\r\n", "\n");
        }

        private void WriteStack(BlockStack s)
        {
            if (s.Event is null) { Line("// (loose blocks not under an event are not shown)"); return; }
            var def = lib.Get(s.Event.Block);
            string signature;
            if (def is null) signature = $"void UnknownEvent_{Pascal(s.Event.Block)}()";
            else
            {
                signature = def.Code;
                foreach (var input in def.Inputs)
                {
                    var arg = s.Event.Inputs.TryGetValue(input.Name, out var a) && a.Literal is { } lit ? lit.AsText() : input.Default.AsText();
                    signature = signature.Replace("{" + input.Name + "}", arg.Length == 0 ? "Any" : Pascal(arg), StringComparison.Ordinal);
                }
            }
            if (Yields(s.Body)) signature = signature.Replace("void ", "IEnumerator ", StringComparison.Ordinal);
            Line($"// {Label(def, s.Event)}");
            Line(signature);
            Open();
            WriteStatements(s.Body);
            Close();
        }

        private void WriteFunction(BlockFunction f)
        {
            _function = f;
            bool instant = f.Instant || f.Returns != BlockType.None;
            var ret = f.Returns == BlockType.None ? (!instant && Yields(f.Body) ? "IEnumerator" : "void") : CsType(f.Returns);
            var ps = string.Join(", ", f.Parameters.Select(p => $"{CsType(p.Type)} {Camel(p.Name)}"));
            Line($"// custom block \"{f.Name}\"{(instant && f.Returns == BlockType.None ? " (runs instantly)" : "")}");
            Line($"{ret} {Pascal(f.Name)}({ps})");
            Open();
            foreach (var l in f.Locals) Line($"{TypeOf(l.Default)} {Camel(l.Name)} = {Literal(l.Default)};");
            WriteStatements(f.Body);
            Close();
            _function = null;
        }

        private bool InstantContext => _function is { } f && (f.Instant || f.Returns != BlockType.None);

        private bool Yields(List<BlockNode> nodes)
        {
            foreach (var n in nodes)
            {
                var def = lib.Get(n.Block);
                if (def?.WaitInput is not null || def?.WaitWhile is not null) return true;
                switch (def?.Control)
                {
                    case BlockControl.Wait or BlockControl.WaitUntil:
                        return true;
                    case BlockControl.Repeat or BlockControl.RepeatUntil or BlockControl.Forever when !InstantContext:
                        return true;
                    case BlockControl.CallFunction when FindFunction(n.Function) is { } f && !(f.Instant || f.Returns != BlockType.None):
                        return true;
                }
                foreach (var b in n.Branches.Values) if (Yields(b)) return true;
            }
            return false;
        }

        private BlockFunction? FindFunction(string? name) =>
            name is null ? null : doc.Functions.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

        private void WriteStatements(List<BlockNode> nodes)
        {
            foreach (var n in nodes) WriteStatement(n);
        }

        private void WriteStatement(BlockNode n)
        {
            var def = lib.Get(n.Block);
            if (!string.IsNullOrEmpty(n.Comment)) Line($"// {n.Comment}");
            if (def is null) { Line($"// unknown block \"{n.Block}\""); return; }
            switch (def.Control)
            {
                case BlockControl.If:
                case BlockControl.IfElse:
                    Line($"if ({Expr(n, def, "condition")})");
                    Branch(n, "then");
                    if (def.Control == BlockControl.IfElse)
                    {
                        Line("else");
                        Branch(n, "else");
                    }
                    return;
                case BlockControl.Repeat:
                {
                    var i = _loopCounter++ == 0 ? "i" : $"i{_loopCounter}";
                    Line($"for (int {i} = 0; {i} < {Expr(n, def, "times")}; {i}++)");
                    LoopBody(n);
                    return;
                }
                case BlockControl.RepeatUntil:
                    Line($"while (!{Wrap(Expr(n, def, "condition"))})");
                    LoopBody(n);
                    return;
                case BlockControl.Forever:
                    Line("while (true)");
                    LoopBody(n);
                    return;
                case BlockControl.Wait:
                    Line($"yield return Wait({Expr(n, def, "seconds")});");
                    return;
                case BlockControl.WaitUntil:
                    Line($"yield return WaitUntil(() => {Expr(n, def, "condition")});");
                    return;
                case BlockControl.Stop:
                    Line("StopThisScript(); return;");
                    return;
                case BlockControl.SetVariable:
                    Line($"{VarName(n)} = {Expr(n, def, "value")};");
                    return;
                case BlockControl.ChangeVariable:
                    Line($"{VarName(n)} += {Expr(n, def, "amount")};");
                    return;
                case BlockControl.ShowVariable:
                case BlockControl.HideVariable:
                {
                    var name = n.Inputs.TryGetValue(def.Inputs[0].Name, out var shown) && shown.Literal is { } lit ? Camel(lit.AsText()) : "variable";
                    Line($"{(def.Control == BlockControl.ShowVariable ? "ShowOnScreen" : "HideFromScreen")}(nameof({name}));");
                    return;
                }
                case BlockControl.CallFunction:
                {
                    var call = Call(n);
                    var f = FindFunction(n.Function);
                    bool yields = f is not null && !(f.Instant || f.Returns != BlockType.None);
                    Line(yields ? $"yield return {call};" : $"{call};");
                    return;
                }
                case BlockControl.Return:
                    Line(n.Inputs.ContainsKey("value") && _function?.Returns != BlockType.None ? $"return {Expr(n, def, "value")};" : "return;");
                    return;
            }
            Line(Fill(def, n));
        }

        private void Branch(BlockNode n, string name)
        {
            Open();
            if (n.Branches.TryGetValue(name, out var list)) WriteStatements(list);
            Close();
        }

        private void LoopBody(BlockNode n)
        {
            Open();
            if (n.Branches.TryGetValue("body", out var list)) WriteStatements(list);
            if (!InstantContext) Line("yield return null; // next frame");
            Close();
        }

        private string Fill(BlockDefinition def, BlockNode n)
        {
            var code = def.Code;
            if (code.Length == 0) return $"/* {def.Id} */";
            foreach (var input in def.Inputs)
                code = code.Replace("{" + input.Name + "}", Expr(n, def, input.Name), StringComparison.Ordinal);
            return code;
        }

        private string Expr(BlockNode parent, BlockDefinition def, string input)
        {
            if (def.FindInput(input)?.Kind is InputKind.List or InputKind.Dictionary)
                return parent.Inputs.TryGetValue(input, out var l) && l.Literal is { } name ? Camel(name.AsText()) : "list";
            if (parent.Inputs.TryGetValue(input, out var a)) return Arg(a);
            return Literal(def.FindInput(input)?.Default ?? BlockValue.Zero);
        }

        private string Arg(BlockArg a)
        {
            if (a.Literal is { } lit) return Literal(lit);
            var n = a.Node!;
            var def = lib.Get(n.Block);
            if (def is null) return $"/* unknown block \"{n.Block}\" */ 0";
            return def.Control switch
            {
                BlockControl.GetVariable => VarName(n),
                BlockControl.GetParameter => Camel(n.Parameter ?? "parameter"),
                BlockControl.CallFunction => Call(n),
                _ => Fill(def, n),
            };
        }

        private string VarName(BlockNode n) =>
            n.Inputs.TryGetValue("variable", out var v) && v.Literal is { } lit ? Camel(lit.AsText()) : "variable";

        private string Call(BlockNode n)
        {
            var f = FindFunction(n.Function);
            if (f is null) return $"{Pascal(n.Function ?? "Unknown")}()";
            var args = f.Parameters.Select(p =>
            {
                var entry = n.Inputs.FirstOrDefault(kv => string.Equals(kv.Key, p.Name, StringComparison.OrdinalIgnoreCase));
                return entry.Value is null ? (p.Type == BlockType.Number ? "0" : p.Type == BlockType.Boolean ? "false" : "\"\"") : Arg(entry.Value);
            });
            return $"{Pascal(f.Name)}({string.Join(", ", args)})";
        }

        private string Label(BlockDefinition? def, BlockNode n)
        {
            if (def is null) return n.Block;
            var label = def.Label;
            foreach (var input in def.Inputs)
            {
                var v = n.Inputs.TryGetValue(input.Name, out var a) && a.Literal is { } lit ? lit.AsText() : input.Default.AsText();
                label = label.Replace("{" + input.Name + "}", v.Length == 0 ? "anything" : v, StringComparison.Ordinal);
            }
            return label;
        }

        private static string Wrap(string expr) => expr.StartsWith('(') || !expr.Contains(' ') ? expr : $"({expr})";

        private static string Literal(BlockValue v) => v.Type switch
        {
            BlockType.Number => BlockValue.FormatNumber(v.AsNumber()),
            BlockType.Boolean => v.AsBool() ? "true" : "false",
            BlockType.List => $"[{string.Join(", ", v.AsList()!.Items.Select(Literal))}]",
            _ => "\"" + v.AsText().Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"",
        };

        private static string TypeOf(BlockValue v) => v.Type switch
        {
            BlockType.Number => "double",
            BlockType.Boolean => "bool",
            BlockType.Text => "string",
            BlockType.List => "List<Value>",
            _ => "Value",
        };

        private static string CsType(BlockType t) => t switch
        {
            BlockType.Number => "double",
            BlockType.Text => "string",
            BlockType.Boolean => "bool",
            BlockType.None => "void",
            _ => "Value",
        };

        private void Line(string text = "")
        {
            if (text.Length > 0) _sb.Append(' ', _indent * 4).Append(text);
            _sb.Append('\n');
        }

        private void Open() { Line("{"); _indent++; }
        private void Close() { _indent--; Line("}"); }
    }
}
