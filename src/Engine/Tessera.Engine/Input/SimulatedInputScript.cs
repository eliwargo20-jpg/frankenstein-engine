using System.Globalization;
using System.Text;

namespace Tessera.Input;

/// <summary>What a <see cref="SimulatedInputScript"/> entry drives.</summary>
public enum SimulatedInputKind
{
    /// <summary>A keyboard key ("Space").</summary>
    Key,
    /// <summary>A mouse button ("MouseLeft").</summary>
    MouseButton,
    /// <summary>A gamepad button of gamepad 0 ("GamepadA").</summary>
    GamepadButton,
    /// <summary>A gamepad axis of gamepad 0 with a value ("GamepadLeftX=0.5").</summary>
    GamepadAxis,
    /// <summary>The mouse pointer at a place in the window ("MouseAt=640x360", pixels from the top-left corner).</summary>
    MousePosition,
    /// <summary>The mouse moving by so many pixels in every frame, to the right and down ("MouseMove=4x0").</summary>
    MouseMove,
    /// <summary>Text typed on the keyboard, one character per frame from the start of each range ("Type=hello").</summary>
    Text,
}

/// <summary>An inclusive frame range [Start, End] of a simulated input entry.</summary>
public readonly record struct FrameRange(long Start, long End)
{
    /// <summary>True when <paramref name="frame"/> is inside the range.</summary>
    public bool Contains(long frame) => frame >= Start && frame <= End;
    /// <inheritdoc/>
    public override string ToString() => Start == End ? Start.ToString(CultureInfo.InvariantCulture) : $"{Start}-{End}";
}

/// <summary>One input of a script and the frames during which it is held.</summary>
public sealed class SimulatedInputEntry
{
    internal SimulatedInputEntry(SimulatedInputKind kind, int code, float value, string name)
    {
        Kind = kind;
        Code = code;
        Value = value;
        Name = name;
    }

    /// <summary>Kind of input.</summary>
    public SimulatedInputKind Kind { get; }
    /// <summary>Enum value (as int) of the <see cref="Input.Key"/>, <see cref="Input.MouseButton"/>, <see cref="Input.GamepadButton"/> or <see cref="Input.GamepadAxis"/>.</summary>
    public int Code { get; }
    /// <summary>Axis value while held (axes only; 1 for buttons).</summary>
    public float Value { get; }
    /// <summary>Where the mouse pointer is while held, or how far it moves in each frame (<see cref="SimulatedInputKind.MousePosition"/> and <see cref="SimulatedInputKind.MouseMove"/> only).</summary>
    public System.Numerics.Vector2 Position { get; internal init; }
    /// <summary>The characters to type (<see cref="SimulatedInputKind.Text"/> only).</summary>
    public string Text { get; internal init; } = "";
    /// <summary>Canonical name as written by <see cref="SimulatedInputScript.ToString"/> ("Space", "MouseLeft", "GamepadA", "GamepadLeftX=0.5").</summary>
    public string Name { get; }
    /// <summary>Frame ranges (inclusive) during which the input is held.</summary>
    public List<FrameRange> Ranges { get; } = [];

    /// <summary>True when the input is held during <paramref name="frame"/>.</summary>
    public bool IsHeldAt(long frame)
    {
        foreach (var r in Ranges) if (r.Contains(frame)) return true;
        return false;
    }

    internal bool Applied; // what this script last reported to the state
}

/// <summary>
/// Scripted input for automated and AI-driven test runs (<c>tessera run --input "..."</c>). Syntax:
/// <code>Right@0-90; Space@20-24, 60; MouseLeft@30; GamepadA@100-110; GamepadLeftX=-1@120-180</code>
/// Entries are separated by ';' (or new lines). Each entry is <c>&lt;input&gt;@&lt;frames&gt;</c>; frames are a
/// frame number or an inclusive range "start-end", several separated by ','. Inputs are key names (see
/// <see cref="Key"/>), MouseLeft/MouseRight/MouseMiddle, Gamepad&lt;Button&gt; (gamepad 0, e.g. GamepadStart) or
/// Gamepad&lt;Axis&gt;=&lt;value&gt; (e.g. GamepadLeftY=1, stick Y positive up), or MouseAt=&lt;x&gt;x&lt;y&gt; for the pointer, or
/// Type=&lt;text&gt; to type a text from that frame on, one character per frame (the text can't contain ';' or '@'). Names are case-insensitive. Frame 0 is the
/// first frame of the game.
/// <para>
/// <see cref="Apply"/> only reports changes (press when a range starts, release when it ends), so real devices keep
/// working alongside the script and edge detection (pressed/released) behaves like real input.
/// </para>
/// </summary>
public sealed class SimulatedInputScript
{
    /// <summary>Longest accepted script text.</summary>
    public const int MaxTextLength = 64 * 1024;
    /// <summary>Most entries (inputs × ranges) in one script.</summary>
    public const int MaxRanges = 4096;
    /// <summary>Largest frame number.</summary>
    public const long MaxFrame = int.MaxValue;

