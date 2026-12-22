using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>An input value: a literal, or a nested reporter/boolean block.</summary>
public sealed class BlockArg
{
    public BlockArg(BlockValue literal) => Literal = literal;
    public BlockArg(BlockNode node) => Node = node;

    public BlockValue? Literal { get; set; }
    public BlockNode? Node { get; set; }

    public BlockArg Clone() => Node is not null ? new BlockArg(Node.Clone()) : new BlockArg(Literal ?? BlockValue.EmptyText);
}

/// <summary>One block in a script: its definition id, inputs, nested stacks and (for calls/parameters) a target name.</summary>
public sealed class BlockNode
{
    public BlockNode(string block) => Block = block;

    /// <summary>Definition id, e.g. "movement.moveBy".</summary>
    public string Block { get; set; }
    /// <summary>Inputs by name (insertion order preserved for stable files).</summary>
    public Dictionary<string, BlockArg> Inputs { get; } = new(StringComparer.Ordinal);
    /// <summary>Nested stacks of C-blocks by branch name ("then", "else", "body").</summary>
    public Dictionary<string, List<BlockNode>> Branches { get; } = new(StringComparer.Ordinal);
    /// <summary>Function name for "functions.call".</summary>
    public string? Function { get; set; }
    /// <summary>Parameter name for "functions.parameter".</summary>
    public string? Parameter { get; set; }
    /// <summary>Optional note shown next to the block.</summary>
    public string? Comment { get; set; }
    /// <summary>JSON path of this block in the file it was loaded from (diagnostics only).</summary>
    public string Path { get; set; } = "";
    /// <summary>What in this block could not be read. It is written back as it was.</summary>
    internal KeptJson? Kept { get; set; }

    /// <summary>The block id of <see cref="IsDamaged"/> blocks. No block has it, so they never run.</summary>
    public const string DamagedId = "damaged";
    /// <summary>
    /// True for a place in the file that holds no readable block. It is a block like any other for moving and deleting, and is
    /// written back exactly as it was found.
    /// </summary>
    public bool IsDamaged => Raw is not null;
    /// <summary>What the file has here: one value, or several when the rest of a list is too much to read.</summary>
    internal IReadOnlyList<JsonNode?>? Raw { get; private init; }
    /// <summary>The value stands where a list of blocks should be.</summary>
    internal bool IsWholeList { get; private init; }

    internal static BlockNode Damaged(JsonNode? raw, string path, bool wholeList = false) => Damaged([raw?.DeepClone()], path, wholeList);
    internal static BlockNode Damaged(IReadOnlyList<JsonNode?> raw, string path, bool wholeList = false) =>
        new(DamagedId) { Raw = raw, Path = path, IsWholeList = wholeList };

    public BlockNode Clone()
    {
        var c = new BlockNode(Block) { Function = Function, Parameter = Parameter, Comment = Comment, Path = Path, Kept = Kept, Raw = Raw, IsWholeList = IsWholeList };
        foreach (var (k, v) in Inputs) c.Inputs[k] = v.Clone();
        foreach (var (k, v) in Branches) c.Branches[k] = v.Select(n => n.Clone()).ToList();
        return c;
    }
}

/// <summary>Where a variable lives.</summary>
public enum VariableScope
{
    /// <summary>One value per object running the script (default).</summary>
    Object,
    /// <summary>One value shared by every script in the playing scene.</summary>
    Scene,
    /// <summary>One value shared by the whole game (kept when the game goes to another scene).</summary>
    Global,
}

public sealed class BlockVariable
{
    public string Name { get; set; } = "";
    public VariableScope Scope { get; set; }
    /// <summary>Show the value in a box on the screen from the start of the game (the checkbox next to it in the palette).</summary>
    public bool Show { get; set; }
    /// <summary>Start value. A list here makes the variable a list variable; a dictionary makes it a dictionary variable.</summary>
    public BlockValue Default { get; set; } = BlockValue.Zero;
    public bool IsList => Default.Type == BlockType.List;
    public bool IsDictionary => Default.Type == BlockType.Dictionary;
    /// <summary>List, Dictionary, or None for a variable that holds one value.</summary>
    public BlockType Container => Default.IsContainer ? Default.Type : BlockType.None;
    internal KeptJson? Kept { get; set; }
}

