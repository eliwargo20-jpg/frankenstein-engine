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

    public BlockNode Clone()
    {
        var c = new BlockNode(Block) { Function = Function, Parameter = Parameter, Comment = Comment, Path = Path };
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
    /// <summary>One value shared by the whole game (kept across scene changes once scenes can change).</summary>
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
}

public sealed record BlockParameter(string Name, BlockType Type);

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
}

public sealed class BlockComment
{
    public string Id { get; set; } = Ids.New();
    public string Text { get; set; } = "";
    public Vector2 Position { get; set; }
    /// <summary>Id of the script stack the comment belongs to, or null for a free comment.</summary>
    public string? AttachedTo { get; set; }
}

/// <summary>
/// A visual (block) script document: <c>VisualScripts/&lt;Name&gt;.blocks.json</c>. A tree, not a graph: scripts are stacks of
/// statements whose inputs nest reporter blocks. Loading never throws; problems go to an <see cref="IssueList"/> with
/// JSON paths. Semantic checks (block ids, types, variables) are done by <see cref="BlockCompiler"/>.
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
            Json.CheckUnknownKeys(root, DocKeys, "", issues, "block script");
            var id = Json.ReadId(root, "id", "", issues, required: true);
            if (id is null) return null;
            var doc = new BlockScriptDocument
            {
                Id = id,
                Name = Json.ReadString(root, "name", "", issues, required: false, fallback: id) ?? id,
                Description = Json.ReadString(root, "description", "", issues, required: false, fallback: "") ?? "",
            };
            foreach (var (o, p) in Objects(root, "variables", ""))
                if (ReadVariable(o, p) is { } v) doc.Variables.Add(v);
            foreach (var (o, p) in Objects(root, "functions", ""))
                if (ReadFunction(o, p) is { } f) doc.Functions.Add(f);
            int scriptCount = 0;
            foreach (var (o, p) in Objects(root, "scripts", ""))
            {
                if (++scriptCount > MaxScripts)
                {
                    issues.Error(VisualScriptIssueCodes.TooLarge, $"More than {MaxScripts} scripts in one file; the rest are ignored.", p, "Split the scripts into several files.");
                    break;
                }
                if (ReadStack(o, p) is { } s) doc.Scripts.Add(s);
            }
            foreach (var (o, p) in Objects(root, "comments", ""))
            {
                Json.CheckUnknownKeys(o, CommentKeys, p, issues, "comment");
                doc.Comments.Add(new BlockComment
                {
                    Id = Json.ReadId(o, "id", p, issues, required: false) ?? Ids.New(),
                    Text = Json.ReadString(o, "text", p, issues, required: false, fallback: "") ?? "",
                    Position = ReadPosition(o, p),
                    AttachedTo = o["attachedTo"] is null ? null : Json.ReadId(o, "attachedTo", p, issues, required: false),
                });
            }
            return doc;
        }

        private IEnumerable<(JsonObject, string)> Objects(JsonObject parent, string key, string path)
        {
            if (!parent.TryGetPropertyValue(key, out var node) || node is null) yield break;
            var p = Json.Join(path, key);
            if (node is not JsonArray arr)
            {
                issues.Error(IssueCodes.WrongType, $"\"{key}\" must be an array, but got {Json.Describe(node)}.", p, $"Write \"{key}\": [ ... ].");
                yield break;
            }
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JsonObject o) yield return (o, $"{p}[{i}]");
                else issues.Error(IssueCodes.WrongType, $"Each entry of \"{key}\" must be an object, but got {Json.Describe(arr[i])}.", $"{p}[{i}]");
            }
        }

        private BlockVariable? ReadVariable(JsonObject o, string p)
        {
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
            foreach (var (po, pp) in Objects(o, "params", p))
            {
                Json.CheckUnknownKeys(po, ParamKeys, pp, issues, "parameter");
                var pn = Json.ReadString(po, "name", pp, issues, required: true);
                if (string.IsNullOrWhiteSpace(pn)) continue;
                f.Parameters.Add(new BlockParameter(pn.Trim(), ReadType(po, "type", pp, BlockType.Any)));
            }
            foreach (var (lo, lp) in Objects(o, "locals", p))
                if (ReadVariable(lo, lp) is { } v) f.Locals.Add(v);
            ReadStatements(o, "body", p, f.Body, 0);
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
            Json.CheckUnknownKeys(o, ScriptKeys, p, issues, "script");
            var s = new BlockStack
            {
                Id = Json.ReadId(o, "id", p, issues, required: false) ?? Ids.New(),
                Position = ReadPosition(o, p),
                Collapsed = Json.ReadBool(o, "collapsed", p, issues, false),
                Path = p,
            };
            if (o["event"] is JsonObject ev) s.Event = ReadNode(ev, Json.Join(p, "event"), 0) ?? s.Event;
            else s.Event = null; // loose stack: reported (as a warning) by the compiler
            ReadStatements(o, "body", p, s.Body, 0);
            return s;
        }

        private void ReadStatements(JsonObject parent, string key, string path, List<BlockNode> into, int depth)
        {
            if (!parent.TryGetPropertyValue(key, out var node) || node is null) return;
            var p = Json.Join(path, key);
            if (node is not JsonArray arr)
            {
                issues.Error(IssueCodes.WrongType, $"\"{key}\" must be an array of blocks, but got {Json.Describe(node)}.", p, $"Write \"{key}\": [ {{ \"block\": \"...\" }} ].");
                return;
            }
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject o)
                {
                    issues.Error(IssueCodes.WrongType, $"Each statement must be a block object, but got {Json.Describe(arr[i])}.", $"{p}[{i}]",
                        "Write { \"block\": \"<block id>\", \"inputs\": { ... } }.");
                    continue;
                }
                if (ReadNode(o, $"{p}[{i}]", depth) is { } n) into.Add(n);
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
                        var arg = ReadArg(v, Json.JoinKey(Json.Join(p, "inputs"), k), depth + 1);
                        if (arg is not null) n.Inputs[k] = arg;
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
                        return BlockValue.Text(s[..10_000]);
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
            for (int i = 0; i < list.Count; i++) AssignNode(list[i], $"{path}[{i}]");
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

    // =================================================================================================== writing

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
        root["functions"] = new JsonArray(Functions.Select(f =>
        {
            var o = new JsonObject
            {
                ["name"] = f.Name,
                ["params"] = new JsonArray(f.Parameters.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["type"] = TypeName(p.Type) }).ToArray()),
                ["returns"] = TypeName(f.Returns),
            };
            if (f.Locals.Count > 0) o["locals"] = new JsonArray(f.Locals.Select(v => (JsonNode)VarJson(v)).ToArray());
            if (f.Instant) o["instant"] = true;
            o["position"] = Json.Vec(f.Position);
            if (f.Collapsed) o["collapsed"] = true;
            o["body"] = Stmts(f.Body);
            return (JsonNode)o;
        }).ToArray());
        root["scripts"] = new JsonArray(Scripts.Select(s =>
        {
            var o = new JsonObject { ["id"] = s.Id, ["position"] = Json.Vec(s.Position) };
            if (s.Collapsed) o["collapsed"] = true;
            if (s.Event is not null) o["event"] = NodeJson(s.Event);
            o["body"] = Stmts(s.Body);
            return (JsonNode)o;
        }).ToArray());
        if (Comments.Count > 0)
            root["comments"] = new JsonArray(Comments.Select(c =>
            {
                var o = new JsonObject { ["id"] = c.Id, ["text"] = c.Text, ["position"] = Json.Vec(c.Position) };
                if (c.AttachedTo is not null) o["attachedTo"] = c.AttachedTo;
                return (JsonNode)o;
            }).ToArray());
        return root;
    }

    private static JsonObject VarJson(BlockVariable v)
    {
        var o = new JsonObject { ["name"] = v.Name };
        if (v.Scope != VariableScope.Object) o["scope"] = v.Scope.ToString().ToLowerInvariant();
        o["default"] = v.Default.AsList() is { } list ? new JsonArray(list.Items.Select(LiteralJson).ToArray())
            : v.Default.AsDictionary() is { } dict ? new JsonObject(dict.Items.Select(e => new KeyValuePair<string, JsonNode?>(e.Key, LiteralJson(e.Value))))
            : LiteralJson(v.Default);
        if (v.Show) o["show"] = true;
        return o;
    }

    private static string TypeName(BlockType t) => t.ToString().ToLowerInvariant();

    private static JsonArray Stmts(List<BlockNode> nodes) => new(nodes.Select(n => (JsonNode)NodeJson(n)).ToArray());

    private static JsonNode? ArgJson(BlockArg a)
    {
        if (a.Node is { } n)
        {
            if (n.Block == "variables.get" && n.Inputs.TryGetValue("variable", out var v) && v.Literal is { } name && n.Branches.Count == 0)
                return new JsonObject { ["var"] = name.AsText() };
            if (n.Block == "functions.parameter" && n.Parameter is not null) return new JsonObject { ["param"] = n.Parameter };
            return NodeJson(n);
        }
        return LiteralJson(a.Literal ?? BlockValue.EmptyText);
    }

    private static JsonNode? LiteralJson(BlockValue v) => v.Type switch
    {
        BlockType.Number => v.AsNumber(),
        BlockType.Boolean => v.AsBool(),
        _ => v.AsText(),
    };

    private static JsonObject NodeJson(BlockNode n)
    {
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
        return o;
    }
}