    private readonly List<SimulatedInputEntry> _entries;

    private SimulatedInputScript(List<SimulatedInputEntry> entries) => _entries = entries;

    /// <summary>The inputs of the script (one entry per distinct input; ranges of repeated inputs are merged).</summary>
    public IReadOnlyList<SimulatedInputEntry> Entries => _entries;

    /// <summary>Last frame in which any input is held (-1 for an empty script).</summary>
    public long LastFrame
    {
        get
        {
            long max = -1;
            foreach (var e in _entries) foreach (var r in e.Ranges) max = Math.Max(max, r.End);
            return max;
        }
    }

    /// <summary>Parses a script or throws <see cref="FormatException"/> with the same message <see cref="TryParse"/> reports.</summary>
    public static SimulatedInputScript Parse(string text) =>
        TryParse(text, out var script, out var error) ? script! : throw new FormatException(error);

    /// <summary>
    /// Parses a script. Returns false with a message that names the bad entry, what is wrong and how to fix it.
    /// An empty or whitespace-only text is a valid script with no entries.
    /// </summary>
    public static bool TryParse(string? text, out SimulatedInputScript? script, out string? error)
    {
        script = null;
        error = null;
        text ??= "";
        if (text.Length > MaxTextLength)
        {
            error = $"Input script is {text.Length} characters long; the limit is {MaxTextLength}.";
            return false;
        }

        var entries = new List<SimulatedInputEntry>();
        var byName = new Dictionary<string, SimulatedInputEntry>(StringComparer.Ordinal);
        int rangeCount = 0, index = 0;
        foreach (var raw in text.Split([';', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            index++;
            string Fail(string what, string fix) => $"Input script entry {index} ('{raw}'): {what} {fix}";

            var at = raw.IndexOf('@');
            if (at < 0)
            {
                error = Fail("missing '@'.", "Write <input>@<frames>, e.g. 'Right@0-90' or 'Space@20'.");
                return false;
            }
            var inputText = raw[..at].Trim();
            var framesText = raw[(at + 1)..].Trim();
            if (inputText.Length == 0)
            {
                error = Fail("no input name before '@'.", "Write a key name (e.g. Space), MouseLeft or Gamepad<Button> before '@'.");
                return false;
            }
            if (!TryParseInput(inputText, out var kind, out var code, out var value, out var position, out var canonical, out var inputError))
            {
                error = $"Input script entry {index} ('{raw}'): {inputError}";
                return false;
            }
            if (framesText.Length == 0)
            {
                error = Fail("no frames after '@'.", "Write a frame number or range after '@', e.g. '@20' or '@20-24'.");
                return false;
            }

            if (!byName.TryGetValue(canonical, out var entry))
            {
                entry = new SimulatedInputEntry(kind, code, value, canonical) { Position = position, Text = kind == SimulatedInputKind.Text ? canonical[5..] : "" };
                byName[canonical] = entry;
                entries.Add(entry);
            }
            foreach (var part in framesText.Split(',', StringSplitOptions.TrimEntries))
            {
                if (!TryParseRange(part, out var range, out var rangeError))
                {
                    error = Fail(rangeError!, "Frames are whole numbers >= 0: '20', '20-24' or '20-24, 40'.");
                    return false;
                }
                if (++rangeCount > MaxRanges)
                {
                    error = Fail($"the script has more than {MaxRanges} frame ranges.", "Shorten the script.");
                    return false;
                }
                entry.Ranges.Add(range);
            }
        }
        script = new SimulatedInputScript(entries);
        return true;
    }

    private static bool TryParseInput(string text, out SimulatedInputKind kind, out int code, out float value, out System.Numerics.Vector2 position, out string canonical, out string? error)
    {
        kind = default; code = 0; value = 1f; position = default; canonical = ""; error = null;
        const string Help = "Use a key name (e.g. Space, A, Left), MouseLeft/MouseRight/MouseMiddle, Gamepad<Button> (e.g. GamepadA), Gamepad<Axis>=<value> (e.g. GamepadLeftX=-1), MouseAt=<x>x<y> (e.g. MouseAt=640x360), MouseMove=<x>x<y> (e.g. MouseMove=4x0) or Type=<text> (e.g. Type=hello).";

        bool moves = text.StartsWith("MouseMove", StringComparison.OrdinalIgnoreCase);
        if (moves || text.StartsWith("MouseAt", StringComparison.OrdinalIgnoreCase))
        {
            var parts = text[(moves ? 9 : 7)..].TrimStart().TrimStart('=').Split('x', 'X');
            if (parts.Length != 2 || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px)
                || !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py) || !float.IsFinite(px) || !float.IsFinite(py))
            {
                error = moves ? $"'{text}' is not a way for the mouse. Write the pixels to the right and down for each frame, e.g. 'MouseMove=4x0@0-30'." : $"'{text}' is not a place in the window. Write the pixels from the top-left corner, e.g. 'MouseAt=640x360@0-30'.";
                return false;
            }
            kind = moves ? SimulatedInputKind.MouseMove : SimulatedInputKind.MousePosition;
            position = new System.Numerics.Vector2(px, py);
            canonical = string.Create(CultureInfo.InvariantCulture, $"{(moves ? "MouseMove" : "MouseAt")}={px:0.###}x{py:0.###}");
            return true;
        }

        if (text.StartsWith("Type=", StringComparison.OrdinalIgnoreCase))
        {
            if (text.Length == 5) { error = "there is no text after 'Type='. Write e.g. 'Type=hello@30'."; return false; }
            kind = SimulatedInputKind.Text;
            canonical = "Type=" + text[5..];
            return true;
        }

        var eq = text.IndexOf('=');
        if (eq >= 0)
        {
            var name = text[..eq].Trim();
            var valueText = text[(eq + 1)..].Trim();
            if (!name.StartsWith("Gamepad", StringComparison.OrdinalIgnoreCase) || !InputNames.TryParseGamepadAxis(name[7..], out var axis))
            {
                var s = name.StartsWith("Gamepad", StringComparison.OrdinalIgnoreCase) ? InputNames.SuggestGamepadAxis(name[7..]) : null;
                error = $"'{name}' is not a gamepad axis; only axes take '=<value>'." +
                        (s is not null ? $" Did you mean 'Gamepad{s}'?" : "") + $" Axes: {string.Join(", ", InputNames.GamepadAxisNames.Select(n => "Gamepad" + n))}.";
                return false;
            }
            if (!float.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !float.IsFinite(value))
            {
                error = $"'{valueText}' is not a number. Write the axis value as a number, e.g. 'Gamepad{axis}=0.5'.";
                return false;
            }
            var min = axis is GamepadAxis.LeftTrigger or GamepadAxis.RightTrigger ? 0f : -1f;
            if (value < min || value > 1f)
            {
                error = $"axis value {valueText} is outside {min}..1. Use a value in {min}..1.";
                return false;
            }
            kind = SimulatedInputKind.GamepadAxis;
            code = (int)axis;
            canonical = $"Gamepad{axis}={value.ToString("0.###", CultureInfo.InvariantCulture)}";
            return true;
        }

        if (text.StartsWith("Mouse", StringComparison.OrdinalIgnoreCase))
        {
            var rest = text[5..];
            if (InputNames.TryParseMouseButton(rest, out var mb))
            {
                kind = SimulatedInputKind.MouseButton; code = (int)mb; canonical = "Mouse" + mb;
                return true;
            }
            var s = InputNames.SuggestMouseButton(rest);
            error = $"unknown mouse button '{text}'." + (s is not null ? $" Did you mean 'Mouse{s}'?" : "") + " Use MouseLeft, MouseRight or MouseMiddle.";
            return false;
        }

        if (text.StartsWith("Gamepad", StringComparison.OrdinalIgnoreCase))
        {
            var rest = text[7..];
            if (InputNames.TryParseGamepadButton(rest, out var gb))
            {
                kind = SimulatedInputKind.GamepadButton; code = (int)gb; canonical = "Gamepad" + gb;
                return true;
            }
            if (InputNames.TryParseGamepadAxis(rest, out var ga))
            {
                error = $"'{text}' is a gamepad axis and needs a value. Write e.g. 'Gamepad{ga}=1@0-30'.";
                return false;
            }
            var s = InputNames.SuggestGamepadButton(rest);
            error = $"unknown gamepad button '{text}'." + (s is not null ? $" Did you mean 'Gamepad{s}'?" : "") +
                    $" Buttons: {string.Join(", ", InputNames.GamepadButtonNames.Select(n => "Gamepad" + n))}.";
            return false;
        }

        if (InputNames.TryParseKey(text, out var key))
        {
            kind = SimulatedInputKind.Key; code = (int)key; canonical = key.ToString();
            return true;
        }
        var ks = InputNames.SuggestKey(text);
        error = $"unknown input '{text}'." + (ks is not null ? $" Did you mean '{ks}'?" : "") + " " + Help;
        return false;
    }

