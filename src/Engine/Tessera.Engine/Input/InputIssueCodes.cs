namespace Tessera.Input;

/// <summary>
/// Stable validation codes of the input system (range TS1501-TS1549). Codes never change meaning; new checks get new
/// codes. Generic JSON problems in <c>Settings/input.json</c> (invalid JSON, unknown fields, wrong types, missing or
/// newer formatVersion) use the shared codes in <see cref="Validation.IssueCodes"/> (TS1001-TS1009).
/// </summary>
public static class InputIssueCodes
{
    /// <summary>error: a keyboard key name is not a <see cref="Key"/> name (e.g. "Spcae"). The hint suggests the closest name.</summary>
    public const string UnknownKey = "TS1501";
    /// <summary>error: a mouse button name is not one of Left, Right, Middle.</summary>
    public const string UnknownMouseButton = "TS1502";
    /// <summary>error: a gamepad button name is not a <see cref="GamepadButton"/> name.</summary>
    public const string UnknownGamepadButton = "TS1503";
    /// <summary>error: "gamepadAxis" is not a <see cref="GamepadAxis"/> name (or null).</summary>
    public const string UnknownGamepadAxis = "TS1504";
    /// <summary>error: an action or axis name is empty, too long or contains characters other than letters, digits, '_', '-', '.'.</summary>
    public const string InvalidName = "TS1505";
    /// <summary>error: two actions (or two axes) have names that differ only in letter case. Names are case-insensitive.</summary>
    public const string DuplicateName = "TS1506";
    /// <summary>warning: the same key/button appears twice in one binding list.</summary>
    public const string DuplicateBinding = "TS1507";
    /// <summary>warning: an axis lists the same key as both negative and positive (the key cancels itself out).</summary>
    public const string ConflictingAxisKeys = "TS1508";
    /// <summary>error: "deadZone" is not a number in 0..0.95.</summary>
    public const string DeadZoneOutOfRange = "TS1509";
    /// <summary>warning: an action or axis has no bindings at all, so it can never be triggered.</summary>
    public const string NoBindings = "TS1510";
    /// <summary>error: too many actions/axes or too many bindings in one list; the rest are ignored.</summary>
    public const string TooManyEntries = "TS1511";
    /// <summary>error: Settings/input.json is larger than <see cref="InputMap.MaxFileBytes"/> or cannot be read. Defaults are used.</summary>
    public const string InputFileUnreadable = "TS1512";
    /// <summary>error: a simulated input script (e.g. 'tessera run --input') has invalid syntax.</summary>
    public const string InvalidSimulationScript = "TS1513";
}
