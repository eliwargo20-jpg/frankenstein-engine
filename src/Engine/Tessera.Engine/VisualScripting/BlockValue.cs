using System.Globalization;
using Tessera.EntityComponentSystem;

namespace Tessera.VisualScripting;

/// <summary>Static value types used for type checking block inputs and outputs.</summary>
public enum BlockType
{
    /// <summary>Accepts or produces anything (variables, function results).</summary>
    Any,
    Number,
    Text,
    Boolean,
    /// <summary>A game object (found by name or id when given as text).</summary>
    Object,
    /// <summary>No value (statements, functions without a return value).</summary>
    None,
    /// <summary>The contents of a list variable. Only list blocks take one; everywhere else a list becomes text.</summary>
    List,
}

/// <summary>
/// Runtime value of the block language. Like Scratch, values convert freely: text "3" is the number 3, numbers print
/// without trailing zeros, and anything non-zero / non-empty (except "false") is true.
/// </summary>
public readonly struct BlockValue : IEquatable<BlockValue>
{
    private readonly double _number;
    private readonly object? _ref; // string, GameObject or BlockList

    private BlockValue(BlockType type, double number, object? reference)
    {
        Type = type;
        _number = number;
        _ref = reference;
    }

    public BlockType Type { get; }

    public static readonly BlockValue Nothing = new(BlockType.None, 0, null);
    public static readonly BlockValue Zero = Number(0);
    public static readonly BlockValue True = Boolean(true);
    public static readonly BlockValue False = Boolean(false);
    public static readonly BlockValue EmptyText = Text("");

    public static BlockValue Number(double n) => new(BlockType.Number, double.IsFinite(n) ? n : 0, null);
    public static BlockValue Text(string? s) => new(BlockType.Text, 0, s ?? "");
    public static BlockValue Boolean(bool b) => new(BlockType.Boolean, b ? 1 : 0, null);
    public static BlockValue Object(GameObject? o) => o is null ? Nothing : new(BlockType.Object, 0, o);

    public static BlockValue List(BlockList list) => new(BlockType.List, 0, list);

    /// <summary>Numeric view: numbers as-is, text parsed (invariant culture, 0 when not a number), booleans 1/0.</summary>
    public double AsNumber() => Type switch
    {
        BlockType.Number or BlockType.Boolean => _number,
        BlockType.Text => double.TryParse((string)_ref!, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : 0,
        _ => 0,
    };

    /// <summary>Text view: numbers without trailing zeros ("3", "0.5"), booleans "true"/"false", objects by name.</summary>
    public string AsText() => Type switch
    {
        BlockType.Number => FormatNumber(_number),
        BlockType.Text => (string)_ref!,
        BlockType.Boolean => _number != 0 ? "true" : "false",
        BlockType.Object => ((GameObject)_ref!).Name,
        BlockType.List => _ref!.ToString()!,
        _ => "",
    };

    /// <summary>Truth view: non-zero numbers, non-empty text other than "false"/"0", true, and existing objects are true.</summary>
    public bool AsBool() => Type switch
    {
        BlockType.Number or BlockType.Boolean => _number != 0,
        BlockType.Text => (string)_ref! is var s && s.Length > 0 && !s.Equals("false", StringComparison.OrdinalIgnoreCase) && s != "0",
        BlockType.Object => true,
        BlockType.List => ((BlockList)_ref!).Count > 0,
        _ => false,
    };

    /// <summary>The object, if this value holds one.</summary>
    public GameObject? AsObject() => Type == BlockType.Object ? (GameObject)_ref! : null;

    /// <summary>The list, if this value holds one.</summary>
    public BlockList? AsList() => Type == BlockType.List ? (BlockList)_ref! : null;

    /// <summary>The value itself, or an independent copy when it is a list (used for defaults).</summary>
    internal BlockValue Fresh() => AsList() is { } l ? List(l.Copy()) : this;

    /// <summary>True when the value is a number, or text that parses as a number.</summary>
    public bool IsNumeric => Type is BlockType.Number or BlockType.Boolean ||
        (Type == BlockType.Text && double.TryParse((string)_ref!, NumberStyles.Float, CultureInfo.InvariantCulture, out _));

    public static string FormatNumber(double n)
    {
        if (n == Math.Floor(n) && Math.Abs(n) < 1e15) return ((long)n).ToString(CultureInfo.InvariantCulture);
        return Math.Round(n, 10).ToString("0.##########", CultureInfo.InvariantCulture);
    }

    /// <summary>Block-language equality: numeric when both sides are numeric, otherwise case-insensitive text.</summary>
    public static bool LooseEquals(BlockValue a, BlockValue b)
    {
        if (a.Type == BlockType.Object || b.Type == BlockType.Object) return ReferenceEquals(a.AsObject(), b.AsObject());
        if (a.IsNumeric && b.IsNumeric) return a.AsNumber() == b.AsNumber();
        return string.Equals(a.AsText(), b.AsText(), StringComparison.OrdinalIgnoreCase);
    }

    public bool Equals(BlockValue other) => Type == other.Type && _number.Equals(other._number) && Equals(_ref, other._ref);
    public override bool Equals(object? obj) => obj is BlockValue v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Type, _number, _ref);
    public override string ToString() => AsText();
}