public sealed record BlockParameter(string Name, BlockType Type)
{
    internal KeptJson? Kept { get; init; }
}

/// <summary>A custom block ("make a block"): a named function with parameters, optional result and local variables.</summary>
public sealed class BlockFunction
{
    public string Name { get; set; } = "";
    public List<BlockParameter> Parameters { get; } = new();
    /// <summary>Result type; <see cref="BlockType.None"/> for a statement block.</summary>
    public BlockType Returns { get; set; } = BlockType.None;
    public List<BlockVariable> Locals { get; } = new();
    /// <summary>Run without yielding between loop repeats ("run without screen refresh"). Always true for value-returning functions.</summary>
    public bool Instant { get; set; }
    public List<BlockNode> Body { get; } = new();
    public Vector2 Position { get; set; }
    public bool Collapsed { get; set; }
    public string Path { get; set; } = "";
    internal KeptJson? Kept { get; set; }
}

/// <summary>An independent stack: an event hat followed by statements.</summary>
public sealed class BlockStack
{
    public string Id { get; set; } = Ids.New();
    /// <summary>The event hat that starts the stack, or null for a loose stack (kept while editing; never runs).</summary>
    public BlockNode? Event { get; set; } = new("events.whenGameStarts");
    public List<BlockNode> Body { get; } = new();
    public Vector2 Position { get; set; }
    public bool Collapsed { get; set; }
    public string Path { get; set; } = "";
    internal KeptJson? Kept { get; set; }
}

public sealed class BlockComment
{
    public string Id { get; set; } = Ids.New();
    public string Text { get; set; } = "";
    public Vector2 Position { get; set; }
    /// <summary>Id of the script stack the comment belongs to, or null for a free comment.</summary>
    public string? AttachedTo { get; set; }
    internal KeptJson? Kept { get; set; }
}

/// <summary>
/// A visual (block) script document: <c>VisualScripts/&lt;Name&gt;.blocks.json</c>. A tree, not a graph: scripts are stacks of
/// statements whose inputs nest reporter blocks. Loading never throws; problems go to an <see cref="IssueList"/> with
/// JSON paths. What can't be read is kept and written back as it was (<see cref="HasDamage"/>). Semantic checks (block ids, types, variables) are done by <see cref="BlockCompiler"/>.
/// </summary>
public sealed class BlockScriptDocument
{
    public const string FileExtension = ".blocks.json";
    public const string Folder = "VisualScripts";
    /// <summary>Limits that keep hostile or broken files from exhausting memory or the stack.</summary>
    public const int MaxBlocks = 20_000, MaxDepth = 64, MaxScripts = 1_000;

    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Script";
    public string Description { get; set; } = "";
    public List<BlockVariable> Variables { get; } = new();
    public List<BlockFunction> Functions { get; } = new();
    public List<BlockStack> Scripts { get; } = new();
    public List<BlockComment> Comments { get; } = new();
    /// <summary>Project-relative path when loaded from disk.</summary>
    public string? RelativePath { get; set; }
    private KeptJson? Kept { get; set; }

    private static readonly string[] DocKeys = ["formatVersion", "id", "name", "description", "variables", "functions", "scripts", "comments"];
    private static readonly string[] VarKeys = ["name", "scope", "default", "show"];
    private static readonly string[] FuncKeys = ["name", "params", "returns", "locals", "instant", "body", "position", "collapsed"];
    private static readonly string[] ParamKeys = ["name", "type"];
    private static readonly string[] ScriptKeys = ["id", "event", "body", "position", "collapsed"];
    private static readonly string[] CommentKeys = ["id", "text", "position", "attachedTo"];
    private static readonly string[] NodeKeys = ["block", "inputs", "branches", "function", "parameter", "comment"];

    // =================================================================================================== reading

    public static BlockScriptDocument? Deserialize(string text, IssueList issues)
    {
        var root = Json.ParseObject(text, issues);
        if (root is null || !FormatMigrations.Migrate(DocumentKind.VisualScript, root, issues, out _)) return null;
        var r = new Reader(issues);
        return r.ReadDocument(root);
    }

    private sealed class Reader(IssueList issues)
    {
        private int _blocks;

