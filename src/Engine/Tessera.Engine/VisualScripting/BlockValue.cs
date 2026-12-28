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
    // A vector lies in the value itself (x and y where a number is, z beside the type), because games make thousands of them each second.
    private readonly long _bits;
    private readonly object? _ref; // string, GameObject, BlockList or BlockDictionary
    private readonly float _z;

    private BlockValue(BlockType type, double number, object? reference)
    {
        Type = type;
        _bits = BitConverter.DoubleToInt64Bits(number);
        _ref = reference;
    }

    private BlockValue(System.Numerics.Vector3 v)
    {
        Type = BlockType.Vector;
        _bits = (long)BitConverter.SingleToInt32Bits(v.X) << 32 | BitConverter.SingleToUInt32Bits(v.Y);
        _z = v.Z;
    }

    private double Raw => BitConverter.Int64BitsToDouble(_bits);
    private System.Numerics.Vector3 Coordinates => new(BitConverter.Int32BitsToSingle((int)(_bits >> 32)), BitConverter.Int32BitsToSingle((int)_bits), _z);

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
    public static BlockValue Vector(System.Numerics.Vector3 v) => new(new System.Numerics.Vector3(Finite(v.X), Finite(v.Y), Finite(v.Z)));
    public static BlockValue Vector(double x, double y, double z = 0) => Vector(new System.Numerics.Vector3((float)x, (float)y, (float)z));

    private static float Finite(float f) => float.IsFinite(f) ? f : 0;

    /// <summary>True for lists and dictionaries, which only their own blocks change.</summary>
    public bool IsContainer => Type is BlockType.List or BlockType.Dictionary;

    /// <summary>Numeric view: numbers as-is, text parsed (invariant culture, 0 when not a number), booleans 1/0.</summary>
    public double AsNumber() => Type switch
    {
        BlockType.Number or BlockType.Boolean => Raw,
        BlockType.Text => double.TryParse((string)_ref!, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : 0,
        _ => 0,
    };

    /// <summary>Text view: numbers without trailing zeros ("3", "0.5"), booleans "true"/"false", objects by name.</summary>
    public string AsText() => Type switch
    {
        BlockType.Number => FormatNumber(Raw),
        BlockType.Text => (string)_ref!,
        BlockType.Boolean => Raw != 0 ? "true" : "false",
        BlockType.Object => ((GameObject)_ref!).Name,
        BlockType.List or BlockType.Dictionary => _ref!.ToString()!,
        BlockType.Vector => FormatVector(Coordinates),
        _ => "",
    };

    /// <summary>Truth view: non-zero numbers, non-empty text other than "false"/"0", true, and existing objects are true.</summary>
    public bool AsBool() => Type switch
    {
        BlockType.Number or BlockType.Boolean => Raw != 0,
        BlockType.Text => (string)_ref! is var s && s.Length > 0 && !s.Equals("false", StringComparison.OrdinalIgnoreCase) && s != "0",
        BlockType.Object => true,
        BlockType.List => ((BlockList)_ref!).Count > 0,
        BlockType.Dictionary => ((BlockDictionary)_ref!).Count > 0,
        BlockType.Vector => Coordinates != System.Numerics.Vector3.Zero,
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
            case BlockType.Vector: return Coordinates;
            case BlockType.Object: return ((GameObject)_ref!).Transform?.Position ?? default;
            case BlockType.Text: return TryParseVector((string)_ref!, out var v) ? v : default;
            default: return default;
        }
    }

    /// <summary>Reads "x, y" or "x, y, z", with or without brackets.</summary>
    public static bool TryParseVector(string text, out System.Numerics.Vector3 vector)
    {
        vector = default;
        var rest = text.AsSpan().Trim().TrimStart('(').TrimEnd(')');
        Span<float> v = stackalloc float[3];
        v.Clear();
        for (int i = 0; ; i++)
        {
            int comma = rest.IndexOf(',');
            if (i == 3 || (i == 0 && comma < 0)) return false; // two or three numbers
            var part = comma < 0 ? rest : rest[..comma];
            if (!float.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i])) return false;
            if (comma < 0) break;
            rest = rest[(comma + 1)..];
        }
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

    public bool Equals(BlockValue other) => Type == other.Type && (Type == BlockType.Vector ? Coordinates.Equals(other.Coordinates) : Raw.Equals(other.Raw) && Equals(_ref, other._ref));
    public override bool Equals(object? obj) => obj is BlockValue v && Equals(v);
    public override int GetHashCode() => Type == BlockType.Vector ? HashCode.Combine(Type, Coordinates) : HashCode.Combine(Type, Raw, _ref);
    public override string ToString() => AsText();
}
