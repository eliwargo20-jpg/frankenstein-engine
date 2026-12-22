using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>
/// Start values for the variables of a block script on one object, by name. Immutable. Variables that are not in it start with
/// the value of the script, so one script can serve many objects: three enemies with different health need one script.
/// </summary>
public sealed class ScriptValues : IEquatable<ScriptValues>
{
    public const int MaxCount = 256;
    public static readonly ScriptValues None = new(new SortedDictionary<string, BlockValue>(StringComparer.OrdinalIgnoreCase));

    private readonly SortedDictionary<string, BlockValue> _values;
    private string? _key;

    private ScriptValues(SortedDictionary<string, BlockValue> values) => _values = values;

    public int Count => _values.Count;

    /// <summary>The names and values. Lists and dictionaries in it must not be changed: copy them first.</summary>
    public IReadOnlyDictionary<string, BlockValue> Items => _values;

    public BlockValue? Get(string name) => _values.TryGetValue(name, out var v) ? v : null;

    public ScriptValues With(string name, BlockValue value) =>
        new(new SortedDictionary<string, BlockValue>(_values, StringComparer.OrdinalIgnoreCase) { [name] = value.Fresh() });

    public ScriptValues Without(string name)
    {
        if (!_values.ContainsKey(name)) return this;
        var left = new SortedDictionary<string, BlockValue>(_values, StringComparer.OrdinalIgnoreCase);
        left.Remove(name);
        return left.Count == 0 ? None : new(left);
    }

    public JsonObject ToJson() => new(_values.Select(v => KeyValuePair.Create(v.Key, ValueJson.Write(v.Value))));

    /// <summary>Reads <c>{ "health": 30, "name": "Bat", "drops": ["coin", "heart"] }</c>. Null when it is something else.</summary>
    public static ScriptValues? FromJson(JsonNode? node)
    {
        if (node is null) return None;
        if (node is not JsonObject o || o.Count > MaxCount) return null;
        var values = new SortedDictionary<string, BlockValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, n) in o)
        {
            if (ValueJson.Read(n) is not { } v) return null;
            values[name] = v;
        }
        return values.Count == 0 ? None : new(values);
    }

    private string Key => _key ??= ToJson().ToJsonString();
    public bool Equals(ScriptValues? other) => other is not null && Key == other.Key;
    public override bool Equals(object? obj) => Equals(obj as ScriptValues);
    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);

    /// <summary>Warns about values for variables the script doesn't have, or that are a list where the script has a number.</summary>
    public static void Validate(Scene scene, IssueList issues, AssetDatabase assets)
    {
        var scripts = new Dictionary<string, BlockScriptDocument?>(StringComparer.Ordinal);
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int k = 0; k < o.Components.Count; k++)
            {
                if (o.Components[k] is not VisualScript { StartValues.Count: > 0, Script.Id: { } id } script) continue;
                if (!scripts.TryGetValue(id, out var doc)) scripts[id] = doc = Load(assets, id);
                if (doc is null) continue; // the missing script is reported elsewhere
                foreach (var (name, value) in script.StartValues.Items)
                {
                    var path = Json.JoinKey($"objects[{(o.SourceIndex >= 0 ? o.SourceIndex : i)}].components[{(script.SourceIndex >= 0 ? script.SourceIndex : k)}].startValues", name);
                    var variable = doc.Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (variable is null)
                        issues.Warning(VisualScriptIssueCodes.StartValue, $"'{o.Name}' has a start value for \"{name}\", but the block script '{doc.Name}' has no such variable.", path, "Remove the value, or make the variable in the script.");
                    else if (variable.Scope != VariableScope.Object)
                        issues.Warning(VisualScriptIssueCodes.StartValue, $"'{o.Name}' has a start value for \"{name}\", but all objects share that variable, so it is not used.", path, "Make it a variable \"for this object only\", or remove the value.");
                    else if (!Fits(variable, value))
                        issues.Warning(VisualScriptIssueCodes.StartValue, $"The start value of \"{name}\" on '{o.Name}' is not used: {(variable.IsList ? "it must be a list" : variable.IsDictionary ? "it must be a dictionary" : "it must be one value")}.", path, "Change it in the Inspector.");
                }
            }
        }
    }

    private static BlockScriptDocument? Load(AssetDatabase assets, string id)
    {
        if (assets.Get(id) is not { Type: AssetType.VisualScript } entry) return null;
        try { return BlockScriptDocument.Deserialize(Core.SafeFile.ReadAllTextLimited(entry.FullPath), new IssueList()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>True when a value can be in a variable: a list in a list, one value in a normal variable.</summary>
    public static bool Fits(BlockVariable variable, BlockValue value) => variable.Container == (value.IsContainer ? value.Type : BlockType.None);
}

/// <summary>Block values as JSON: numbers, true/false and text as they are, lists as arrays, dictionaries as objects.</summary>
internal static class ValueJson
{
    private const int MaxText = 100_000;

    public static JsonNode? Write(BlockValue v) => v.AsList() is { } list ? new JsonArray(list.Items.Select(Single).ToArray())
        : v.AsDictionary() is { } dict ? new JsonObject(dict.Items.Select(e => KeyValuePair.Create(e.Key, Single(e.Value))))
        : Single(v);

    private static JsonNode? Single(BlockValue v) => v.Type switch
    {
        BlockType.Number => JsonValue.Create(v.AsNumber()),
        BlockType.Boolean => JsonValue.Create(v.AsBool()),
        _ => JsonValue.Create(v.AsText()), // a vector as "(1, 2)", which works as a vector again
    };

    /// <summary>Null when it is something a variable can't hold.</summary>
    public static BlockValue? Read(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray items:
                var list = new BlockList();
                foreach (var item in items) if (ReadSingle(item) is { } v) list.Add(v); else return null;
                return BlockValue.List(list);
            case JsonObject entries:
                var dict = new BlockDictionary();
                foreach (var (key, item) in entries) if (ReadSingle(item) is { } v) dict.Set(key, v); else return null;
                return BlockValue.Dictionary(dict);
            default: return ReadSingle(node);
        }
    }

    private static BlockValue? ReadSingle(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<bool>(out var b)) return BlockValue.Boolean(b);
        if (v.TryGetValue<string>(out var s)) return s.Length > MaxText ? null : BlockValue.Text(s);
        return Json.TryNumber(node, out var d) ? BlockValue.Number(d) : null;
    }
}
