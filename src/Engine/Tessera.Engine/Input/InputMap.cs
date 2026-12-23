using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Input;

/// <summary>A named digital action ("Jump") and the keys/buttons that trigger it. Any binding held = action held.</summary>
public sealed class InputAction
{
    /// <summary>Creates an action. The name must match <see cref="Ids.Pattern"/> (letters, digits, '_', '-', '.').</summary>
    public InputAction(string name) => Name = name;

    /// <summary>Action name, case-insensitive (e.g. "Jump").</summary>
    public string Name { get; }
    /// <summary>Keyboard keys that trigger the action.</summary>
    public List<Key> Keys { get; } = [];
    /// <summary>Mouse buttons that trigger the action.</summary>
    public List<MouseButton> MouseButtons { get; } = [];
    /// <summary>Gamepad buttons that trigger the action (on the gamepad selected by <see cref="ActionInput.Gamepad"/>).</summary>
    public List<GamepadButton> GamepadButtons { get; } = [];
    /// <summary>What the file has that could not be read. Saving puts it back.</summary>
    internal KeptJson? Kept { get; set; }

    /// <summary>True when the action has at least one binding.</summary>
    public bool HasBindings => Keys.Count + MouseButtons.Count + GamepadButtons.Count > 0;
}

/// <summary>
/// A named analog axis ("MoveX") in -1..1: negative keys give -1, positive keys +1, combined with an optional gamepad
/// axis (the input with the larger magnitude wins).
/// </summary>
public sealed class InputAxis
{
    /// <summary>Creates an axis. The name must match <see cref="Ids.Pattern"/>.</summary>
    public InputAxis(string name) => Name = name;

    /// <summary>Axis name, case-insensitive (e.g. "MoveX").</summary>
    public string Name { get; }
    /// <summary>Keys that push the axis to -1.</summary>
    public List<Key> NegativeKeys { get; } = [];
    /// <summary>Keys that push the axis to +1.</summary>
    public List<Key> PositiveKeys { get; } = [];
    /// <summary>What the file has that could not be read. Saving puts it back.</summary>
    internal KeptJson? Kept { get; set; }
    /// <summary>Optional gamepad axis (stick Y is positive UP).</summary>
    public GamepadAxis? GamepadAxis { get; set; }
    /// <summary>Gamepad values with a magnitude below this are 0; the rest is rescaled to 0..1. Range 0..<see cref="InputMap.MaxDeadZone"/>.</summary>
    public float DeadZone { get; set; } = InputMap.DefaultDeadZone;
    /// <summary>Negates the final axis value.</summary>
    public bool Invert { get; set; }

    /// <summary>True when the axis has at least one binding.</summary>
    public bool HasBindings => NegativeKeys.Count + PositiveKeys.Count > 0 || GamepadAxis is not null;
}

/// <summary>
/// Named input actions and axes of a project, stored in <c>Settings/input.json</c>:
/// <code>
/// { "formatVersion": 1,
///   "actions": { "Jump": { "keys": ["Space", "Z"], "mouseButtons": [], "gamepadButtons": ["A"] } },
///   "axes": { "MoveX": { "negativeKeys": ["A", "Left"], "positiveKeys": ["D", "Right"], "gamepadAxis": "LeftX",
///                        "deadZone": 0.2, "invert": false } } }
/// </code>
/// Names are case-insensitive. A project without the file uses <see cref="CreateDefault"/>. Loading never throws:
/// problems are reported to an <see cref="IssueList"/> and the valid parts are kept.
/// </summary>
public sealed partial class InputMap
{
    /// <summary>Current on-disk format version.</summary>
    public const int FormatVersion = 1;
    /// <summary>Project-relative path of the input settings file.</summary>
    public const string FileRelativePath = "Settings/input.json";
    /// <summary>Largest accepted input.json (untrusted input protection).</summary>
    public const long MaxFileBytes = 1024 * 1024;
    /// <summary>Maximum number of actions and of axes.</summary>
    public const int MaxEntries = 256;
    /// <summary>Maximum number of bindings in one list (e.g. an action's "keys").</summary>
    public const int MaxBindingsPerList = 32;
    /// <summary>Default gamepad dead zone.</summary>
    public const float DefaultDeadZone = 0.2f;
    /// <summary>Largest allowed dead zone (1 would make the axis unusable).</summary>
    public const float MaxDeadZone = 0.95f;