    private static bool TryParseRange(string text, out FrameRange range, out string? error)
    {
        range = default;
        error = null;
        if (text.Length == 0) { error = "empty frame entry (two commas in a row?)."; return false; }
        var dash = text.IndexOf('-', 1); // index 1: a leading '-' is a negative number, reported below
        var startText = dash < 0 ? text : text[..dash].Trim();
        var endText = dash < 0 ? text : text[(dash + 1)..].Trim();
        if (!TryFrame(startText, out var start)) { error = $"'{startText}' is not a frame number."; return false; }
        if (!TryFrame(endText, out var end)) { error = $"'{endText}' is not a frame number."; return false; }
        if (end < start) { error = $"frame range '{text}' ends before it starts."; return false; }
        range = new FrameRange(start, end);
        return true;

        static bool TryFrame(string s, out long f) =>
            long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out f) && f <= MaxFrame;
    }

    /// <summary>
    /// Updates <paramref name="state"/> for <paramref name="frame"/>: inputs whose range starts are pressed (axes set to
    /// their value), inputs whose range ended are released (axes set to 0). Inputs that did not change are not
    /// touched, so real devices keep working. Call once per frame before the game updates (after device events).
    /// </summary>
    public void Apply(InputState state, long frame)
    {
        ArgumentNullException.ThrowIfNull(state);
        int changedAxes = 0; // bit per GamepadAxis whose entries changed this frame
        foreach (var e in _entries)
        {
            var held = e.IsHeldAt(frame);
            if (held && e.Kind == SimulatedInputKind.MousePosition) state.SetMousePosition(e.Position); // every frame: the real mouse may move
            if (held && e.Kind == SimulatedInputKind.MouseMove) state.AddMouseMove(e.Position);
            if (e.Kind == SimulatedInputKind.Text)
            {
                foreach (var r in e.Ranges)
                    if (frame >= r.Start && frame - r.Start < e.Text.Length) state.AddText(e.Text.Substring((int)(frame - r.Start), 1));
                continue;
            }
            if (held == e.Applied) continue;
            e.Applied = held;
            switch (e.Kind)
            {
                case SimulatedInputKind.Key: state.SetKey((Key)e.Code, held); break;
                case SimulatedInputKind.MouseButton: state.SetMouseButton((MouseButton)e.Code, held); break;
                case SimulatedInputKind.GamepadButton: state.SetGamepadButton(0, (GamepadButton)e.Code, held); break;
                case SimulatedInputKind.GamepadAxis: changedAxes |= 1 << e.Code; break;
            }
        }
        if (changedAxes == 0) return;

        // Several entries may drive one axis (e.g. "GamepadLeftX=-1@0-30; GamepadLeftX=1@20-50"). Resolve each changed axis
        // from ALL entries held now, independent of script order: the most recently started range wins; none held = 0.
        for (int axis = 0; axis < 32; axis++)
        {
            if ((changedAxes & (1 << axis)) == 0) continue;
            float value = 0f;
            long bestStart = long.MinValue;
            foreach (var e in _entries)
            {
                if (e.Kind != SimulatedInputKind.GamepadAxis || e.Code != axis || !e.Applied) continue;
                foreach (var r in e.Ranges)
                    if (r.Contains(frame) && r.Start > bestStart) { bestStart = r.Start; value = e.Value; }
            }
            state.SetGamepadAxis(0, (GamepadAxis)axis, value);
        }
    }

    /// <summary>Forgets what was applied (use before replaying the script on a fresh <see cref="InputState"/>).</summary>
    public void Reset()
    {
        foreach (var e in _entries) e.Applied = false;
    }

    /// <summary>Canonical text form, e.g. "Right@0-90; Space@20-24, 60". Parses back to an equivalent script.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        foreach (var e in _entries)
        {
            if (sb.Length > 0) sb.Append("; ");
            sb.Append(e.Name).Append('@').AppendJoin(", ", e.Ranges);
        }
        return sb.ToString();
    }
}
