using System.Text.Json.Nodes;
using Tessera.Validation;

namespace Tessera.Serialization;

/// <summary>
/// The parts of one JSON object that its reader could not use: values of the wrong kind, fields it doesn't know and entries
/// it had to skip. The reader hands them over, the thing that was read carries them along, and the writer puts them back where
/// they were, so opening and saving a damaged file never makes it worse. Nothing here has any effect in a game.
/// </summary>
internal sealed class KeptJson
{
    /// <summary>What a section that could not be read is called once something new has taken its place.</summary>
    public const string Replaced = "_damaged_";

    /// <param name="Instead">What the writer writes for what was read instead. As long as it still does, nobody has changed the value.</param>
    private sealed record Field(string Key, JsonNode? Raw, JsonNode? Instead, bool Unknown, bool Section)
    {
        /// <summary>A note ("_..."): allowed, so not damage.</summary>
        public bool IsNote => Unknown && IsNoteKey(Key);
    }

    private readonly List<Field> _fields = [];
    private readonly Dictionary<string, List<(int Index, JsonNode? Raw)>> _entries = new(StringComparer.Ordinal);

    /// <summary>True when there is more here than notes.</summary>
    public bool HasDamage => _entries.Count > 0 || _fields.Any(f => !f.IsNote);

    private static bool IsNoteKey(string key) => key.StartsWith('_') || key == "$schema";

    /// <summary>
    /// Collects the fields of <paramref name="source"/> that were not understood. Returns <paramref name="skipped"/>, or
    /// something new when there is something to keep, or null when there is nothing.
    /// </summary>
    /// <param name="known">The fields the reader knows.</param>
    /// <param name="sections">Fields that hold more things with a <see cref="KeptJson"/> of their own: only kept when they can't be read at all.</param>
    /// <param name="firstIssue">Number of issues before the object was read; the ones after it say which fields are wrong.</param>
    /// <param name="write">Writes what was read (without what is kept).</param>
    /// <param name="skipped">The entries that were skipped while reading, if any.</param>
    /// <param name="except">Fields that are never kept here: ids that get a new value when they can't be used, and lists that keep their own damage.</param>
    public static KeptJson? Collect(JsonObject source, string path, IReadOnlyCollection<string> known, IReadOnlyCollection<string> sections,
        IssueList issues, int firstIssue, Func<JsonObject> write, KeptJson? skipped = null, IReadOnlyCollection<string>? except = null)
    {
        var kept = skipped;
        bool wrong = issues.Items.Count > firstIssue;
        JsonObject? written = null;
        foreach (var (key, raw) in source)
        {
            if (IsNoteKey(key) || (wrong && !known.Contains(key)))
            {
                if (!known.Contains(key)) (kept ??= new())._fields.Add(new(key, raw?.DeepClone(), null, true, false));
                continue;
            }
            if (!wrong || except?.Contains(key) == true) continue;
            var at = Json.Join(path, key);
            bool section = sections.Contains(key);
            for (int i = firstIssue; i < issues.Items.Count; i++)
            {
                if (issues.Items[i] is not { Severity: IssueSeverity.Error, JsonPath: { } p } || !p.StartsWith(at, StringComparison.Ordinal)) continue;
                if (p.Length > at.Length && (section || p[at.Length] is not ('.' or '['))) continue;
                if (section && issues.Items[i].Code != IssueCodes.WrongType) continue; // about what is missing in it, not about the section
                written ??= write();
                (kept ??= new())._fields.Add(new(key, raw?.DeepClone(), written[key]?.DeepClone(), false, section || raw is JsonObject));
                break;
            }
        }
        return kept;
    }

    /// <summary>Keeps an entry of a list that could not be read, at the place it has in the file.</summary>
    public void Skip(string list, int index, JsonNode? raw)
    {
        if (!_entries.TryGetValue(list, out var entries)) _entries[list] = entries = [];
        entries.Add((index, raw?.DeepClone()));
    }

    /// <summary>Keeps a value that was read but can't be used.</summary>
    public void Keep(string key, JsonNode? raw, JsonNode? instead)
    {
        _fields.RemoveAll(f => f.Key == key);
        _fields.Add(new(key, raw, instead, false, false));
    }

    /// <summary>Only the notes, or null without any.</summary>
    public KeptJson? WithoutDamage()
    {
        if (!_fields.Any(f => f.IsNote)) return null;
        var notes = new KeptJson();
        notes._fields.AddRange(_fields.Where(f => f.IsNote));
        return notes;
    }

    /// <summary>Puts everything back into what was written. A value that was changed since it was read stays changed.</summary>
    public void WriteTo(JsonObject json)
    {
        foreach (var f in _fields)
        {
            if (f.Unknown) { if (!json.ContainsKey(f.Key)) json[f.Key] = f.Raw?.DeepClone(); }
            else if (JsonNode.DeepEquals(json[f.Key], f.Instead)) json[f.Key] = f.Raw?.DeepClone();
            else if (f.Section) json[Replaced + f.Key] = f.Raw?.DeepClone();
        }
        foreach (var (key, entries) in _entries)
        {
            if (json[key] is not JsonArray list) json[key] = list = [];
            var good = list.ToList();
            list.Clear();
            int next = 0;
            foreach (var (index, raw) in entries)
            {
                while (next < good.Count && list.Count < index) list.Add(good[next++]);
                list.Add(raw?.DeepClone());
            }
            while (next < good.Count) list.Add(good[next++]);
        }
    }
}