    private static readonly string[] RootKeys = ["formatVersion", "actions", "axes"];
    private static readonly string[] ActionKeys = ["keys", "mouseButtons", "gamepadButtons"];
    private static readonly string[] AxisKeys = ["negativeKeys", "positiveKeys", "gamepadAxis", "deadZone", "invert"];

    private readonly Dictionary<string, InputAction> _actions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InputAxis> _axes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>All actions (unordered; <see cref="Serialize"/> sorts by name).</summary>
    public IReadOnlyCollection<InputAction> Actions => _actions.Values;
    /// <summary>All axes (unordered; <see cref="Serialize"/> sorts by name).</summary>
    public IReadOnlyCollection<InputAxis> Axes => _axes.Values;

    /// <summary>Incremented on every change (lets consumers cache derived data).</summary>
    public int Version { get; private set; }

    /// <summary>Finds an action by name (case-insensitive). Allocation free.</summary>
    public bool TryGetAction(string? name, out InputAction action)
    {
        if (name is not null && _actions.TryGetValue(name, out var a)) { action = a; return true; }
        action = null!;
        return false;
    }

    /// <summary>Finds an axis by name (case-insensitive). Allocation free.</summary>
    public bool TryGetAxis(string? name, out InputAxis axis)
    {
        if (name is not null && _axes.TryGetValue(name, out var a)) { axis = a; return true; }
        axis = null!;
        return false;
    }

