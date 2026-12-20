namespace Tessera.VisualScripting;

/// <summary>
/// The contents of a dictionary variable: values found by a name (the key), such as prices by item name or how many of
/// each item a player carries. Keys are text and compare without case ("Sword" and "sword" are the same key); the first
/// spelling is kept. Keys stay in the order they were added. Reading a key that isn't there gives empty text.
/// Dictionaries hold values, never lists or other dictionaries: storing one stores its text.
/// </summary>
public sealed class BlockDictionary
{
    /// <summary>Most keys one dictionary can hold, so a runaway loop can't exhaust memory.</summary>
    public const int MaxItems = 200_000;
    /// <summary>Longest key.</summary>
    public const int MaxKeyLength = 1_000;

    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _keys = new();
    private readonly List<BlockValue> _values = new();

    public BlockDictionary() { }

    public BlockDictionary(IEnumerable<KeyValuePair<string, BlockValue>> items)
    {
        foreach (var (k, v) in items) Set(k, v);
    }

    public int Count => _keys.Count;
    public IReadOnlyList<string> Keys => _keys;
    public IEnumerable<KeyValuePair<string, BlockValue>> Items => _keys.Select((k, i) => new KeyValuePair<string, BlockValue>(k, _values[i]));

    /// <summary>An independent copy (every object gets its own dictionary from the script's default).</summary>
    public BlockDictionary Copy() => new(Items);

    /// <summary>Sets the value of a key, adding the key when it is new. Returns false when the dictionary is full.</summary>
    public bool Set(string key, BlockValue value)
    {
        key = Clip(key);
        value = Flat(value);
        if (_index.TryGetValue(key, out var i)) { _values[i] = value; return true; }
        if (_keys.Count >= MaxItems) return false;
        _index[key] = _keys.Count;
        _keys.Add(key);
        _values.Add(value);
        return true;
    }

    public BlockValue Get(string key) => _index.TryGetValue(Clip(key), out var i) ? _values[i] : BlockValue.EmptyText;

    public bool Has(string key) => _index.ContainsKey(Clip(key));

    public void Remove(string key)
    {
        if (!_index.Remove(Clip(key), out var i)) return;
        _keys.RemoveAt(i);
        _values.RemoveAt(i);
        for (int j = i; j < _keys.Count; j++) _index[_keys[j]] = j;
    }

    public void Clear()
    {
        _index.Clear();
        _keys.Clear();
        _values.Clear();
    }

    public override string ToString() => "{" + string.Join(", ", _keys.Select((k, i) => $"{k}: {_values[i].AsText()}")) + "}";

    private static string Clip(string key) => key.Length > MaxKeyLength ? key[..MaxKeyLength] : key;

    private static BlockValue Flat(BlockValue v) => v.IsContainer ? BlockValue.Text(v.AsText()) : v;
}
