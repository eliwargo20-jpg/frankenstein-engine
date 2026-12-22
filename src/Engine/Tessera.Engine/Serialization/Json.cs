using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Validation;

namespace Tessera.Serialization;

/// <summary>Shared JSON settings and helpers. All project files are UTF-8, 2-space indented, stable key order.</summary>
public static partial class Json
{
    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        MaxDepth = EngineInfo.MaxJsonDepth,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    public static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = EngineInfo.MaxJsonDepth,
    };

    /// <summary>Formats a node as project-file JSON with a trailing newline (git friendly).</summary>
    public static string Format(JsonNode node) =>
        CompactNumberArrays().Replace(node.ToJsonString(WriteOptions).Replace("\r\n", "\n"),
            m => "[" + string.Join(", ", m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries)) + "]") + "\n";

    /// <summary>Matches arrays that contain only numbers, so vectors are written on one line: [0, 1, 0].
    /// The line break after "[" keeps texts such as "[1,2]" out: inside a JSON string it would be written as \n.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\[\r?\n\s*(-?[\d.eE+-]+(?:\s*,\s*-?[\d.eE+-]+)*)\s*\]")]
    private static partial System.Text.RegularExpressions.Regex CompactNumberArrays();

    /// <summary>
    /// Parses text into an object, reporting syntax errors with line/column. Objects that repeat a property name are
    /// rejected with <see cref="IssueCodes.DuplicateProperty"/> (one issue per duplicate, with its JSON path), because
    /// System.Text.Json would otherwise fail later with an unhandled exception when the object is first read.
    /// </summary>
    public static JsonObject? ParseObject(string text, IssueList issues)
    {
        text ??= "";
        try
        {
            if (ReportDuplicateKeys(text, issues)) return null;
            var node = JsonNode.Parse(text, documentOptions: ReadOptions);
            if (node is JsonObject obj) return obj;
            issues.Error(IssueCodes.WrongType, "The file must contain a JSON object ({ ... }) at the top level.",
                hint: "Wrap the content in { ... }; every Tessera document is a JSON object.");
            return null;
        }
        catch (JsonException ex)
        {
            var line = ex.LineNumber is { } l ? $" at line {l + 1}, column {(ex.BytePositionInLine ?? 0) + 1}" : "";
            issues.Error(IssueCodes.InvalidJson, $"Invalid JSON{line}: {FirstSentence(ex.Message)}",
                hint: "Fix the JSON syntax (missing comma, quote or bracket). Comments and trailing commas are allowed.");
            return null;
        }
        catch (ArgumentException ex)
        {
            // Defensive: JsonNode reports some structural problems (e.g. duplicate keys) as ArgumentException.
            issues.Error(IssueCodes.InvalidJson, $"Invalid JSON: {ex.Message}",
                hint: "Fix the JSON structure; property names must be unique inside each object.");
            return null;
        }
    }

    /// <summary>
    /// Scans <paramref name="text"/> with a forward-only reader and reports every repeated property name. Returns true
    /// when at least one duplicate was found. Syntax errors are left to the parser (it reports line/column).
    /// </summary>
    private static bool ReportDuplicateKeys(string text, IssueList issues)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
            MaxDepth = EngineInfo.MaxJsonDepth,
        });
        // One frame per open container: its path, the keys seen (objects) or the next index (arrays).
        var stack = new List<(string Path, HashSet<string>? Keys, int Index)>();
        string? pendingKey = null;
        bool found = false;

        string ChildPath()
        {
            if (stack.Count == 0) return "";
            var top = stack[^1];
            if (top.Keys is null)
            {
                var p = $"{top.Path}[{top.Index}]";
                stack[^1] = (top.Path, null, top.Index + 1);
                return p;
            }
            return JoinKey(top.Path, pendingKey ?? "");
        }

        try
        {
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        var path = ChildPath();
                        stack.Add((path, reader.TokenType == JsonTokenType.StartObject ? new HashSet<string>(StringComparer.Ordinal) : null, 0));
                        break;
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                        break;
                    case JsonTokenType.PropertyName:
                        pendingKey = reader.GetString() ?? "";
                        var frame = stack[^1];
                        if (!frame.Keys!.Add(pendingKey))
                        {
                            found = true;
                            issues.Error(IssueCodes.DuplicateProperty, $"Property \"{pendingKey}\" appears more than once in the same object (line {LineOf(bytes, reader.TokenStartIndex)}).",
                                JoinKey(frame.Path, pendingKey), $"Remove one of the two \"{pendingKey}\" entries (property names must be unique inside an object).");
                        }
                        break;
                    default:
                        ChildPath(); // advances array indices for scalar items
                        break;
                }
            }
        }
        catch (JsonException) { /* syntax errors are reported by the real parser */ }
        catch (InvalidOperationException) { }
        return found;
    }

    private static int LineOf(byte[] bytes, long index)
    {
        int line = 1;
        for (long i = 0; i < index && i < bytes.Length; i++) if (bytes[i] == (byte)'\n') line++;
        return line;
    }

    private static string FirstSentence(string msg)
    {
        var i = msg.IndexOf(" Path:", StringComparison.Ordinal);
        return i > 0 ? msg[..i] : msg;
    }

    public static JsonArray Vec(Vector2 v) => [R(v.X), R(v.Y)];
    public static JsonArray Vec(Vector3 v) => [R(v.X), R(v.Y), R(v.Z)];

    /// <summary>Rounds floats to 6 significant decimals so files diff cleanly (0.1f stays 0.1).</summary>
    public static double R(float f) => Math.Round((double)f, 6);

    /// <summary>Converts a component property value to JSON.</summary>
    public static JsonNode? WriteValue(PropertyDescriptor p, object? value) => p.Kind switch
    {
        PropertyKind.Float => value is double d ? Math.Round(d, 6) : R(Convert.ToSingle(value, CultureInfo.InvariantCulture)),
        PropertyKind.Int => (int)value!,
        PropertyKind.Bool => (bool)value!,
        PropertyKind.String => (string?)value ?? "",
        PropertyKind.Vector2 => Vec((Vector2)value!),
        PropertyKind.Vector3 => Vec((Vector3)value!),
        PropertyKind.Color => ((Color)value!).ToHex(),
        PropertyKind.Asset => ((AssetRef)value!).Id,
        PropertyKind.Entity => ((EntityRef)value!).Id,
        PropertyKind.Enum => value!.ToString(),
        PropertyKind.IntList => new JsonArray(((int[]?)value ?? []).Select(i => (JsonNode)i).ToArray()),
        PropertyKind.PointList => new JsonArray(((Vector2[]?)value ?? []).Select(v => (JsonNode)Vec(v)).ToArray()),
        PropertyKind.EffectValues => ((Particles.EffectValues?)value ?? Particles.EffectValues.None).ToJson(),
        PropertyKind.ScriptValues => ((VisualScripting.ScriptValues?)value ?? VisualScripting.ScriptValues.None).ToJson(),
        _ => throw new NotSupportedException(p.Kind.ToString()),
    };

    /// <summary>
    /// Converts JSON to a component property value. Returns false (and records an issue) when the JSON does not match
    /// the property type.
    /// </summary>
    public static bool TryReadValue(PropertyDescriptor p, JsonNode? node, string path, IssueList issues, out object? value)
    {
        value = null;
        string Expect() => p.Kind switch
        {
            PropertyKind.Float => "a number, e.g. 1.5",
            PropertyKind.Int => "a whole number, e.g. 3",
            PropertyKind.Bool => "true or false",
            PropertyKind.String => "a string",
            PropertyKind.Vector2 => "an array of 2 numbers, e.g. [0, 1]",
            PropertyKind.Vector3 => "an array of 3 numbers, e.g. [0, 1, 0]",
            PropertyKind.Color => "a color string \"#RRGGBB\" or \"#RRGGBBAA\"",
            PropertyKind.Asset => "an asset id string (from the asset's .meta file) or null",
            PropertyKind.Entity => "an object id string from the same scene, or null",
            PropertyKind.Enum => "one of: " + string.Join(", ", p.EnumNames.Select(n => $"\"{n}\"")),
            PropertyKind.IntList => "an array of whole numbers, e.g. [0, 1, -1]",
            PropertyKind.PointList => "an array of [x, y] points, e.g. [[0, 0], [1, 0], [0, 1]]",
            PropertyKind.ScriptValues => "an object with the start values of block variables, e.g. { \"health\": 30, \"drops\": [\"coin\", \"heart\"] }",
            PropertyKind.EffectValues => "an object with numbers, colors and true/false, e.g. { \"size\": 2, \"color\": \"#FF0000\" }",
            _ => p.Kind.ToString(),
        };
        bool Fail()
        {
            issues.Error(IssueCodes.WrongType, $"Property '{p.Name}' must be {Expect()}, but got {Describe(node)}.", path,
                $"Set \"{p.Name}\" to {Expect()}.");
            return false;
        }

        try
        {
            switch (p.Kind)
            {
                case PropertyKind.Float:
                    if (!TryNumber(node, out var d)) return Fail();
                    if (p.ClrType != typeof(double) && !float.IsFinite((float)d))
                    {
                        issues.Error(IssueCodes.ValueOutOfRange, $"Property '{p.Name}' is {d}, which is too large for a 32-bit float.", path,
                            "Use a regular number between -3.4e38 and 3.4e38 (most game values are far smaller).");
                        return false;
                    }
                    value = p.ClrType == typeof(double) ? d : (object)(float)d;
                    break;
                case PropertyKind.Int:
                    if (!TryNumber(node, out var i) || i != Math.Floor(i) || i < int.MinValue || i > int.MaxValue) return Fail();
                    value = (int)i;
                    break;
                case PropertyKind.Bool:
                    if (node is not JsonValue bv || !bv.TryGetValue<bool>(out var b)) return Fail();
                    value = b;
                    break;
                case PropertyKind.String:
                    if (node is null) { value = ""; break; }
                    if (node is not JsonValue sv || !sv.TryGetValue<string>(out var s)) return Fail();
                    value = s;
                    break;
                case PropertyKind.Vector2:
                    if (!TryFloats(node, 2, out var v2)) return Fail();
                    value = new Vector2(v2[0], v2[1]);
                    break;
                case PropertyKind.Vector3:
                    if (!TryFloats(node, 3, out var v3)) return Fail();
                    value = new Vector3(v3[0], v3[1], v3[2]);
                    break;
                case PropertyKind.Color:
                    if (node is not JsonValue cv || !cv.TryGetValue<string>(out var cs) || !Color.TryParse(cs, out var color)) return Fail();
                    value = color;
                    break;
                case PropertyKind.Asset:
                case PropertyKind.Entity:
                    string? id = null;
                    if (node is not null)
                    {
                        if (node is not JsonValue rv || !rv.TryGetValue<string>(out var rs)) return Fail();
                        id = string.IsNullOrEmpty(rs) ? null : rs;
                    }
                    if (id is not null && !Ids.IsValid(id))
                    {
                        issues.Error(IssueCodes.InvalidId, $"'{id}' is not a valid id.", path, $"Ids must match {Ids.Pattern}.");
                        return false;
                    }
                    value = p.Kind == PropertyKind.Asset ? new AssetRef(id) : (object)new EntityRef(id);
                    break;
                case PropertyKind.Enum:
                    if (node is not JsonValue ev || !ev.TryGetValue<string>(out var es)) return Fail();
                    var match = p.EnumNames.FirstOrDefault(n => string.Equals(n, es, StringComparison.OrdinalIgnoreCase));
                    if (match is null) return Fail();
                    value = Enum.Parse(p.ClrType, match);
                    break;
                case PropertyKind.IntList:
                    if (node is not JsonArray list) return Fail();
                    var ints = new int[list.Count];
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (!TryNumber(list[k], out var n) || n != Math.Floor(n) || n < int.MinValue || n > int.MaxValue) return Fail();
                        ints[k] = (int)n;
                    }
                    value = ints;
                    break;
                case PropertyKind.PointList:
                    if (node is not JsonArray plist) return Fail();
                    var points = new Vector2[plist.Count];
                    for (int k = 0; k < plist.Count; k++)
                    {
                        if (!TryFloats(plist[k], 2, out var pt)) return Fail();
                        points[k] = new Vector2(pt[0], pt[1]);
                    }
                    value = points;
                    break;
                case PropertyKind.EffectValues:
                    if (Particles.EffectValues.FromJson(node) is not { } values) return Fail();
                    value = values;
                    break;
                case PropertyKind.ScriptValues:
                    if (VisualScripting.ScriptValues.FromJson(node) is not { } starts) return Fail();
                    value = starts;
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return Fail();
        }

        if (p.Min is { } min && value is IConvertible && Convert.ToDouble(value, CultureInfo.InvariantCulture) < min)
            issues.Error(IssueCodes.ValueOutOfRange, $"Property '{p.Name}' is {value}, below the minimum {min}.", path, $"Use a value >= {min}.");
        if (p.Max is { } max && value is IConvertible && Convert.ToDouble(value, CultureInfo.InvariantCulture) > max)
            issues.Error(IssueCodes.ValueOutOfRange, $"Property '{p.Name}' is {value}, above the maximum {max}.", path, $"Use a value <= {max}.");
        return true;
    }

    public static bool TryNumber(JsonNode? node, out double d)
    {
        d = 0;
        if (node is not JsonValue v) return false;
        if (v.TryGetValue<double>(out d)) return double.IsFinite(d);
        if (v.TryGetValue<int>(out var i)) { d = i; return true; }
        if (v.TryGetValue<long>(out var l)) { d = l; return true; }
        return false;
    }

    private static bool TryFloats(JsonNode? node, int count, out float[] values)
    {
        values = new float[count];
        if (node is not JsonArray arr || arr.Count != count) return false;
        for (int i = 0; i < count; i++)
        {
            if (!TryNumber(arr[i], out var d) || !float.IsFinite((float)d)) return false;
            values[i] = (float)d;
        }
        return true;
    }

    public static string Describe(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "an object",
        JsonArray a => $"an array of {a.Count} item(s)",
        JsonValue v when v.TryGetValue<string>(out var s) => $"the string \"{(s.Length > 40 ? s[..40] + "..." : s)}\"",
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        _ => $"the value {node.ToJsonString()}",
    };

    // ---- Small typed field readers used by document loaders -----------------------------------------------------

    /// <summary>Reads a string field. Missing (when required) or non-string values are reported with a fix hint.</summary>
    public static string? ReadString(JsonObject obj, string key, string path, IssueList issues, bool required, string? fallback = null, string? hint = null)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            if (required) issues.Error(IssueCodes.MissingField, $"Missing required field \"{key}\".", path, hint ?? $"Add \"{key}\": \"...\".");
            return fallback;
        }
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        issues.Error(IssueCodes.WrongType, $"Field \"{key}\" must be a string, but got {Describe(node)}.", Join(path, key),
            hint ?? $"Put the value in double quotes, e.g. \"{key}\": \"text\".");
        return fallback;
    }

    public static string? ReadId(JsonObject obj, string key, string path, IssueList issues, bool required)
    {
        var s = ReadString(obj, key, path, issues, required);
        if (s is null) return null;
        if (!Ids.IsValid(s))
        {
            issues.Error(IssueCodes.InvalidId, $"\"{key}\" value '{s}' is not a valid id.", Join(path, key),
                $"Use 1-64 letters, digits, '_', '-' or '.', e.g. \"player\" or a GUID without dashes.");
            return null;
        }
        return s;
    }

    /// <summary>Reads a boolean field; wrong types are reported with a fix hint.</summary>
    public static bool ReadBool(JsonObject obj, string key, string path, IssueList issues, bool fallback, string? hint = null)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        if (node is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        issues.Error(IssueCodes.WrongType, $"Field \"{key}\" must be true or false, but got {Describe(node)}.", Join(path, key),
            hint ?? $"Use \"{key}\": true or \"{key}\": false (no quotes).");
        return fallback;
    }

    /// <summary>Reads a whole-number field within [<paramref name="min"/>, <paramref name="max"/>]; problems are reported with a fix hint.</summary>
    public static int ReadInt(JsonObject obj, string key, string path, IssueList issues, int fallback, int min = int.MinValue, int max = int.MaxValue, string? hint = null)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        var defaultHint = min == int.MinValue && max == int.MaxValue ? "Use a whole number, e.g. 3." : $"Use a whole number from {min} to {max}.";
        if (TryNumber(node, out var d) && d == Math.Floor(d))
        {
            if (d < min || d > max)
            {
                issues.Error(IssueCodes.ValueOutOfRange, $"Field \"{key}\" is {d}, outside the allowed range {min}..{max}.", Join(path, key), hint ?? defaultHint);
                return fallback;
            }
            return (int)d;
        }
        issues.Error(IssueCodes.WrongType, $"Field \"{key}\" must be a whole number, but got {Describe(node)}.", Join(path, key), hint ?? defaultHint);
        return fallback;
    }

    /// <summary>Reports keys not in <paramref name="known"/> (likely typos). "$schema" and keys starting with "_" are always allowed.</summary>
    public static void CheckUnknownKeys(JsonObject obj, IReadOnlyCollection<string> known, string path, IssueList issues, string what)
    {
        foreach (var (key, _) in obj)
        {
            if (key == "$schema" || key.StartsWith('_') || known.Contains(key)) continue;
            var suggestion = known.MinBy(k => Distance(k, key));
            var hint = suggestion is not null && Distance(suggestion, key) <= 3
                ? $"Did you mean \"{suggestion}\"? Known fields: {string.Join(", ", known)}."
                : $"Remove it. Known fields: {string.Join(", ", known)}. (Prefix a key with '_' for custom notes.)";
            issues.Error(IssueCodes.UnknownField, $"Unknown field \"{key}\" in {what}.", Join(path, key), hint);
        }
    }

    /// <summary>
    /// Appends an object key to a JSON path. Plain identifier keys use dot notation (<c>a.b</c>); keys that contain
    /// other characters (e.g. an input action named "UI.Confirm") are bracket-quoted (<c>actions["UI.Confirm"]</c>) so
    /// the path stays unambiguous. Same as <see cref="JoinKey"/>.
    /// </summary>
    public static string Join(string path, string key) => JoinKey(path, key);

    /// <summary>
    /// Appends a user-supplied object key to a JSON path: <c>path.key</c> for identifier-like keys, otherwise
    /// <c>path["key"]</c> with quotes and backslashes escaped.
    /// </summary>
    public static string JoinKey(string path, string key)
    {
        key ??= "";
        if (IsPlainKey(key)) return string.IsNullOrEmpty(path) ? key : $"{path}.{key}";
        return $"{path}[\"{key.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"]";
    }

    private static bool IsPlainKey(string key)
    {
        if (key.Length == 0 || !(char.IsAsciiLetter(key[0]) || key[0] is '_' or '$')) return false;
        foreach (var ch in key)
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '$' or '-')) return false;
        return true;
    }

    /// <summary>Case-insensitive Levenshtein distance (for "did you mean" hints).</summary>
    public static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
