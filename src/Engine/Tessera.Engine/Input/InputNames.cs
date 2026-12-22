using Tessera.Serialization;

namespace Tessera.Input;

/// <summary>
/// Case-insensitive lookup of key, mouse button, gamepad button and gamepad axis names as written in
/// Settings/input.json and simulated input scripts, plus "did you mean" suggestions for typos.
/// Only names are accepted (numeric strings such as "5" are rejected even though <see cref="Enum.TryParse{TEnum}(string, out TEnum)"/> would accept them).
/// </summary>
public static class InputNames
{
    private static readonly Dictionary<string, Key> KeyLookup = Build<Key>(exclude: nameof(Key.Unknown));
    private static readonly Dictionary<string, MouseButton> MouseLookup = Build<MouseButton>();
    private static readonly Dictionary<string, GamepadButton> PadButtonLookup = Build<GamepadButton>();
    private static readonly Dictionary<string, GamepadAxis> PadAxisLookup = Build<GamepadAxis>();

    /// <summary>Common names people (and AI agents) use for keys, mapped to the Tessera name. Used for hints only.</summary>
    private static readonly Dictionary<string, string> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Shift"] = "LeftShift", ["LShift"] = "LeftShift", ["ShiftLeft"] = "LeftShift", ["RShift"] = "RightShift", ["ShiftRight"] = "RightShift",
        ["Ctrl"] = "LeftControl", ["Control"] = "LeftControl", ["LCtrl"] = "LeftControl", ["LeftCtrl"] = "LeftControl", ["ControlLeft"] = "LeftControl",
        ["RCtrl"] = "RightControl", ["RightCtrl"] = "RightControl", ["ControlRight"] = "RightControl",
        ["Alt"] = "LeftAlt", ["LAlt"] = "LeftAlt", ["AltLeft"] = "LeftAlt", ["RAlt"] = "RightAlt", ["AltRight"] = "RightAlt",
        ["Return"] = "Enter", ["Esc"] = "Escape", ["Spacebar"] = "Space", ["Del"] = "Delete", ["Ins"] = "Insert",
        ["Back"] = "Backspace", ["PgUp"] = "PageUp", ["PgDn"] = "PageDown", ["PageDn"] = "PageDown",
        ["UpArrow"] = "Up", ["DownArrow"] = "Down", ["LeftArrow"] = "Left", ["RightArrow"] = "Right",
        ["ArrowUp"] = "Up", ["ArrowDown"] = "Down", ["ArrowLeft"] = "Left", ["ArrowRight"] = "Right",
        ["Tilde"] = "GraveAccent", ["Backtick"] = "GraveAccent", ["Grave"] = "GraveAccent", ["Quote"] = "Apostrophe",
        ["Equals"] = "Equal", ["Plus"] = "Equal", ["Dash"] = "Minus", ["Hyphen"] = "Minus", ["Dot"] = "Period", ["BackSlash"] = "Backslash",
        ["0"] = "D0", ["1"] = "D1", ["2"] = "D2", ["3"] = "D3", ["4"] = "D4", ["5"] = "D5", ["6"] = "D6", ["7"] = "D7", ["8"] = "D8", ["9"] = "D9",
        ["Number0"] = "D0", ["Number1"] = "D1", ["Number2"] = "D2", ["Number3"] = "D3", ["Number4"] = "D4",
        ["Number5"] = "D5", ["Number6"] = "D6", ["Number7"] = "D7", ["Number8"] = "D8", ["Number9"] = "D9",
    };

    private static readonly Dictionary<string, string> PadButtonAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LB"] = "LeftBumper", ["RB"] = "RightBumper", ["L1"] = "LeftBumper", ["R1"] = "RightBumper",
        ["Select"] = "Back", ["View"] = "Back", ["Menu"] = "Start", ["Options"] = "Start",
        ["L3"] = "LeftStick", ["R3"] = "RightStick", ["LS"] = "LeftStick", ["RS"] = "RightStick",
        ["Up"] = "DPadUp", ["Down"] = "DPadDown", ["Left"] = "DPadLeft", ["Right"] = "DPadRight",
        ["Cross"] = "A", ["Circle"] = "B", ["Square"] = "X", ["Triangle"] = "Y",
    };

    private static readonly Dictionary<string, string> PadAxisAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LeftStickX"] = "LeftX", ["LeftStickY"] = "LeftY", ["RightStickX"] = "RightX", ["RightStickY"] = "RightY",
        ["LT"] = "LeftTrigger", ["RT"] = "RightTrigger", ["L2"] = "LeftTrigger", ["R2"] = "RightTrigger",
        ["X"] = "LeftX", ["Y"] = "LeftY", ["Horizontal"] = "LeftX", ["Vertical"] = "LeftY",
    };

    /// <summary>All valid key names (excluding Unknown) in enum order.</summary>
    public static IReadOnlyList<string> KeyNames { get; } = Enum.GetNames<Key>().Where(n => n != nameof(Key.Unknown)).ToArray();
    /// <summary>The same names with the ones games use most first, for lists to choose from.</summary>
    public static IReadOnlyList<string> KeyChoices { get; } = new[] { "Space", "Left", "Right", "Up", "Down", "Enter" }.Union(KeyNames).ToArray();
    /// <summary>All valid mouse button names.</summary>
    public static IReadOnlyList<string> MouseButtonNames { get; } = Enum.GetNames<MouseButton>();
    /// <summary>All valid gamepad button names.</summary>
    public static IReadOnlyList<string> GamepadButtonNames { get; } = Enum.GetNames<GamepadButton>();
    /// <summary>All valid gamepad axis names.</summary>
    public static IReadOnlyList<string> GamepadAxisNames { get; } = Enum.GetNames<GamepadAxis>();

    /// <summary>Parses a key name case-insensitively ("space" → <see cref="Key.Space"/>). "Unknown" is rejected.</summary>
    public static bool TryParseKey(string? name, out Key key) => TryGet(KeyLookup, name, out key);
    /// <summary>Parses a mouse button name case-insensitively.</summary>
    public static bool TryParseMouseButton(string? name, out MouseButton button) => TryGet(MouseLookup, name, out button);
    /// <summary>Parses a gamepad button name case-insensitively.</summary>
    public static bool TryParseGamepadButton(string? name, out GamepadButton button) => TryGet(PadButtonLookup, name, out button);
    /// <summary>Parses a gamepad axis name case-insensitively.</summary>
    public static bool TryParseGamepadAxis(string? name, out GamepadAxis axis) => TryGet(PadAxisLookup, name, out axis);

    /// <summary>The closest valid key name for a typo or common alias ("Spcae" → "Space", "Shift" → "LeftShift"), or null.</summary>
    public static string? SuggestKey(string name) => Suggest(name, KeyAliases, KeyNames);
    /// <summary>The closest valid mouse button name, or null.</summary>
    public static string? SuggestMouseButton(string name) => Suggest(name, null, MouseButtonNames);
    /// <summary>The closest valid gamepad button name ("LB" → "LeftBumper"), or null.</summary>
    public static string? SuggestGamepadButton(string name) => Suggest(name, PadButtonAliases, GamepadButtonNames);
    /// <summary>The closest valid gamepad axis name ("LT" → "LeftTrigger"), or null.</summary>
    public static string? SuggestGamepadAxis(string name) => Suggest(name, PadAxisAliases, GamepadAxisNames);

    private static Dictionary<string, T> Build<T>(string? exclude = null) where T : struct, Enum
    {
        var d = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in Enum.GetValues<T>())
        {
            var n = v.ToString();
            if (n != exclude) d[n] = v;
        }
        return d;
    }

    private static bool TryGet<T>(Dictionary<string, T> lookup, string? name, out T value) where T : struct
    {
        if (name is not null && lookup.TryGetValue(name.Trim(), out value)) return true;
        value = default;
        return false;
    }

    private static string? Suggest(string name, Dictionary<string, string>? aliases, IReadOnlyList<string> names)
    {
        name = name.Trim();
        if (name.Length == 0) return null;
        if (aliases is not null && aliases.TryGetValue(name, out var alias)) return alias;
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var n in names)
        {
            var d = Json.Distance(n, name);
            if (d < bestDistance) { bestDistance = d; best = n; }
        }
        // Accept up to 3 edits, but never more than half of the typed name (so "Q" doesn't suggest "A").
        return best is not null && bestDistance <= Math.Min(3, Math.Max(1, name.Length / 2)) ? best : null;
    }
}