        public BlockScriptDocument? ReadDocument(JsonObject root)
        {
            int first = issues.Items.Count;
            Json.CheckUnknownKeys(root, DocKeys, "", issues, "block script");
            var id = Json.ReadId(root, "id", "", issues, required: true);
            if (id is null) return null;
            var doc = new BlockScriptDocument
            {
                Id = id,
                Name = Json.ReadString(root, "name", "", issues, required: false, fallback: id) ?? id,
                Description = Json.ReadString(root, "description", "", issues, required: false, fallback: "") ?? "",
            };
            KeptJson? kept = null;
            ReadList(root, "variables", "", ref kept, ReadVariable, doc.Variables);
            ReadList(root, "functions", "", ref kept, ReadFunction, doc.Functions);
            ReadList(root, "scripts", "", ref kept, (o, p) =>
            {
                if (doc.Scripts.Count < MaxScripts) return ReadStack(o, p);
                if (!_tooManyScripts)
                    issues.Error(VisualScriptIssueCodes.TooLarge, $"More than {MaxScripts} scripts in one file; the rest are ignored.", p, "Split the scripts into several files.");
                _tooManyScripts = true;
                return null;
            }, doc.Scripts);
            ReadList(root, "comments", "", ref kept, (o, p) =>
            {
                int before = issues.Items.Count;
                Json.CheckUnknownKeys(o, CommentKeys, p, issues, "comment");
                var c = new BlockComment
                {
                    Id = Json.ReadId(o, "id", p, issues, required: false) ?? Ids.New(),
                    Text = Json.ReadString(o, "text", p, issues, required: false, fallback: "") ?? "",
                    Position = ReadPosition(o, p),
                    AttachedTo = o["attachedTo"] is null ? null : Json.ReadId(o, "attachedTo", p, issues, required: false),
                };
                c.Kept = KeptJson.Collect(o, p, CommentKeys, [], issues, before, () => CommentJson(c), except: ["id"]);
                return c;
            }, doc.Comments);
            doc.Kept = KeptJson.Collect(root, "", DocKeys, ["variables", "functions", "scripts", "comments"], issues, first, doc.ToJson, kept);
            return doc;
        }

        private bool _tooManyScripts;

