using Tessera.Input;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>A compiled script stack: the event that starts it and its body.</summary>
public sealed class CompiledStack
{
    internal CompiledStack(string id, HatEvent hat, string argument, string path, CSeq body)
    {
        Id = id; Event = hat; Argument = argument; Path = path; Body = body;
    }

    public string Id { get; }
    public HatEvent Event { get; }
    /// <summary>The hat's argument (key name, action, tag or message), normalized; empty when the hat has none.</summary>
    public string Argument { get; }
    public string Path { get; }
    internal CSeq Body { get; }
}

/// <summary>
/// Result of compiling a <see cref="BlockScriptDocument"/>: executable stacks plus every problem found. Compiled scripts
/// are immutable and shared by all objects using them; per-object state lives in <see cref="BlockContext"/>.
/// </summary>
public sealed class CompiledBlockScript
{
    internal CompiledBlockScript(BlockScriptDocument doc) => Document = doc;

    public BlockScriptDocument Document { get; }
    public IReadOnlyList<CompiledStack> Stacks => StackList;
    public IReadOnlyList<ValidationIssue> Issues { get; internal set; } = [];
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);

    internal readonly List<CompiledStack> StackList = new();
    internal readonly List<BlockVariable> ObjectVariables = new();
    /// <summary>Number of each object variable in <see cref="ObjectVariables"/>, by name.</summary>
    internal readonly Dictionary<string, int> ObjectSlots = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, CompiledFunction> Functions = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, BlockValue> SharedDefaults = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Validates and compiles block scripts. All semantic checks live here (unknown blocks, wrong shapes, type mismatches,
/// undeclared variables/functions/parameters, waits inside instant custom blocks...), so `tessera validate`, the editor's
/// error highlighting and the runtime agree. Every issue has the JSON path of the offending block and a fix hint.
/// </summary>
public static class BlockCompiler
{
    public static CompiledBlockScript Compile(BlockScriptDocument doc, IssueList issues, BlockLibrary? library = null, bool fastLoops = false)
    {
        var c = new Compiler(doc, issues, library ?? BlockLibrary.Default, fastLoops);
        return c.Run();
    }

    private sealed class Scope
    {
        public CompiledFunction? Function;
        public bool Instant;
        public readonly Dictionary<string, (int Slot, BlockType Type)> Params = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, (int Slot, BlockType Container)> Locals = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Scope Script = new();
    }

    private sealed class Compiler(BlockScriptDocument doc, IssueList issues, BlockLibrary lib, bool fastLoops)
    {
        private readonly LoopSpeed? _speed = fastLoops ? new LoopSpeed(doc, lib) : null;
        private readonly CompiledBlockScript _out = new(doc);
        private readonly Dictionary<string, (BlockVariable Var, int Slot)> _vars = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CompiledFunction> _functions = new(StringComparer.OrdinalIgnoreCase);
        private readonly int _issueStart = issues.Items.Count;

        public CompiledBlockScript Run()
        {
            var savedFile = issues.CurrentFile;
            if (doc.RelativePath is not null) issues.CurrentFile = doc.RelativePath;

            DeclareVariables();
            DeclareFunctions();
            foreach (var f in doc.Functions)
                if (_functions.TryGetValue(f.Name, out var cf) && ReferenceEquals(cf.Source, f))
                    cf.Body = CompileStatements(f.Body, FunctionScope(cf), Path(f.Path, "body"));

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in doc.Scripts)
            {
                if (!ids.Add(s.Id))
                    issues.Error(VisualScriptIssueCodes.DuplicateName, $"Two scripts use the id '{s.Id}'.", Path(s.Path, "id"), "Give each script a unique \"id\".");
                var hat = CompileHat(s);
                if (hat is null) continue;
                var body = CompileStatements(s.Body, Scope.Script, Path(s.Path, "body"));
                _out.StackList.Add(new CompiledStack(s.Id, hat.Value.Event, hat.Value.Arg, s.Path, body));
            }

            foreach (var (name, fn) in _functions) _out.Functions[name] = fn;
            _out.Issues = issues.Items.Skip(_issueStart).ToList();
            issues.CurrentFile = savedFile;
            return _out;
        }

        private static string Path(string parent, string child) => string.IsNullOrEmpty(parent) ? child : $"{parent}.{child}";

        // ---- declarations -------------------------------------------------------------------------------------

        private bool ValidName(string name, string what, string path)
        {
            if (name.Length is > 0 and <= 64 && !name.Contains('{') && !name.Contains('}')) return true;
            issues.Error(VisualScriptIssueCodes.InvalidName, $"The {what} name '{name}' is not allowed.", path, "Use 1-64 characters without '{' or '}'.");
            return false;
        }

        private void DeclareVariables()
        {
            for (int i = 0; i < doc.Variables.Count; i++)
            {
                var v = doc.Variables[i];
                var path = $"variables[{i}].name";
                if (!ValidName(v.Name, "variable", path)) continue;
                if (_vars.ContainsKey(v.Name))
                {
                    issues.Error(VisualScriptIssueCodes.DuplicateName, $"The variable '{v.Name}' is declared twice (names ignore case).", path, "Remove or rename one of them.");
                    continue;
                }
                int slot = -1;
                if (v.Scope == VariableScope.Object) { slot = _out.ObjectVariables.Count; _out.ObjectVariables.Add(v); _out.ObjectSlots[v.Name] = slot; }
                else _out.SharedDefaults.TryAdd(v.Name, v.Default);
                _vars[v.Name] = (v, slot);
            }
        }

        private void DeclareFunctions()
        {
            for (int i = 0; i < doc.Functions.Count; i++)
            {
                var f = doc.Functions[i];
                var path = string.IsNullOrEmpty(f.Path) ? $"functions[{i}]" : f.Path;
                f.Path = path;
                if (!ValidName(f.Name, "custom block", Path(path, "name"))) continue;
                if (_functions.ContainsKey(f.Name))
                {
                    issues.Error(VisualScriptIssueCodes.DuplicateName, $"The custom block '{f.Name}' is defined twice (names ignore case).", Path(path, "name"), "Rename or remove one of them.");
                    continue;
                }
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int p = 0; p < f.Parameters.Count; p++)
                    if (ValidName(f.Parameters[p].Name, "parameter", $"{path}.params[{p}].name") && !seen.Add(f.Parameters[p].Name))
                        issues.Error(VisualScriptIssueCodes.DuplicateName, $"Parameter '{f.Parameters[p].Name}' appears twice.", $"{path}.params[{p}].name", "Give each parameter a different name.");
                for (int l = 0; l < f.Locals.Count; l++)
                    if (ValidName(f.Locals[l].Name, "local variable", $"{path}.locals[{l}].name") && !seen.Add(f.Locals[l].Name))
                        issues.Error(VisualScriptIssueCodes.DuplicateName, $"Local variable '{f.Locals[l].Name}' has the same name as a parameter or another local.", $"{path}.locals[{l}].name", "Rename it.");

                bool instant = f.Instant || f.Returns != BlockType.None;
                var cf = new CompiledFunction(f, f.Parameters.Count + f.Locals.Count, instant)
                {
                    LocalDefaults = f.Locals.Select(l => l.Default).ToArray(),
                };
                _functions[f.Name] = cf;
            }
        }

        private static Scope FunctionScope(CompiledFunction f)
        {
            var s = new Scope { Function = f, Instant = f.Instant };
            for (int i = 0; i < f.Source.Parameters.Count; i++) s.Params.TryAdd(f.Source.Parameters[i].Name, (i, f.Source.Parameters[i].Type));
            for (int i = 0; i < f.Source.Locals.Count; i++) s.Locals.TryAdd(f.Source.Locals[i].Name, (f.Source.Parameters.Count + i, f.Source.Locals[i].Container));
            return s;
        }

        // ---- hats ---------------------------------------------------------------------------------------------

        private (HatEvent Event, string Arg)? CompileHat(BlockStack s)
        {
            if (s.Event is not { } node)
            {
                issues.Warning(VisualScriptIssueCodes.MissingEvent, "These blocks are not under an event block, so they never run.", Path(s.Path, "event"),
                    "Drag them under an event such as \"when game starts\" (\"event\": { \"block\": \"events.whenGameStarts\" }), or delete them.");
                return null;
            }
            var path = string.IsNullOrEmpty(node.Path) ? Path(s.Path, "event") : node.Path;
            var def = lib.Get(node.Block);
            if (def is null) { UnknownBlock(node, path); return null; }
            if (def.Shape != BlockShape.Hat)
            {
                issues.Error(VisualScriptIssueCodes.WrongShape, $"'{def.Id}' is not an event block, so it cannot start a script.", Path(path, "block"),
                    "Start the script with an event such as \"events.whenGameStarts\" and move this block into \"body\".");
                return null;
            }
            CheckUnknownInputs(node, def, path);
            string arg = "";
            if (def.Inputs.Count > 0)
            {
                var input = def.Inputs[0];
                var ipath = Path(Path(path, "inputs"), input.Name);
                if (node.Inputs.TryGetValue(input.Name, out var a))
                {
                    if (a.Node is not null)
                        issues.Error(VisualScriptIssueCodes.HatInputNotLiteral, $"The '{input.Name}' of an event block must be a plain value, not a block.", ipath,
                            $"Write a value such as \"{input.Default.AsText()}\".");
                    else arg = a.Literal!.Value.AsText();
                }
                else arg = input.Default.AsText();
                if (def.Event == HatEvent.KeyPressed)
                {
                    if (InputNames.TryParseKey(arg, out var key)) arg = key.ToString();
                    else issues.Error(VisualScriptIssueCodes.InvalidOption, $"'{arg}' is not a key name.", ipath,
                        InputNames.SuggestKey(arg) is { } sug ? $"Did you mean \"{sug}\"?" : "Use a key name such as \"Space\", \"A\" or \"Left\" (see docs/ai/INPUT.md).");
                }
            }
            return (def.Event, arg);
        }

        // ---- statements ---------------------------------------------------------------------------------------

        private CSeq CompileStatements(List<BlockNode> nodes, Scope scope, string path)
        {
            var list = new List<CStmt>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (string.IsNullOrEmpty(n.Path)) n.Path = $"{path}[{i}]";
                var s = CompileStatement(n, scope);
                if (s is null) continue;
                list.Add(s);
                if (IsCap(n) && i < nodes.Count - 1)
                {
                    issues.Warning(VisualScriptIssueCodes.Unreachable, $"The blocks after '{n.Block}' never run.", $"{path}[{i + 1}]",
                        "Remove them, or move them above the stop/return/delete block.");
                    break;
                }
            }
            return new CSeq(list.ToArray());
        }

        private bool IsCap(BlockNode n) => lib.Get(n.Block)?.Shape == BlockShape.Cap;

        private CStmt? CompileStatement(BlockNode node, Scope scope)
        {
            var path = node.Path;
            var def = lib.Get(node.Block);
            if (def is null) { UnknownBlock(node, path); return null; }
            if (def.Shape == BlockShape.Hat)
            {
                issues.Error(VisualScriptIssueCodes.WrongShape, $"The event block '{def.Id}' can only start a script, not sit inside one.", Path(path, "block"),
                    "Make it the \"event\" of a new script.");
                return null;
            }
            if (!def.IsStatement && def.Control != BlockControl.CallFunction)
            {
                issues.Error(VisualScriptIssueCodes.WrongShape, $"'{def.Id}' is a value block; it can't be used on its own as a step.", Path(path, "block"),
                    "Put it inside another block's input, e.g. \"set variable to\" or \"if\".");
                return null;
            }
            if (def.Control != BlockControl.CallFunction) CheckUnknownInputs(node, def, path);
            CheckBranches(node, def, path);

            CStmt? result;
            switch (def.Control)
            {
                case BlockControl.If:
                    result = new CIf(Arg(node, def, "condition", scope), Branch(node, "then", scope), null);
                    break;
                case BlockControl.IfElse:
                    result = new CIf(Arg(node, def, "condition", scope), Branch(node, "then", scope), Branch(node, "else", scope));
                    break;
                case BlockControl.Repeat:
                    result = new CLoop(CLoop.Kind.Times, Arg(node, def, "times", scope), Branch(node, "body", scope), Turns(node, scope));
                    break;
                case BlockControl.RepeatUntil:
                    result = new CLoop(CLoop.Kind.Until, Arg(node, def, "condition", scope), Branch(node, "body", scope), Turns(node, scope));
                    break;
                case BlockControl.Forever:
                    if (scope.Instant) WaitInInstant(path, "\"forever\" never ends");
                    result = new CLoop(CLoop.Kind.Forever, null, Branch(node, "body", scope), Turns(node, scope));
                    break;
                case BlockControl.Wait:
                    if (scope.Instant) WaitInInstant(path, "\"wait\" pauses the script");
                    result = new CWait(Arg(node, def, "seconds", scope)) { CanYield = true };
                    break;
                case BlockControl.WaitUntil:
                    if (scope.Instant) WaitInInstant(path, "\"wait until\" pauses the script");
                    result = new CWaitUntil(Arg(node, def, "condition", scope)) { CanYield = true };
                    break;
                case BlockControl.Stop:
                    result = new CStop();
                    break;
                case BlockControl.ForEach:
                {
                    var item = ResolveVariable(node, scope, assigns: true);
                    var list = ResolveVariable(node, scope, "list", want: BlockType.List);
                    var body = Branch(node, "body", scope);
                    result = item is null || list is null ? null : new CForEach(item.Value, list.Value, body, Turns(node, scope));
                    break;
                }
                case BlockControl.SetVariable:
                case BlockControl.ChangeVariable:
                {
                    var v = ResolveVariable(node, scope, assigns: true);
                    var valueName = def.Control == BlockControl.SetVariable ? "value" : "amount";
                    var value = Arg(node, def, valueName, scope);
                    result = v is null ? null : new CSetVar(v.Value, value, def.Control == BlockControl.ChangeVariable);
                    break;
                }
                case BlockControl.ShowVariable:
                case BlockControl.HideVariable:
                {
                    var input = def.Inputs[0];
                    var want = input.Kind switch { InputKind.List => BlockType.List, InputKind.Dictionary => BlockType.Dictionary, _ => BlockType.None };
                    var v = ResolveVariable(node, scope, input.Name, want: want);
                    if (v is { IsLocal: true })
                    {
                        issues.Error(VisualScriptIssueCodes.TypeMismatch, $"'{v.Value.Name}' only exists inside this custom block, so it can't be shown on the screen.",
                            Serialization.Json.JoinKey(Path(path, "inputs"), input.Name), "Choose one of the script's own variables.");
                        return null;
                    }
                    result = v is null ? null : new CShowVar(v.Value, def.Control == BlockControl.ShowVariable);
                    break;
                }
                case BlockControl.CallFunction:
                {
                    var invoke = ResolveCall(node, scope);
                    if (invoke is null) return null;
                    if (scope.Instant && !invoke.Function.Instant)
                        WaitInInstant(path, $"it calls '{invoke.Function.Source.Name}', which can wait (mark that custom block \"instant\")");
                    result = new CCallStmt(invoke);
                    break;
                }
                case BlockControl.Return:
                {
                    if (scope.Function is null)
                    {
                        issues.Error(VisualScriptIssueCodes.OutsideFunction, "\"return\" can only be used inside a custom block.", Path(path, "block"),
                            "Use \"stop this script\" to end a script.");
                        return null;
                    }
                    var expected = scope.Function.Source.Returns == BlockType.None ? BlockType.Any : scope.Function.Source.Returns;
                    var value = node.Inputs.ContainsKey("value") ? CompileArg(node.Inputs["value"], expected, Path(Path(path, "inputs"), "value"), scope) : null;
                    result = new CReturn(value);
                    break;
                }
                case BlockControl.None when def.WaitInput is { } seconds:
                    if (scope.Instant) WaitInInstant(path, $"\"{def.Id}\" pauses the script");
                    result = new CTimed(def, Args(node, def, scope), def.Inputs.ToList().FindIndex(i => i.Name == seconds)) { CanYield = true };
                    break;
                case BlockControl.None when def.WaitWhile is not null:
                    if (scope.Instant) WaitInInstant(path, $"\"{def.Id}\" pauses the script");
                    result = new CWaitWhile(def, Args(node, def, scope)) { CanYield = true };
                    break;
                case BlockControl.None:
                    result = new CSimple(def, Args(node, def, scope));
                    break;
                default:
                    issues.Error(VisualScriptIssueCodes.WrongShape, $"'{def.Id}' can't be used as a step.", Path(path, "block"), "Put it inside another block's input.");
                    return null;
            }
            if (result is not null) result.Path = path;
            return result;
        }

        private LoopTurns Turns(BlockNode loop, Scope scope) =>
            scope.Instant ? LoopTurns.AtOnce : _speed?.IsFast(loop) == true ? LoopTurns.Fast : LoopTurns.OnePerFrame;

        private CSeq Branch(BlockNode node, string name, Scope scope) =>
            node.Branches.TryGetValue(name, out var list) ? CompileStatements(list, scope, Path(Path(node.Path, "branches"), name)) : new CSeq([]);

        private void CheckBranches(BlockNode node, BlockDefinition def, string path)
        {
            foreach (var name in node.Branches.Keys)
                if (!def.Branches.Contains(name))
                    issues.Error(VisualScriptIssueCodes.UnknownBranch, $"'{def.Id}' has no branch \"{name}\".", Path(Path(path, "branches"), name),
                        def.Branches.Count == 0 ? "This block does not hold other blocks; remove \"branches\"." : $"Use {string.Join(" or ", def.Branches.Select(b => $"\"{b}\""))}.");
        }

        private void CheckUnknownInputs(BlockNode node, BlockDefinition def, string path)
        {
            foreach (var key in node.Inputs.Keys)
                if (def.FindInput(key) is null)
                    issues.Error(VisualScriptIssueCodes.UnknownInput, $"'{def.Id}' has no input \"{key}\".", Serialization.Json.JoinKey(Path(path, "inputs"), key),
                        def.Inputs.Count == 0 ? "This block takes no inputs; remove \"inputs\"." : $"Its inputs are: {string.Join(", ", def.Inputs.Select(i => i.Name))}.");
        }

        private void WaitInInstant(string path, string why) =>
            issues.Error(VisualScriptIssueCodes.WaitInInstant, $"This custom block runs instantly (it is \"instant\" or returns a value), but {why}.", path,
                "Remove the waiting block, or make the custom block non-instant (no \"instant\", \"returns\": \"none\").");

        private static bool IsCodeBlock(BlockNode node) => node.Block.StartsWith(CodeBlocks.IdPrefix, StringComparison.Ordinal);

        private void UnknownBlock(BlockNode node, string path)
        {
            if (node.IsDamaged)
            {
                issues.Error(VisualScriptIssueCodes.DamagedBlock, "A block here is damaged and can't be read. It is kept in the file as it is.", path,
                    "Repair it in the file, or delete it on the Blocks page.");
                return;
            }
            if (IsCodeBlock(node))
            {
                // C# blocks exist only while the project's scripts are loaded (validation never runs scripts), so a missing
                // one is a warning; the block is skipped.
                issues.Warning(VisualScriptIssueCodes.UnknownBlock, $"C# block \"{node.Block}\" is not available, so it is skipped.", Path(path, "block"),
                    "Load the project's C# scripts (they must compile and the project must be trusted), or check the [Block] method still exists.");
                return;
            }
            var sug = lib.Suggest(node.Block);
            issues.Error(VisualScriptIssueCodes.UnknownBlock, $"Unknown block \"{node.Block}\".", Path(path, "block"),
                sug is not null ? $"Did you mean \"{sug}\"? Run 'tessera blocks' for the full list." : "Run 'tessera blocks' for the list of block ids.");
        }

        // ---- expressions --------------------------------------------------------------------------------------

        private CExpr[] Args(BlockNode node, BlockDefinition def, Scope scope)
        {
            var args = new CExpr[def.Inputs.Count];
            for (int i = 0; i < def.Inputs.Count; i++) args[i] = Arg(node, def, def.Inputs[i].Name, scope);
            return args;
        }

        private CExpr Arg(BlockNode node, BlockDefinition def, string name, Scope scope)
        {
            var input = def.FindInput(name)!;
            var path = Serialization.Json.JoinKey(Path(node.Path, "inputs"), name);
            if (input.Kind is InputKind.List or InputKind.Dictionary)
            {
                var want = input.Kind == InputKind.List ? BlockType.List : BlockType.Dictionary;
                return ResolveVariable(node, scope, name, want: want) is { } container ? new CGetContainer(container, want) : new CLiteral(BlockValue.EmptyText);
            }
            if (!node.Inputs.TryGetValue(name, out var arg)) return new CLiteral(input.Default);
            if (input.Kind == InputKind.Dropdown && arg.Literal is { } lit && input.Options is { Count: > 0 } options)
            {
                var match = options.FirstOrDefault(o => string.Equals(o, lit.AsText(), StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    var sug = options.MinBy(o => Serialization.Json.Distance(o, lit.AsText()));
                    issues.Error(VisualScriptIssueCodes.InvalidOption, $"'{lit.AsText()}' is not an option for \"{name}\".", path,
                        sug is not null && Serialization.Json.Distance(sug, lit.AsText()) <= 3 ? $"Did you mean \"{sug}\"?" : $"Use one of: {string.Join(", ", options.Take(12))}{(options.Count > 12 ? ", ..." : "")}.");
                    return new CLiteral(input.Default);
                }
                return new CLiteral(BlockValue.Text(match));
            }
            return CompileArg(arg, input.Type, path, scope);
        }

        private CExpr CompileArg(BlockArg arg, BlockType expected, string path, Scope scope)
        {
            if (arg.Literal is { } lit)
            {
                CheckLiteral(lit, expected, path);
                return new CLiteral(lit);
            }
            var node = arg.Node!;
            if (string.IsNullOrEmpty(node.Path)) node.Path = path;
            var (expr, produced) = CompileExpression(node, scope);
            if (expr is null) return new CLiteral(BlockValue.Zero);
            CheckProduced(produced, expected, node);
            return expr;
        }

        private void CheckLiteral(BlockValue lit, BlockType expected, string path)
        {
            switch (expected)
            {
                case BlockType.Number when !lit.IsNumeric:
                    issues.Error(VisualScriptIssueCodes.TypeMismatch, $"Expected a number here, but got \"{lit.AsText()}\".", path, "Write a number such as 10 or 0.5.");
                    break;
                case BlockType.Boolean when lit.Type != BlockType.Boolean && !(lit.Type == BlockType.Text && lit.AsText() is "true" or "false"):
                    issues.Error(VisualScriptIssueCodes.TypeMismatch, $"Expected true/false here, but got {lit.AsText()}.", path,
                        "Write true or false, or put a true/false block here (e.g. \"logic.lessThan\").");
                    break;
                case BlockType.Vector when lit.Type != BlockType.Vector && !BlockValue.TryParseVector(lit.AsText(), out _):
                    issues.Error(VisualScriptIssueCodes.TypeMismatch, $"Expected a vector here, but got \"{lit.AsText()}\".", path,
                        "Write two or three numbers with commas between them, such as 3, 4 or 0, 1, 0, or put a vector block here.");
                    break;
            }
        }

        private void CheckProduced(BlockType produced, BlockType expected, BlockNode node)
        {
            if (produced == BlockType.None)
            {
                issues.Error(VisualScriptIssueCodes.NoResult, $"'{Describe(node)}' gives no value, so it can't be used here.", node.Path,
                    "Use a block that reports a value, or give the custom block a \"returns\" type and a \"return\" block.");
                return;
            }
            if (produced == BlockType.Any || expected is BlockType.Any or BlockType.Text) return;
            if (expected == BlockType.Vector && produced is not (BlockType.Vector or BlockType.Object))
            {
                issues.Error(VisualScriptIssueCodes.TypeMismatch, $"Expected a vector here, but '{Describe(node)}' reports a {produced.ToString().ToLowerInvariant()}.", node.Path,
                    "Use a vector block such as \"vectors.make\" or \"vectors.myPosition\".");
                return;
            }
            if (produced == BlockType.Vector && expected is BlockType.Number or BlockType.Boolean or BlockType.Object)
            {
                issues.Error(VisualScriptIssueCodes.TypeMismatch, $"'{Describe(node)}' reports a vector, which can't be used as a {expected.ToString().ToLowerInvariant()}.", node.Path,
                    "Take one number out of it with \"vectors.part\" (x, y or z) or \"vectors.length\".");
                return;
            }
            if (expected == BlockType.Object && produced is BlockType.Number or BlockType.Boolean)
            {
                issues.Warning(VisualScriptIssueCodes.TypeMismatch, $"Expected an object here, but '{Describe(node)}' reports a {produced.ToString().ToLowerInvariant()}.", node.Path,
                    "Write the object's name, or use a block that reports an object, such as \"objects.named\" or \"objects.touched\".");
                return;
            }
            if (expected == BlockType.Boolean && produced != BlockType.Boolean)
                issues.Error(VisualScriptIssueCodes.TypeMismatch, $"Expected a true/false block here, but '{Describe(node)}' reports a {produced.ToString().ToLowerInvariant()}.", node.Path,
                    "Use a pointed (true/false) block such as \"logic.equals\" or \"logic.lessThan\".");
            else if (expected == BlockType.Number && produced != BlockType.Number)
                issues.Warning(VisualScriptIssueCodes.TypeMismatch, $"Expected a number here, but '{Describe(node)}' reports a {produced.ToString().ToLowerInvariant()} (it will be converted).", node.Path,
                    "Use a block that reports a number.");
        }

        private static string Describe(BlockNode n) => n.Function ?? n.Parameter ?? n.Block;

        private (CExpr? Expr, BlockType Type) CompileExpression(BlockNode node, Scope scope)
        {
            var def = lib.Get(node.Block);
            if (def is null)
            {
                UnknownBlock(node, node.Path);
                return IsCodeBlock(node) ? (new CLiteral(BlockValue.Zero), BlockType.Any) : (null, BlockType.Any);
            }
            switch (def.Control)
            {
                case BlockControl.GetVariable:
                {
                    var v = ResolveVariable(node, scope);
                    return v is null ? (null, BlockType.Any) : (new CGetVar(v.Value), BlockType.Any);
                }
                case BlockControl.GetParameter:
                {
                    if (scope.Function is null)
                    {
                        issues.Error(VisualScriptIssueCodes.OutsideFunction, $"The parameter '{node.Parameter}' can only be used inside its custom block.", node.Path,
                            "Use a variable instead, or move these blocks into the custom block.");
                        return (null, BlockType.Any);
                    }
                    if (node.Parameter is null || !scope.Params.TryGetValue(node.Parameter, out var p))
                    {
                        issues.Error(VisualScriptIssueCodes.UnknownParameter, $"'{scope.Function.Source.Name}' has no parameter '{node.Parameter}'.", node.Path,
                            scope.Params.Count == 0 ? "Add it to the custom block's \"params\"." : $"Its parameters are: {string.Join(", ", scope.Params.Keys)}.");
                        return (null, BlockType.Any);
                    }
                    return (new CGetParam(p.Slot), p.Type);
                }
                case BlockControl.CallFunction:
                {
                    var invoke = ResolveCall(node, scope);
                    if (invoke is null) return (null, BlockType.Any);
                    if (invoke.Function.Source.Returns == BlockType.None) return (null, BlockType.None);
                    return (new CCallExpr(invoke), invoke.Function.Source.Returns);
                }
            }
            if (!def.IsExpression)
            {
                issues.Error(VisualScriptIssueCodes.WrongShape, $"'{def.Id}' is a step, not a value; it can't go inside an input.", Path(node.Path, "block"),
                    "Put it in a stack (\"body\" or a branch) instead.");
                return (null, BlockType.Any);
            }
            CheckUnknownInputs(node, def, node.Path);
            if (node.Branches.Count > 0) CheckBranches(node, def, node.Path);
            return (new CCall(def, Args(node, def, scope), node.Path), def.ReturnType);
        }

        /// <param name="input">"variable" for variable blocks, or the name of an <see cref="InputKind.List"/> / <see cref="InputKind.Dictionary"/> input.</param>
        /// <param name="assigns">True for blocks that overwrite the variable, which a list or dictionary doesn't allow.</param>
        /// <param name="want">List or Dictionary when the input must name one; None for a plain variable.</param>
        private VarRef? ResolveVariable(BlockNode node, Scope scope, string input = "variable", bool assigns = false, BlockType want = BlockType.None)
        {
            var kind = want switch { BlockType.List => "list", BlockType.Dictionary => "dictionary", _ => "variable" };
            var example = want switch { BlockType.List => "[]", BlockType.Dictionary => "{}", _ => "0" };
            var path = Serialization.Json.JoinKey(Path(node.Path, "inputs"), input);
            if (!node.Inputs.TryGetValue(input, out var a) || a.Literal is not { } lit || lit.AsText().Length == 0)
            {
                issues.Error(VisualScriptIssueCodes.UnknownVariable, $"No {kind} chosen.", path,
                    want == BlockType.None ? "Set \"variable\" to the name of a variable from \"variables\"."
                        : $"Set \"{input}\" to the name of a variable whose \"default\" is a {kind}, such as {example}.");
                return null;
            }
            var name = lit.AsText();
            VarRef? found = null;
            var container = BlockType.None;
            if (scope.Locals.TryGetValue(name, out var local)) { found = new VarRef(VariableScope.Object, local.Slot, name, IsLocal: true); container = local.Container; }
            else if (_vars.TryGetValue(name, out var v)) { found = new VarRef(v.Var.Scope, v.Slot, v.Var.Name, IsLocal: false); container = v.Var.Container; }
            if (found is not null)
            {
                if (want != BlockType.None && container != want)
                {
                    issues.Error(VisualScriptIssueCodes.TypeMismatch, $"'{name}' is not a {kind}.", path, $"Choose a {kind}, or give the variable {example} as its \"default\".");
                    return null;
                }
                if (assigns && container != BlockType.None)
                {
                    var what = container == BlockType.List ? "list" : "dictionary";
                    issues.Error(VisualScriptIssueCodes.TypeMismatch, $"'{name}' is a {what}, so it can't be set or changed like a single value.", path,
                        container == BlockType.List ? "Use list blocks such as \"lists.add\", \"lists.replace\" or \"lists.clear\"."
                            : "Use dictionary blocks such as \"dictionaries.set\", \"dictionaries.remove\" or \"dictionaries.clear\".");
                    return null;
                }
                return found;
            }
            var all = _vars.Keys.Concat(scope.Locals.Keys).ToList();
            var sug = all.MinBy(k => Serialization.Json.Distance(k, name));
            issues.Error(VisualScriptIssueCodes.UnknownVariable, $"Unknown {kind} '{name}'.", path,
                sug is not null && Serialization.Json.Distance(sug, name) <= 3 ? $"Did you mean '{sug}'? Otherwise add {{ \"name\": \"{name}\" }} to \"variables\"."
                    : $"Add {{ \"name\": \"{name}\", \"default\": {example} }} to the script's \"variables\".");
            return null;
        }

        private CInvoke? ResolveCall(BlockNode node, Scope scope)
        {
            var path = node.Path;
            if (string.IsNullOrWhiteSpace(node.Function) || !_functions.TryGetValue(node.Function, out var fn))
            {
                var sug = node.Function is null ? null : _functions.Keys.MinBy(k => Serialization.Json.Distance(k, node.Function));
                issues.Error(VisualScriptIssueCodes.UnknownFunction, $"Unknown custom block '{node.Function}'.", Path(path, "function"),
                    sug is not null && Serialization.Json.Distance(sug, node.Function!) <= 3 ? $"Did you mean '{sug}'?"
                        : "Define it in the script's \"functions\" (name, params, body), then call it with \"function\": \"<name>\".");
                return null;
            }
            var src = fn.Source;
            foreach (var key in node.Inputs.Keys)
                if (!src.Parameters.Any(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)))
                    issues.Error(VisualScriptIssueCodes.UnknownParameter, $"'{src.Name}' has no parameter '{key}'.", Serialization.Json.JoinKey(Path(path, "inputs"), key),
                        src.Parameters.Count == 0 ? "It takes no parameters; remove \"inputs\"." : $"Its parameters are: {string.Join(", ", src.Parameters.Select(p => p.Name))}.");
            var args = new CExpr[src.Parameters.Count];
            for (int i = 0; i < src.Parameters.Count; i++)
            {
                var p = src.Parameters[i];
                var entry = node.Inputs.FirstOrDefault(kv => string.Equals(kv.Key, p.Name, StringComparison.OrdinalIgnoreCase));
                args[i] = entry.Value is null
                    ? new CLiteral(p.Type == BlockType.Number ? BlockValue.Zero : p.Type == BlockType.Boolean ? BlockValue.False : BlockValue.EmptyText)
                    : CompileArg(entry.Value, p.Type, Serialization.Json.JoinKey(Path(path, "inputs"), entry.Key), scope);
            }
            return new CInvoke(fn, args);
        }
    }
}
