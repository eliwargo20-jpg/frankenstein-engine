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
    /// <summary>An x, y, z direction or position. Text such as "3, 4" or "(3, 4, 0)" also works where a vector is wanted.</summary>
    Vector,
    /// <summary>The contents of a dictionary variable: values found by a name (key). Only dictionary blocks take one.</summary>
    Dictionary,
}

/// <summary>
/// Runtime value of the block language. Like Scratch, values convert freely: text "3" is the number 3, numbers print
/// without trailing zeros, and anything non-zero / non-empty (except "false") is true.
/// </summary>
public readonly struct BlockValue : IEquatable<BlockValue>
{
    private readonly double _number;
    private readonly object? _ref; // string, GameObject, BlockList, BlockDictionary or a boxed Vector3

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
    public static BlockValue Dictionary(BlockDictionary dictionary) => new(BlockType.Dictionary, 0, dictionary);
    public static BlockValue Vector(System.Numerics.Vector3 v) => new(BlockType.Vector, 0,
        new System.Numerics.Vector3(Finite(v.X), Finite(v.Y), Finite(v.Z)));
    public static BlockValue Vector(double x, double y, double z = 0) => Vector(new System.Numerics.Vector3((float)x, (float)y, (float)z));

    private static float Finite(float f) => float.IsFinite(f) ? f : 0;

    /// <summary>True for lists and dictionaries, which only their own blocks change.</summary>
    public bool IsContainer => Type is BlockType.List or BlockType.Dictionary;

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
        BlockType.List or BlockType.Dictionary => _ref!.ToString()!,
        BlockType.Vector => FormatVector((System.Numerics.Vector3)_ref!),
        _ => "",
    };

    /// <summary>Truth view: non-zero numbers, non-empty text other than "false"/"0", true, and existing objects are true.</summary>
    public bool AsBool() => Type switch
    {
        BlockType.Number or BlockType.Boolean => _number != 0,
        BlockType.Text => (string)_ref! is var s && s.Length > 0 && !s.Equals("false", StringComparison.OrdinalIgnoreCase) && s != "0",
        BlockType.Object => true,
        BlockType.List => ((BlockList)_ref!).Count > 0,
        BlockType.Dictionary => ((BlockDictionary)_ref!).Count > 0,
        BlockType.Vector => (System.Numerics.Vector3)_ref! != System.Numerics.Vector3.Zero,
        _ => false,
    };

    /// <summary>The object, if this value holds one.</summary>
    public GameObject? AsObject() => Type == BlockType.Object ? (GameObject)_ref! : null;

    /// <summary>The list, if this value holds one.</summary>
    public BlockList? AsList() => Type == BlockType.List ? (BlockList)_ref! : null;

    /// <summary>The dictionary, if this value holds one.</summary>
    public BlockDictionary? AsDictionary() => Type == BlockType.Dictionary ? (BlockDictionary)_ref! : null;

    /// <summary>
    /// Vector view: vectors as-is; text "x, y" or "(x, y, z)"; an object gives its position; anything else is (0, 0, 0).
    /// </summary>
    public System.Numerics.Vector3 AsVector()
    {
        switch (Type)
        {
            case BlockType.Vector: return (System.Numerics.Vector3)_ref!;
            case BlockType.Object: return ((GameObject)_ref!).Transform?.Position ?? default;
            case BlockType.Text: return TryParseVector((string)_ref!, out var v) ? v : default;
            default: return default;
        }
    }

    /// <summary>Reads "x, y" or "x, y, z", with or without brackets.</summary>
    public static bool TryParseVector(string text, out System.Numerics.Vector3 vector)
    {
        vector = default;
        var parts = text.Trim().TrimStart('(').TrimEnd(')').Split(',');
        if (parts.Length is < 2 or > 3) return false;
        var v = new float[3];
        for (int i = 0; i < parts.Length; i++)
            if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i])) return false;
        vector = new(v[0], v[1], v[2]);
        return true;
    }

    /// <summary>The value itself, or an independent copy when it is a list or dictionary (used for defaults).</summary>
    internal BlockValue Fresh() => AsList() is { } l ? List(l.Copy()) : AsDictionary() is { } d ? Dictionary(d.Copy()) : this;

    /// <summary>"(x, y)" when z is 0, otherwise "(x, y, z)".</summary>
    public static string FormatVector(System.Numerics.Vector3 v) =>
        v.Z == 0 ? $"({FormatNumber(Math.Round(v.X, 4))}, {FormatNumber(Math.Round(v.Y, 4))})"
                 : $"({FormatNumber(Math.Round(v.X, 4))}, {FormatNumber(Math.Round(v.Y, 4))}, {FormatNumber(Math.Round(v.Z, 4))})";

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
        if (a.Type == BlockType.Vector || b.Type == BlockType.Vector) return System.Numerics.Vector3.Distance(a.AsVector(), b.AsVector()) < 1e-4f;
        if (a.IsNumeric && b.IsNumeric) return a.AsNumber() == b.AsNumber();
        return string.Equals(a.AsText(), b.AsText(), StringComparison.OrdinalIgnoreCase);
    }

    public bool Equals(BlockValue other) => Type == other.Type && _number.Equals(other._number) && Equals(_ref, other._ref);
    public override bool Equals(object? obj) => obj is BlockValue v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Type, _number, _ref);
    public override string ToString() => AsText();
}