    /// <summary>Adds or replaces an action. Throws <see cref="ArgumentException"/> for an invalid name.</summary>
    public InputAction SetAction(InputAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!Ids.IsValid(action.Name)) throw new ArgumentException($"'{action.Name}' is not a valid action name. Use 1-64 letters, digits, '_', '-' or '.'.");
        _actions[action.Name] = action;
        Version++;
        return action;
    }

    /// <summary>Adds or replaces an axis. Throws <see cref="ArgumentException"/> for an invalid name or dead zone.</summary>
    public InputAxis SetAxis(InputAxis axis)
    {
        ArgumentNullException.ThrowIfNull(axis);
        if (!Ids.IsValid(axis.Name)) throw new ArgumentException($"'{axis.Name}' is not a valid axis name. Use 1-64 letters, digits, '_', '-' or '.'.");
        if (!(axis.DeadZone >= 0 && axis.DeadZone <= MaxDeadZone)) throw new ArgumentException($"Dead zone {axis.DeadZone} is outside 0..{MaxDeadZone}.");
        _axes[axis.Name] = axis;
        Version++;
        return axis;
    }

    /// <summary>Removes an action. Returns false when it did not exist.</summary>
    public bool RemoveAction(string name) { var r = _actions.Remove(name); if (r) Version++; return r; }
    /// <summary>Removes an axis. Returns false when it did not exist.</summary>
    public bool RemoveAxis(string name) { var r = _axes.Remove(name); if (r) Version++; return r; }

    // ---- Defaults ------------------------------------------------------------------------------------------------

    /// <summary>
    /// The map used when a project has no Settings/input.json and written into new projects:
    /// axes MoveX (A/Left − D/Right +, LeftX), MoveY (S/Down −, W/Up +, LeftY); actions Jump (Space, Z, pad A),
    /// Fire (J, X, left mouse, pad X), Dash (LeftShift, K, pad B), Interact (E, pad Y), Pause (Escape, P, pad Start).
    /// </summary>
    public static InputMap CreateDefault()
    {
        var m = new InputMap();
        var moveX = new InputAxis("MoveX") { GamepadAxis = Input.GamepadAxis.LeftX };
        moveX.NegativeKeys.AddRange([Key.A, Key.Left]);
        moveX.PositiveKeys.AddRange([Key.D, Key.Right]);
        m.SetAxis(moveX);
        var moveY = new InputAxis("MoveY") { GamepadAxis = Input.GamepadAxis.LeftY };
        moveY.NegativeKeys.AddRange([Key.S, Key.Down]);
        moveY.PositiveKeys.AddRange([Key.W, Key.Up]);
        m.SetAxis(moveY);

        m.SetAction(Action("Jump", [Key.Space, Key.Z], [], [GamepadButton.A]));
        m.SetAction(Action("Fire", [Key.J, Key.X], [MouseButton.Left], [GamepadButton.X]));
        m.SetAction(Action("Dash", [Key.LeftShift, Key.K], [], [GamepadButton.B]));
        m.SetAction(Action("Interact", [Key.E], [], [GamepadButton.Y]));
        m.SetAction(Action("Pause", [Key.Escape, Key.P], [], [GamepadButton.Start]));
        return m;

        static InputAction Action(string name, Key[] keys, MouseButton[] mouse, GamepadButton[] pad)
        {
            var a = new InputAction(name);
            a.Keys.AddRange(keys);
            a.MouseButtons.AddRange(mouse);
            a.GamepadButtons.AddRange(pad);
            return a;
        }
    }

    // ---- Serialization -------------------------------------------------------------------------------------------

    /// <summary>
    /// Serializes to input.json text: stable key order, actions and axes sorted by name (ordinal), binding lists in
    /// their stored order, LF line endings and a trailing newline. Identical maps give identical text.
    /// </summary>
    public string Serialize()
    {
        var actions = new JsonObject();
        foreach (var a in _actions.Values.OrderBy(a => a.Name, StringComparer.Ordinal))
        {
            var json = ActionJson(a);
            a.Kept?.WriteTo(json);
            actions[a.Name] = json;
        }
        _keptActions?.WriteTo(actions);
        var axes = new JsonObject();
        foreach (var x in _axes.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            var json = AxisJson(x);
            x.Kept?.WriteTo(json);
            axes[x.Name] = json;
        }
        _keptAxes?.WriteTo(axes);
        var root = new JsonObject { ["formatVersion"] = FormatVersion, ["actions"] = actions, ["axes"] = axes };
        _kept?.WriteTo(root);
        // Binding lists are short name lists: keep each on one line (["Space", "Z"]) for readable diffs.
        return CompactNameArrays().Replace(Json.Format(root),
            m => "[" + string.Join(", ", m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries)) + "]");
    }

    private static JsonObject ActionJson(InputAction a) => new()
    {
        ["keys"] = NameArray(a.Keys),
        ["mouseButtons"] = NameArray(a.MouseButtons),
        ["gamepadButtons"] = NameArray(a.GamepadButtons),
    };

    private static JsonObject AxisJson(InputAxis x) => new()
    {
        ["negativeKeys"] = NameArray(x.NegativeKeys),
        ["positiveKeys"] = NameArray(x.PositiveKeys),
        ["gamepadAxis"] = x.GamepadAxis?.ToString(),
        ["deadZone"] = Json.R(x.DeadZone),
        ["invert"] = x.Invert,
    };

    private static JsonArray NameArray<T>(List<T> list) where T : struct, Enum
    {
        var arr = new JsonArray();
        foreach (var v in list) arr.Add(v.ToString());
        return arr;
    }

    /// <summary>What the file has that could not be read: in the file itself, and actions and axes that had to be skipped.</summary>
    private KeptJson? _kept, _keptActions, _keptAxes;

    /// <summary>
    /// Takes over what could not be read from the controls these replace, so saving these doesn't lose it.
    /// </summary>
    /// <param name="oldAction">The name an action had before, or null when it is new.</param>
    /// <param name="oldAxis">The same for an axis.</param>
    public InputMap Replacing(InputMap old, Func<string, string?> oldAction, Func<string, string?> oldAxis)
    {
        (_kept, _keptActions, _keptAxes) = (old._kept, old._keptActions, old._keptAxes);
        foreach (var a in _actions.Values) a.Kept = oldAction(a.Name) is { } was ? old._actions.GetValueOrDefault(was)?.Kept : null;
        foreach (var x in _axes.Values) x.Kept = oldAxis(x.Name) is { } was ? old._axes.GetValueOrDefault(was)?.Kept : null;
        return this;
    }

    [GeneratedRegex("\\[\\s*(\"[A-Za-z0-9]+\"(?:\\s*,\\s*\"[A-Za-z0-9]+\")*)\\s*\\]")]
    private static partial Regex CompactNameArrays();

    /// <summary>
    /// Parses input.json text. Never throws. Returns null only when the text is not usable at all (invalid JSON, not an
    /// object, or a newer formatVersion); otherwise returns a map with every valid action/axis and reports each
    /// problem (unknown names with "did you mean" hints, unknown fields, wrong types, duplicates) with its JSON path.
    /// Issues use <see cref="IssueList.CurrentFile"/> as their file.
    /// </summary>
    public static InputMap? Deserialize(string text, IssueList issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var root = Json.ParseObject(text ?? "", issues);
        if (root is null) return null;
        int first = issues.Items.Count;
        Json.CheckUnknownKeys(root, RootKeys, "", issues, "input settings");

        if (!root.TryGetPropertyValue("formatVersion", out var fv) || fv is null)
            issues.Warning(IssueCodes.MissingFormatVersion, "\"formatVersion\" is missing; assuming 1.", "formatVersion", "Add \"formatVersion\": 1.");
        else if (!Json.TryNumber(fv, out var v) || v != Math.Floor(v))
            issues.Error(IssueCodes.WrongType, $"\"formatVersion\" must be a whole number, but got {Json.Describe(fv)}.", "formatVersion", "Use \"formatVersion\": 1.");
        else if (v > FormatVersion)
        {
            issues.Error(IssueCodes.NewerFormat, $"The controls were saved by a newer version of {EngineInfo.ProductName}. input.json has formatVersion {v}; this version reads up to {FormatVersion}.", "formatVersion",
                "Update the engine, or rewrite the file in format 1 (see docs/schemas/input.schema.json).");
            return null;
        }
        else if (v < 1)
            issues.Error(IssueCodes.InvalidValue, $"\"formatVersion\" {v} is invalid.", "formatVersion", "Use \"formatVersion\": 1.");

        var map = new InputMap();
        if (ReadSection(root, "actions", issues) is { } actions)
        {
            int count = 0;
            foreach (var (name, node) in actions)
            {
                var path = Json.JoinKey("actions", name);
                if (!CheckName(name, path, "action", map._actions.ContainsKey(name), issues))
                {
                    (map._keptActions ??= new()).Keep(name, node, null);
                    continue;
                }
                if (++count > MaxEntries)
                {
                    (map._keptActions ??= new()).Keep(name, node, null);
                    if (count > MaxEntries + 1) continue;
                    issues.Error(InputIssueCodes.TooManyEntries, $"More than {MaxEntries} actions; '{name}' and the rest are ignored.", path, "Remove unused actions.");
                    continue;
                }
                if (node is not JsonObject obj)
                {
                    issues.Error(IssueCodes.WrongType, $"Action '{name}' must be an object, but got {Json.Describe(node)}.", path,
                        $"Use \"{name}\": {{ \"keys\": [\"Space\"], \"mouseButtons\": [], \"gamepadButtons\": [\"A\"] }}.");
                    (map._keptActions ??= new()).Keep(name, node, null);
                    continue;
                }
                int before = issues.Items.Count;
                Json.CheckUnknownKeys(obj, ActionKeys, path, issues, $"action '{name}'");
                var action = new InputAction(name);
                ReadList(obj, "keys", path, issues, action.Keys, InputNames.TryParseKey, KeyProblem);
                ReadList(obj, "mouseButtons", path, issues, action.MouseButtons, InputNames.TryParseMouseButton, MouseProblem);
                ReadList(obj, "gamepadButtons", path, issues, action.GamepadButtons, InputNames.TryParseGamepadButton, PadButtonProblem);
                if (!action.HasBindings)
                    issues.Warning(InputIssueCodes.NoBindings, $"Action '{name}' has no bindings, so it can never be pressed.", path,
                        "Add at least one entry to \"keys\", \"mouseButtons\" or \"gamepadButtons\".");
                action.Kept = KeptJson.Collect(obj, path, ActionKeys, [], issues, before, () => ActionJson(action));
                map._actions[name] = action;
            }
        }

        if (ReadSection(root, "axes", issues) is { } axes)
        {
            int count = 0;
            foreach (var (name, node) in axes)
            {
                var path = Json.JoinKey("axes", name);
                if (!CheckName(name, path, "axis", map._axes.ContainsKey(name), issues))
                {
                    (map._keptAxes ??= new()).Keep(name, node, null);
                    continue;
                }
                if (++count > MaxEntries)
                {
                    (map._keptAxes ??= new()).Keep(name, node, null);
                    if (count > MaxEntries + 1) continue;
                    issues.Error(InputIssueCodes.TooManyEntries, $"More than {MaxEntries} axes; '{name}' and the rest are ignored.", path, "Remove unused axes.");
                    continue;
                }
                if (node is not JsonObject obj)
                {
                    issues.Error(IssueCodes.WrongType, $"Axis '{name}' must be an object, but got {Json.Describe(node)}.", path,
                        $"Use \"{name}\": {{ \"negativeKeys\": [\"A\"], \"positiveKeys\": [\"D\"], \"gamepadAxis\": \"LeftX\" }}.");
                    (map._keptAxes ??= new()).Keep(name, node, null);
                    continue;
                }
                int before = issues.Items.Count;
                Json.CheckUnknownKeys(obj, AxisKeys, path, issues, $"axis '{name}'");
                var axis = new InputAxis(name);
                ReadList(obj, "negativeKeys", path, issues, axis.NegativeKeys, InputNames.TryParseKey, KeyProblem);
                ReadList(obj, "positiveKeys", path, issues, axis.PositiveKeys, InputNames.TryParseKey, KeyProblem);
                foreach (var k in axis.NegativeKeys)
                    if (axis.PositiveKeys.Contains(k))
                        issues.Warning(InputIssueCodes.ConflictingAxisKeys, $"Key '{k}' is in both \"negativeKeys\" and \"positiveKeys\" of axis '{name}', so it cancels itself out.",
                            path, $"Remove '{k}' from one of the two lists.");

                if (obj.TryGetPropertyValue("gamepadAxis", out var ga) && ga is not null)
                {
                    var gaPath = path + ".gamepadAxis";
                    if (ga is not JsonValue gv || !gv.TryGetValue<string>(out var gs))
                        issues.Error(IssueCodes.WrongType, $"\"gamepadAxis\" must be a string or null, but got {Json.Describe(ga)}.", gaPath,
                            $"Use one of: {string.Join(", ", InputNames.GamepadAxisNames)}.");
                    else if (InputNames.TryParseGamepadAxis(gs, out var parsed)) axis.GamepadAxis = parsed;
                    else
                    {
                        var (msg, hint) = PadAxisProblem(gs);
                        issues.Error(InputIssueCodes.UnknownGamepadAxis, msg, gaPath, hint);
                    }
                }

                if (obj.TryGetPropertyValue("deadZone", out var dz) && dz is not null)
                {
                    if (!Json.TryNumber(dz, out var d))
                        issues.Error(IssueCodes.WrongType, $"\"deadZone\" must be a number, but got {Json.Describe(dz)}.", path + ".deadZone",
                            $"Use a number between 0 and {MaxDeadZone}, e.g. 0.2.");
                    else if (d < 0 || d > MaxDeadZone)
                        issues.Error(InputIssueCodes.DeadZoneOutOfRange, $"\"deadZone\" is {d}, outside 0..{MaxDeadZone}. Using {DefaultDeadZone}.", path + ".deadZone",
                            $"Use a number between 0 and {MaxDeadZone}, e.g. 0.2.");
                    else axis.DeadZone = (float)d;
                }
                if (obj.TryGetPropertyValue("invert", out var inv) && inv is not null)
                {
                    if (inv is JsonValue iv && iv.TryGetValue<bool>(out var b)) axis.Invert = b;
                    else issues.Error(IssueCodes.WrongType, $"\"invert\" must be true or false, but got {Json.Describe(inv)}.", path + ".invert",
                        "Use \"invert\": true or \"invert\": false.");
                }
                if (!axis.HasBindings)
                    issues.Warning(InputIssueCodes.NoBindings, $"Axis '{name}' has no bindings, so it is always 0.", path,
                        "Add keys to \"negativeKeys\"/\"positiveKeys\" or set \"gamepadAxis\".");
                axis.Kept = KeptJson.Collect(obj, path, AxisKeys, [], issues, before, () => AxisJson(axis));
                map._axes[name] = axis;
            }
        }
        map._kept = KeptJson.Collect(root, "", RootKeys, ["actions", "axes"], issues, first,
            () => new JsonObject { ["actions"] = new JsonObject(), ["axes"] = new JsonObject() }, except: ["formatVersion"]);
        return map;
    }

    private static JsonObject? ReadSection(JsonObject root, string key, IssueList issues)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return null;
        if (node is JsonObject obj) return obj;
        issues.Error(IssueCodes.WrongType, $"\"{key}\" must be an object mapping names to definitions, but got {Json.Describe(node)}.", key,
            key == "actions" ? "Use \"actions\": { \"Jump\": { \"keys\": [\"Space\"] } }." : "Use \"axes\": { \"MoveX\": { \"negativeKeys\": [\"A\"], \"positiveKeys\": [\"D\"] } }.");
        return null;
    }

    private static bool CheckName(string name, string path, string what, bool duplicate, IssueList issues)
    {
        if (!Ids.IsValid(name))
        {
            issues.Error(InputIssueCodes.InvalidName, $"'{name}' is not a valid {what} name.", path,
                "Use 1-64 letters, digits, '_', '-' or '.', e.g. \"Jump\" or \"MoveX\".");
            return false;
        }
        if (duplicate)
        {
            issues.Error(InputIssueCodes.DuplicateName, $"The {what} '{name}' is defined twice (names are case-insensitive). The second definition is ignored.", path,
                $"Rename or remove one of the two {what} definitions.");
            return false;
        }
        return true;
    }

    private delegate bool NameParser<T>(string? name, out T value);

    private static void ReadList<T>(JsonObject obj, string key, string path, IssueList issues, List<T> target, NameParser<T> parse,
        Func<string, (string Code, string Message, string Hint)> problem) where T : struct, Enum
    {
        var listPath = path + "." + key;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return;
        if (node is not JsonArray arr)
        {
            issues.Error(IssueCodes.WrongType, $"\"{key}\" must be an array of names, but got {Json.Describe(node)}.", listPath,
                $"Use \"{key}\": [ ... ] (an empty list [] is fine).");
            return;
        }
        for (int i = 0; i < arr.Count; i++)
        {
            var itemPath = $"{listPath}[{i}]";
            if (i >= MaxBindingsPerList)
            {
                issues.Error(InputIssueCodes.TooManyEntries, $"\"{key}\" has {arr.Count} entries; only the first {MaxBindingsPerList} are used.", itemPath,
                    "Remove extra bindings.");
                break;
            }
            if (arr[i] is not JsonValue v || !v.TryGetValue<string>(out var s))
            {
                issues.Error(IssueCodes.WrongType, $"Entries of \"{key}\" must be name strings, but got {Json.Describe(arr[i])}.", itemPath,
                    "Write the name in quotes, e.g. \"Space\".");
                continue;
            }
            if (!parse(s, out var value))
            {
                var (code, message, hint) = problem(s);
                issues.Error(code, message, itemPath, hint);
                continue;
            }
            if (target.Contains(value))
            {
                issues.Warning(InputIssueCodes.DuplicateBinding, $"'{value}' is listed twice in \"{key}\".", itemPath, "Remove the duplicate entry.");
                continue;
            }
            target.Add(value);
        }
    }

    private static string DidYouMean(string? suggestion, string fallback) =>
        suggestion is not null ? $"Did you mean \"{suggestion}\"? {fallback}" : fallback;

    private static (string, string, string) KeyProblem(string s) =>
        (InputIssueCodes.UnknownKey, $"Unknown key name \"{s}\".",
            DidYouMean(InputNames.SuggestKey(s), "Key names: A-Z, D0-D9, F1-F12, Space, Enter, Escape, Tab, Left/Right/Up/Down, LeftShift, LeftControl, LeftAlt, ... (full list in docs/ai/INPUT.md)."));

    private static (string, string, string) MouseProblem(string s) =>
        (InputIssueCodes.UnknownMouseButton, $"Unknown mouse button \"{s}\".",
            DidYouMean(InputNames.SuggestMouseButton(s), $"Use one of: {string.Join(", ", InputNames.MouseButtonNames)}."));

    private static (string, string, string) PadButtonProblem(string s) =>
        (InputIssueCodes.UnknownGamepadButton, $"Unknown gamepad button \"{s}\".",
            DidYouMean(InputNames.SuggestGamepadButton(s), $"Use one of: {string.Join(", ", InputNames.GamepadButtonNames)}."));

    private static (string, string) PadAxisProblem(string s) =>
        ($"Unknown gamepad axis \"{s}\".",
            DidYouMean(InputNames.SuggestGamepadAxis(s), $"Use one of: {string.Join(", ", InputNames.GamepadAxisNames)}, or null."));

    // ---- Project files -------------------------------------------------------------------------------------------

    /// <summary>
    /// Loads <see cref="FileRelativePath"/> from a project. Never throws. Returns <see cref="CreateDefault"/> when the
    /// file does not exist, cannot be read, is too large, is not valid JSON or uses a newer format (problems are
    /// reported to <paramref name="issues"/>); otherwise the parsed map with its valid entries.
    /// </summary>
    public static InputMap LoadForProject(string projectRoot, IssueList issues) => LoadForProject(projectRoot, issues, out _);

    /// <param name="unreadable">The project has the file, but nothing in it could be used, so saving would replace it.</param>
    public static InputMap LoadForProject(string projectRoot, IssueList issues, out bool unreadable)
    {
        ArgumentNullException.ThrowIfNull(issues);
        unreadable = TryReadProjectFile(projectRoot, issues, out var map) && map is null;
        return map ?? CreateDefault();
    }

    /// <summary>
    /// Validates <see cref="FileRelativePath"/> if the project has one (a missing file is fine: defaults are used).
    /// Read-only: never writes anything. Issues carry the file path "Settings/input.json".
    /// </summary>
    public static void ValidateProject(string projectRoot, IssueList issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        TryReadProjectFile(projectRoot, issues, out _);
    }

    /// <summary>
    /// Writes this map to the project's <see cref="FileRelativePath"/> (atomic write, previous version backed up to
    /// <paramref name="backupDirectory"/> when given). Returns false when the file already had identical content.
    /// </summary>
    public bool SaveForProject(string projectRoot, string? backupDirectory = null)
    {
        var full = ProjectPaths.ResolveInside(projectRoot, FileRelativePath)
                   ?? throw new ArgumentException($"Cannot resolve {FileRelativePath} inside '{projectRoot}'.");
        return SafeFile.WriteAllText(full, Serialize(), backupDirectory);
    }

    /// <summary>Returns false when the file does not exist. <paramref name="map"/> is null when it exists but is unusable.</summary>
    private static bool TryReadProjectFile(string projectRoot, IssueList issues, out InputMap? map)
    {
        map = null;
        var previousFile = issues.CurrentFile;
        issues.CurrentFile = FileRelativePath;
        try
        {
            var full = string.IsNullOrWhiteSpace(projectRoot) ? null : ProjectPaths.ResolveInside(projectRoot, FileRelativePath);
            if (full is null || !File.Exists(full)) return false;
            string text;
            try
            {
                var info = new FileInfo(full);
                var settingsDir = info.Directory;
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || (settingsDir is not null && (settingsDir.Attributes & FileAttributes.ReparsePoint) != 0))
                {
                    issues.Error(IssueCodes.PathOutsideProject, "input.json (or its Settings/ folder) is a symbolic link or junction, so it is ignored. Default input bindings are used.",
                        hint: "Replace the link with a real Settings/input.json file inside the project.");
                    return true;
                }
                var length = info.Length;
                if (length > MaxFileBytes)
                {
                    issues.Error(InputIssueCodes.InputFileUnreadable, $"input.json is {length} bytes, larger than the {MaxFileBytes} byte limit. Default input bindings are used.",
                        hint: "Remove unneeded content; an input map is normally a few kilobytes.");
                    return true;
                }
                text = File.ReadAllText(full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Error(InputIssueCodes.InputFileUnreadable, $"input.json cannot be read: {ex.Message} Default input bindings are used.",
                    hint: "Check that the file is not locked and that you have permission to read it.");
                return true;
            }
            map = Deserialize(text, issues);
            return true;
        }
        finally
        {
            issues.CurrentFile = previousFile;
        }
    }
}
