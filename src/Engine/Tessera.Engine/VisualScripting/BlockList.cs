namespace Tessera.VisualScripting;

/// <summary>
/// The contents of a list variable: an ordered, growable sequence of numbers, texts, true/false values and objects.
/// Item numbers start at 1, like in Scratch. Reading an item that doesn't exist gives empty text; changing one does nothing.
/// Lists hold values, never other lists: adding a list adds its text.
/// </summary>
public sealed class BlockList
{
    /// <summary>Most items one list can hold, so a runaway loop can't exhaust memory.</summary>
    public const int MaxItems = 200_000;

    private readonly List<BlockValue> _items;

    public BlockList() => _items = new();
    public BlockList(IEnumerable<BlockValue> items) => _items = items.Take(MaxItems).Select(Flat).ToList();

    public IReadOnlyList<BlockValue> Items => _items;
    public int Count => _items.Count;

    /// <summary>An independent copy (every object gets its own list from the script's default).</summary>
    public BlockList Copy() => new(_items);

    /// <summary>Adds an item at the end. Returns false when the list is full.</summary>
    public bool Add(BlockValue item)
    {
        if (_items.Count >= MaxItems) return false;
        _items.Add(Flat(item));
        return true;
    }

    /// <summary>Inserts before item <paramref name="number"/>; one past the end adds. Returns false when the list is full.</summary>
    public bool Insert(double number, BlockValue item)
    {
        if (_items.Count >= MaxItems) return false;
        int i = Index(number);
        if (i >= 0 && i <= _items.Count) _items.Insert(i, Flat(item));
        return true;
    }

    public void Replace(double number, BlockValue item)
    {
        int i = Index(number);
        if (i >= 0 && i < _items.Count) _items[i] = Flat(item);
    }

    public void Delete(double number)
    {
        int i = Index(number);
        if (i >= 0 && i < _items.Count) _items.RemoveAt(i);
    }

    public void Clear() => _items.Clear();

    public BlockValue Get(double number)
    {
        int i = Index(number);
        return i >= 0 && i < _items.Count ? _items[i] : BlockValue.EmptyText;
    }

    /// <summary>Number of the first equal item (compared like the "=" block), or 0 when there is none.</summary>
    public int NumberOf(BlockValue item)
    {
        item = Flat(item);
        return _items.FindIndex(x => BlockValue.LooseEquals(x, item)) + 1;
    }

    /// <summary>All items as one text.</summary>
    public string Join(string separator) => string.Join(separator, _items.Select(i => i.AsText()));

    public override string ToString() => Join(", ");

    private static int Index(double number) => number is >= 1 and <= MaxItems + 1 ? (int)number - 1 : -1;

    private static BlockValue Flat(BlockValue v) => v.AsList() is { } l ? BlockValue.Text(l.ToString()) : v;
}