        /// <summary>Reads the entries of a list. An entry that is no object, or that gives nothing, is kept as it is.</summary>
        private void ReadList<T>(JsonObject parent, string key, string path, ref KeptJson? kept, Func<JsonObject, string, T?> read, List<T> into) where T : class
        {
            if (!parent.TryGetPropertyValue(key, out var node) || node is null) return;
            var p = Json.Join(path, key);
            if (node is not JsonArray arr)
            {
                issues.Error(IssueCodes.WrongType, $"\"{key}\" must be an array, but got {Json.Describe(node)}.", p, $"Write \"{key}\": [ ... ].");
                return;
            }
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JsonObject o)
                {
                    if (read(o, $"{p}[{i}]") is { } item) { into.Add(item); continue; }
                }
                else issues.Error(IssueCodes.WrongType, $"Each entry of \"{key}\" must be an object, but got {Json.Describe(arr[i])}.", $"{p}[{i}]");
                (kept ??= new()).Skip(key, i, arr[i]);
            }
        }

        private BlockVariable? ReadVariable(JsonObject o, string p)
        {
            int first = issues.Items.Count;
            Json.CheckUnknownKeys(o, VarKeys, p, issues, "variable");
            var name = Json.ReadString(o, "name", p, issues, required: true);
            if (string.IsNullOrWhiteSpace(name)) return null;
            var v = new BlockVariable { Name = name.Trim() };
            var scope = Json.ReadString(o, "scope", p, issues, required: false, fallback: "object");
            if (Enum.TryParse<VariableScope>(scope, true, out var sc)) v.Scope = sc;
            else issues.Error(IssueCodes.InvalidValue, $"Unknown variable scope \"{scope}\".", Json.Join(p, "scope"), "Use \"object\", \"scene\" or \"global\".");
            if (o.TryGetPropertyValue("default", out var d) && d is not null)
                v.Default = (d switch
                {
                    JsonArray items => ReadList(items, Json.Join(p, "default")),
                    JsonObject entries => ReadDictionary(entries, Json.Join(p, "default")),
                    _ => ReadLiteral(d, Json.Join(p, "default")),
                }) ?? BlockValue.Zero;
            v.Show = Json.ReadBool(o, "show", p, issues, false);
            v.Kept = KeptJson.Collect(o, p, VarKeys, [], issues, first, () => VarJson(v));
            return v;
        }

        private BlockValue ReadList(JsonArray items, string p)
        {
            if (items.Count > BlockList.MaxItems)
                issues.Error(VisualScriptIssueCodes.TooLarge, $"A list can hold at most {BlockList.MaxItems} items.", p, "Shorten the list.");
            var values = new List<BlockValue>();
            for (int i = 0; i < items.Count && i < BlockList.MaxItems; i++)
                if (ReadLiteral(items[i], $"{p}[{i}]") is { } v) values.Add(v);
            return BlockValue.List(new BlockList(values));
        }

        private BlockValue ReadDictionary(JsonObject entries, string p)
        {
            if (entries.Count > BlockDictionary.MaxItems)
                issues.Error(VisualScriptIssueCodes.TooLarge, $"A dictionary can hold at most {BlockDictionary.MaxItems} keys.", p, "Remove some keys.");
            var dict = new BlockDictionary();
            foreach (var (key, value) in entries.Take(BlockDictionary.MaxItems))
                if (ReadLiteral(value, Json.JoinKey(p, key)) is { } v) dict.Set(key, v);
            return BlockValue.Dictionary(dict);
        }

        private BlockFunction? ReadFunction(JsonObject o, string p)
        {
            int first = issues.Items.Count;
            Json.CheckUnknownKeys(o, FuncKeys, p, issues, "function");
            var name = Json.ReadString(o, "name", p, issues, required: true);
            if (string.IsNullOrWhiteSpace(name)) return null;
            var f = new BlockFunction
            {
                Name = name.Trim(),
                Instant = Json.ReadBool(o, "instant", p, issues, false),
                Collapsed = Json.ReadBool(o, "collapsed", p, issues, false),
                Position = ReadPosition(o, p),
                Path = p,
            };
            f.Returns = ReadType(o, "returns", p, BlockType.None);
            KeptJson? kept = null;
            ReadList(o, "params", p, ref kept, (po, pp) =>
            {
                int before = issues.Items.Count;
                Json.CheckUnknownKeys(po, ParamKeys, pp, issues, "parameter");
                var pn = Json.ReadString(po, "name", pp, issues, required: true);
                if (string.IsNullOrWhiteSpace(pn)) return null;
                var param = new BlockParameter(pn.Trim(), ReadType(po, "type", pp, BlockType.Any));
                return param with { Kept = KeptJson.Collect(po, pp, ParamKeys, [], issues, before, () => ParamJson(param)) };
            }, f.Parameters);
            ReadList(o, "locals", p, ref kept, ReadVariable, f.Locals);
            ReadStatements(o, "body", p, f.Body, 0);
            // The body keeps what it can't read as damaged blocks, so it is never kept a second time here.
            f.Kept = KeptJson.Collect(o, p, FuncKeys, ["params", "locals"], issues, first, () => FunctionJson(f), kept, except: ["body"]);
            return f;
        }

        private BlockType ReadType(JsonObject o, string key, string p, BlockType fallback)
        {
            var t = Json.ReadString(o, key, p, issues, required: false);
            if (t is null) return fallback;
            if (Enum.TryParse<BlockType>(t, true, out var bt) && bt is not (BlockType.Object or BlockType.List or BlockType.Dictionary or BlockType.Vector)) return bt;
            issues.Error(IssueCodes.InvalidValue, $"Unknown type \"{t}\".", Json.Join(p, key), "Use \"number\", \"text\", \"boolean\", \"any\" (or \"none\" for \"returns\").");
            return fallback;
        }

        private BlockStack? ReadStack(JsonObject o, string p)
        {
            int first = issues.Items.Count;
            Json.CheckUnknownKeys(o, ScriptKeys, p, issues, "script");
            var s = new BlockStack
            {
                Id = Json.ReadId(o, "id", p, issues, required: false) ?? Ids.New(),
                Position = ReadPosition(o, p),
                Collapsed = Json.ReadBool(o, "collapsed", p, issues, false),
                Path = p,
            };
            var at = Json.Join(p, "event");
            if (o["event"] is JsonObject ev) s.Event = ReadNode(ev, at, 0) ?? BlockNode.Damaged(ev, at);
            else if (o["event"] is { } odd)
            {
                issues.Error(IssueCodes.WrongType, $"\"event\" must be a block object, but got {Json.Describe(odd)}.", at, "Write \"event\": { \"block\": \"events.whenGameStarts\" }.");
                s.Event = BlockNode.Damaged(odd, at);
            }
            else s.Event = null; // loose stack: reported (as a warning) by the compiler
            ReadStatements(o, "body", p, s.Body, 0);
            s.Kept = KeptJson.Collect(o, p, ScriptKeys, [], issues, first, () => StackJson(s), except: ["id", "event", "body"]);
            return s;
        }

        private void ReadStatements(JsonObject parent, string key, string path, List<BlockNode> into, int depth)
        {
            if (!parent.TryGetPropertyValue(key, out var node) || node is null) return;
            var p = Json.Join(path, key);
            if (node is not JsonArray arr)
            {
                issues.Error(IssueCodes.WrongType, $"\"{key}\" must be an array of blocks, but got {Json.Describe(node)}.", p, $"Write \"{key}\": [ {{ \"block\": \"...\" }} ].");
                into.Add(BlockNode.Damaged(node, p, wholeList: true));
                return;
            }
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject o)
                {
                    issues.Error(IssueCodes.WrongType, $"Each statement must be a block object, but got {Json.Describe(arr[i])}.", $"{p}[{i}]",
                        "Write { \"block\": \"<block id>\", \"inputs\": { ... } }.");
                    into.Add(BlockNode.Damaged(arr[i], $"{p}[{i}]"));
                    continue;
                }
                if (ReadNode(o, $"{p}[{i}]", depth) is { } n) into.Add(n);
                else if (_blocks > MaxBlocks)
                {
                    // Too much to read: the rest of the list is kept in one piece instead of as thousands of blocks.
                    into.Add(BlockNode.Damaged(arr.Skip(i).Select(e => e?.DeepClone()).ToList(), $"{p}[{i}]"));
                    return;
                }
                else into.Add(BlockNode.Damaged(o, $"{p}[{i}]"));
            }
        }

        private BlockNode? ReadNode(JsonObject o, string p, int depth)
        {
            if (depth > MaxDepth)
            {
                issues.Error(VisualScriptIssueCodes.TooLarge, $"Blocks are nested more than {MaxDepth} levels deep.", p, "Move part of the logic into a custom block (function).");
                return null;
            }
            if (++_blocks > MaxBlocks)
            {
                if (_blocks == MaxBlocks + 1)
                    issues.Error(VisualScriptIssueCodes.TooLarge, $"More than {MaxBlocks} blocks in one file; the rest are ignored.", p, "Split the scripts into several files.");
                return null;
            }
            int first = issues.Items.Count;
            Json.CheckUnknownKeys(o, NodeKeys, p, issues, "block");
            var id = Json.ReadString(o, "block", p, issues, required: true);
            if (string.IsNullOrWhiteSpace(id)) return null;
            var n = new BlockNode(id) { Path = p };
            n.Function = Json.ReadString(o, "function", p, issues, required: false);
            n.Parameter = Json.ReadString(o, "parameter", p, issues, required: false);
            n.Comment = Json.ReadString(o, "comment", p, issues, required: false);
            if (o.TryGetPropertyValue("inputs", out var ins) && ins is not null)
            {
                if (ins is JsonObject io)
                {
                    foreach (var (k, v) in io)
                    {
                        var at = Json.JoinKey(Json.Join(p, "inputs"), k);
                        n.Inputs[k] = ReadArg(v, at, depth + 1) ?? new BlockArg(BlockNode.Damaged(v, at));
                    }
                }
                else issues.Error(IssueCodes.WrongType, $"\"inputs\" must be an object, but got {Json.Describe(ins)}.", Json.Join(p, "inputs"), "Write \"inputs\": { \"name\": value }.");
            }
            if (o.TryGetPropertyValue("branches", out var br) && br is not null)
            {
                if (br is JsonObject bo)
                {
                    foreach (var (k, _) in bo)
                    {
                        var list = new List<BlockNode>();
                        ReadStatements(bo, k, Json.Join(p, "branches"), list, depth + 1);
                        n.Branches[k] = list;
                    }
                }
                else issues.Error(IssueCodes.WrongType, $"\"branches\" must be an object, but got {Json.Describe(br)}.", Json.Join(p, "branches"), "Write \"branches\": { \"then\": [ ... ] }.");
            }
            n.Kept = KeptJson.Collect(o, p, NodeKeys, ["inputs", "branches"], issues, first, () => (JsonObject)NodeJson(n)!);
            return n;
        }

        private BlockArg? ReadArg(JsonNode? v, string p, int depth)
        {
            if (v is JsonObject o)
            {
                if (o.Count == 1 && o["var"] is JsonValue vv && vv.TryGetValue<string>(out var varName))
                {
                    var get = new BlockNode("variables.get") { Path = p };
                    get.Inputs["variable"] = new BlockArg(BlockValue.Text(varName));
                    return new BlockArg(get);
                }
                if (o.Count == 1 && o["param"] is JsonValue pv && pv.TryGetValue<string>(out var paramName))
                    return new BlockArg(new BlockNode("functions.parameter") { Parameter = paramName, Path = p });
                return ReadNode(o, p, depth) is { } n ? new BlockArg(n) : null;
            }
            var lit = ReadLiteral(v, p);
            return lit is null ? null : new BlockArg(lit.Value);
        }

        private BlockValue? ReadLiteral(JsonNode? v, string p)
        {
            switch (v)
            {
                case null: return BlockValue.EmptyText;
                case JsonValue jv when jv.TryGetValue<bool>(out var b): return BlockValue.Boolean(b);
                case JsonValue jv when jv.TryGetValue<string>(out var s):
                    if (s.Length > 10_000)
                    {
                        issues.Error(VisualScriptIssueCodes.TooLarge, "Text value longer than 10000 characters.", p, "Shorten the text.");
                        return null;
                    }
                    return BlockValue.Text(s);
                case JsonValue when Json.TryNumber(v, out var d): return BlockValue.Number(d);
                default:
                    issues.Error(IssueCodes.WrongType, $"An input value must be a number, text, true/false, {{\"var\": name}}, {{\"param\": name}} or a block, but got {Json.Describe(v)}.", p,
                        "Use a literal such as 10 or \"hello\", or a nested { \"block\": \"...\" }.");
                    return null;
            }
        }

        private Vector2 ReadPosition(JsonObject o, string p)
        {
            if (!o.TryGetPropertyValue("position", out var node) || node is null) return Vector2.Zero;
            if (node is JsonArray { Count: 2 } a && Json.TryNumber(a[0], out var x) && Json.TryNumber(a[1], out var y) && Math.Abs(x) < 1e7 && Math.Abs(y) < 1e7)
                return new Vector2((float)x, (float)y);
            issues.Error(IssueCodes.WrongType, "\"position\" must be [x, y] (canvas pixels).", Json.Join(p, "position"), "Write \"position\": [40, 60].");
            return Vector2.Zero;
        }
    }

    /// <summary>
    /// Recomputes the JSON path of every script, function and block (as the file would be written), so validation issues
    /// can be mapped back onto blocks after the document was edited in memory.
    /// </summary>
    public void AssignPaths()
    {
        for (int i = 0; i < Functions.Count; i++)
        {
            var f = Functions[i];
            f.Path = $"functions[{i}]";
            AssignList(f.Body, $"{f.Path}.body");
        }
        for (int i = 0; i < Scripts.Count; i++)
        {
            var s = Scripts[i];
            s.Path = $"scripts[{i}]";
            if (s.Event is not null) AssignNode(s.Event, $"{s.Path}.event");
            AssignList(s.Body, $"{s.Path}.body");
        }

        static void AssignList(List<BlockNode> list, string path)
        {
            int at = 0;
            foreach (var n in list)
            {
                AssignNode(n, n.IsWholeList && list.Count == 1 ? path : $"{path}[{at}]");
                at += n.Raw?.Count ?? 1;
            }
        }

        static void AssignNode(BlockNode n, string path)
        {
            n.Path = path;
            foreach (var (k, a) in n.Inputs)
                if (a.Node is { } child) AssignNode(child, Json.JoinKey(Json.Join(path, "inputs"), k));
            foreach (var (k, list) in n.Branches) AssignList(list, Json.Join(Json.Join(path, "branches"), k));
        }
    }

    /// <summary>Every block in the document (event hats, statements and nested value blocks), depth-first.</summary>
    public IEnumerable<BlockNode> AllNodes()
    {
        foreach (var f in Functions) foreach (var n in Walk(f.Body)) yield return n;
        foreach (var s in Scripts)
        {
            if (s.Event is not null) foreach (var n in Walk([s.Event])) yield return n;
            foreach (var n in Walk(s.Body)) yield return n;
        }

        static IEnumerable<BlockNode> Walk(List<BlockNode> list)
        {
            foreach (var n in list)
            {
                yield return n;
                foreach (var a in n.Inputs.Values)
                    if (a.Node is { } child) foreach (var c in Walk([child])) yield return c;
                foreach (var b in n.Branches.Values) foreach (var c in Walk(b)) yield return c;
            }
        }
    }

    // =================================================================================================== damage

    /// <summary>True when the file has parts that could not be read. They do nothing, and are written back as they were.</summary>
    public bool HasDamage =>
        Kept?.HasDamage == true
        || Variables.Any(v => v.Kept?.HasDamage == true)
        || Functions.Any(f => f.Kept?.HasDamage == true || f.Parameters.Any(p => p.Kept?.HasDamage == true) || f.Locals.Any(v => v.Kept?.HasDamage == true))
        || Scripts.Any(s => s.Kept?.HasDamage == true)
        || Comments.Any(c => c.Kept?.HasDamage == true)
        || AllNodes().Any(n => n.IsDamaged || n.Kept?.HasDamage == true);

    /// <summary>Takes every part away that could not be read, so that the document can be used again without them.</summary>
    public void RemoveDamage()
    {
        Kept = Kept?.WithoutDamage();
        foreach (var v in Variables.Concat(Functions.SelectMany(f => f.Locals))) v.Kept = v.Kept?.WithoutDamage();
        foreach (var c in Comments) c.Kept = c.Kept?.WithoutDamage();
        foreach (var f in Functions)
        {
            f.Kept = f.Kept?.WithoutDamage();
            for (int i = 0; i < f.Parameters.Count; i++) f.Parameters[i] = f.Parameters[i] with { Kept = f.Parameters[i].Kept?.WithoutDamage() };
            Clean(f.Body);
        }
        foreach (var s in Scripts)
        {
            s.Kept = s.Kept?.WithoutDamage();
            if (s.Event?.IsDamaged == true) s.Event = null; // the blocks below it stay, as a loose stack
            if (s.Event is not null) Clean([s.Event]);
            Clean(s.Body);
        }

        static void Clean(List<BlockNode> list)
        {
            list.RemoveAll(n => n.IsDamaged);
            foreach (var n in list)
            {
                n.Kept = n.Kept?.WithoutDamage();
                foreach (var (key, arg) in n.Inputs.ToList())
                    if (arg.Node?.IsDamaged == true) n.Inputs.Remove(key);
                    else if (arg.Node is { } child) Clean([child]);
                foreach (var b in n.Branches.Values) Clean(b);
            }
        }
    }

    // =================================================================================================== writing

    private static JsonObject With(KeptJson? kept, JsonObject json)
    {
        kept?.WriteTo(json);
        return json;
    }

    /// <summary>Deterministic JSON (stable key order, LF, trailing newline) for clean diffs.</summary>
    public string Serialize() => Json.Format(ToJson());

    public JsonObject ToJson()
    {
        var root = new JsonObject
        {
            ["formatVersion"] = EngineInfo.FormatVersion,
            ["id"] = Id,
            ["name"] = Name,
        };
        if (Description.Length > 0) root["description"] = Description;
        root["variables"] = new JsonArray(Variables.Select(v => (JsonNode)VarJson(v)).ToArray());
        root["functions"] = new JsonArray(Functions.Select(f => (JsonNode)FunctionJson(f)).ToArray());
        root["scripts"] = new JsonArray(Scripts.Select(s => (JsonNode)StackJson(s)).ToArray());
        if (Comments.Count > 0) root["comments"] = new JsonArray(Comments.Select(c => (JsonNode)CommentJson(c)).ToArray());
        return With(Kept, root);
    }

    private static JsonObject FunctionJson(BlockFunction f)
    {
        var o = new JsonObject
        {
            ["name"] = f.Name,
            ["params"] = new JsonArray(f.Parameters.Select(p => (JsonNode)ParamJson(p)).ToArray()),
            ["returns"] = TypeName(f.Returns),
        };
        if (f.Locals.Count > 0) o["locals"] = new JsonArray(f.Locals.Select(v => (JsonNode)VarJson(v)).ToArray());
        if (f.Instant) o["instant"] = true;
        o["position"] = Json.Vec(f.Position);
        if (f.Collapsed) o["collapsed"] = true;
        o["body"] = Stmts(f.Body);
        return With(f.Kept, o);
    }

    private static JsonObject ParamJson(BlockParameter p) => With(p.Kept, new JsonObject { ["name"] = p.Name, ["type"] = TypeName(p.Type) });

    private static JsonObject StackJson(BlockStack s)
    {
        var o = new JsonObject { ["id"] = s.Id, ["position"] = Json.Vec(s.Position) };
        if (s.Collapsed) o["collapsed"] = true;
        if (s.Event is not null) o["event"] = NodeJson(s.Event);
        o["body"] = Stmts(s.Body);
        return With(s.Kept, o);
    }

    private static JsonObject CommentJson(BlockComment c)
    {
        var o = new JsonObject { ["id"] = c.Id, ["text"] = c.Text, ["position"] = Json.Vec(c.Position) };
        if (c.AttachedTo is not null) o["attachedTo"] = c.AttachedTo;
        return With(c.Kept, o);
    }

    private static JsonObject VarJson(BlockVariable v)
    {
        var o = new JsonObject { ["name"] = v.Name };
        if (v.Scope != VariableScope.Object) o["scope"] = v.Scope.ToString().ToLowerInvariant();
        o["default"] = v.Default.AsList() is { } list ? new JsonArray(list.Items.Select(LiteralJson).ToArray())
            : v.Default.AsDictionary() is { } dict ? new JsonObject(dict.Items.Select(e => new KeyValuePair<string, JsonNode?>(e.Key, LiteralJson(e.Value))))
            : LiteralJson(v.Default);
        if (v.Show) o["show"] = true;
        return With(v.Kept, o);
    }

    private static string TypeName(BlockType t) => t.ToString().ToLowerInvariant();

    private static JsonNode? Stmts(List<BlockNode> nodes) =>
        nodes is [{ IsWholeList: true, Raw: [var all] }] ? all?.DeepClone()
        : new JsonArray(nodes.SelectMany(n => n.Raw is { } raw ? raw.Select(r => r?.DeepClone()) : [NodeJson(n)]).ToArray());

    private static JsonNode? ArgJson(BlockArg a)
    {
        if (a.Node is { } n)
        {
            if (n.Block == "variables.get" && n.Inputs.TryGetValue("variable", out var v) && v.Literal is { } name && Plain(1))
                return new JsonObject { ["var"] = name.AsText() };
            if (n.Block == "functions.parameter" && n.Parameter is not null && Plain(0)) return new JsonObject { ["param"] = n.Parameter };
            return NodeJson(n);

            // The short form has no place for anything else.
            bool Plain(int inputs) => n.Inputs.Count == inputs && n.Branches.Count == 0 && n.Kept is null && string.IsNullOrEmpty(n.Comment);
        }
        return LiteralJson(a.Literal ?? BlockValue.EmptyText);
    }

    private static JsonNode? LiteralJson(BlockValue v) => v.Type switch
    {
        BlockType.Number => v.AsNumber(),
        BlockType.Boolean => v.AsBool(),
        _ => v.AsText(),
    };

    private static JsonNode? NodeJson(BlockNode n)
    {
        if (n.Raw is { } raw) return raw[0]?.DeepClone();
        var o = new JsonObject { ["block"] = n.Block };
        if (n.Function is not null) o["function"] = n.Function;
        if (n.Parameter is not null) o["parameter"] = n.Parameter;
        if (n.Inputs.Count > 0)
        {
            var ins = new JsonObject();
            foreach (var (k, a) in n.Inputs) ins[k] = ArgJson(a);
            o["inputs"] = ins;
        }
        if (n.Branches.Count > 0)
        {
            var br = new JsonObject();
            foreach (var (k, list) in n.Branches) br[k] = Stmts(list);
            o["branches"] = br;
        }
        if (!string.IsNullOrEmpty(n.Comment)) o["comment"] = n.Comment;
        return With(n.Kept, o);
    }
}
