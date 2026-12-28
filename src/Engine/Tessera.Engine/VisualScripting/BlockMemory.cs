namespace Tessera.VisualScripting;

/// <summary>
/// Memory that running blocks use for a moment and give back: the inputs of a block, and the parameters and variables of a custom
/// block. Without it a game with thousands of scripts throws away megabytes each second, and collecting that makes it stutter.
/// Each program thread has its own, so games on different threads never share any. What is not given back (a script that was
/// stopped or failed) is simply collected as before.
/// </summary>
internal sealed class BlockMemory
{
    private const int Longest = 32, Most = 64;
    [ThreadStatic] private static BlockMemory? _here;

    private readonly Stack<BlockValue[]>?[] _inputs = new Stack<BlockValue[]>?[Longest + 1];
    private readonly Stack<Frame>?[] _frames = new Stack<Frame>?[Longest + 1];

    /// <summary>The memory of the thread that runs now.</summary>
    public static BlockMemory Here => _here ??= new BlockMemory();

    /// <summary>An empty array of exactly this length. A script can call itself, so there can be many of one length in use.</summary>
    public BlockValue[] Rent(int length)
    {
        if (length == 0) return [];
        return length <= Longest && _inputs[length] is { Count: > 0 } free ? free.Pop() : new BlockValue[length];
    }

    /// <summary>Takes an array back. Nothing may use it afterwards.</summary>
    public void Return(BlockValue[] values)
    {
        if (values.Length is 0 or > Longest) return;
        Array.Clear(values); // so that it doesn't keep objects alive
        var free = _inputs[values.Length] ??= new Stack<BlockValue[]>();
        if (free.Count < Most) free.Push(values);
    }

    public Frame RentFrame(int slots) => slots <= Longest && _frames[slots] is { Count: > 0 } free ? free.Pop() : new Frame(slots);

    public void Return(Frame frame)
    {
        if (frame.Slots.Length > Longest) return;
        Array.Clear(frame.Slots);
        frame.ReturnValue = BlockValue.Zero;
        frame.Returning = false;
        var free = _frames[frame.Slots.Length] ??= new Stack<Frame>();
        if (free.Count < Most) free.Push(frame);
    }
}

/// <summary>The text of a warning that is shown once: it is only put together when it will be shown.</summary>
[System.Runtime.CompilerServices.InterpolatedStringHandler]
public ref struct WarningText
{
    private System.Runtime.CompilerServices.DefaultInterpolatedStringHandler _text;

    public WarningText(int literalLength, int formattedCount, BlockContext context, string key, out bool wanted)
    {
        wanted = !context.HasWarned(key);
        if (wanted) _text = new(literalLength, formattedCount);
    }

    public void AppendLiteral(string text) => _text.AppendLiteral(text);
    public void AppendFormatted<T>(T value) => _text.AppendFormatted(value);
    public void AppendFormatted<T>(T value, string? format) => _text.AppendFormatted(value, format);
    internal string Finish() => _text.ToStringAndClear();
}
