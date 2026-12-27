using System.Numerics;
using Tessera.Debugging;

namespace Tessera.Input;

/// <summary>
/// The <see cref="IInput"/> given to game code at play time: raw device queries come from an <see cref="InputState"/>,
/// named actions and axes from an <see cref="InputMap"/> (Settings/input.json).
/// <list type="bullet">
/// <item>Action held = any of its bindings held. Pressed = a binding went down this frame while no binding of the action
/// was held at the end of the previous frame (pressing Z while Space is already held does not re-trigger "Jump").
/// Released = a binding went up this frame and no binding is held now. A tap within one frame reports pressed and
/// released.</item>
/// <item>Axis = keyboard (-1/0/+1 from negative/positive keys) combined with the gamepad axis: the gamepad value has
/// its dead zone removed and the remainder rescaled to 0..1, then the input with the larger magnitude wins.
/// <c>invert</c> negates the result.</item>
/// <item>Unknown action/axis names return false/0 and log one warning per name (never throw).</item>
/// </list>
/// Allocation free per query (except the first warning for an unknown name).
/// </summary>
public sealed class ActionInput : IInput, ITextInput, IMouseLook
{
    private readonly HashSet<string> _warnedActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _warnedAxes = new(StringComparer.OrdinalIgnoreCase);
    private InputMap _map;
    private long _capturedUntil = -1;

    /// <summary>Combines raw <paramref name="state"/> with the named bindings of <paramref name="map"/>.</summary>
    public ActionInput(InputState state, InputMap map)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        _map = map ?? throw new ArgumentNullException(nameof(map));
    }

    /// <summary>The raw device state (fed by the runtime's input adapter).</summary>
    public InputState State { get; }

    /// <summary>The action/axis map. Can be replaced at run time (e.g. after rebinding); warnings are reset.</summary>
    public InputMap Map
    {
        get => _map;
        set
        {
            _map = value ?? throw new ArgumentNullException(nameof(value));
            _warnedActions.Clear();
            _warnedAxes.Clear();
        }
    }

    /// <summary>
    /// Gamepad used for actions and axes: 0..<see cref="InputState.MaxGamepads"/>-1, or -1 (default) for any connected
    /// gamepad (buttons: any pad; axes: the pad with the largest value).
    /// </summary>
    public int Gamepad { get; set; } = -1;

    // ---- Typing --------------------------------------------------------------------------------------------------

    /// <summary>Escape always reaches the game, so a pause menu still opens.</summary>
    private bool IsCaptured(Key key) => State.FrameIndex <= _capturedUntil && key != Key.Escape;
    /// <inheritdoc/>
    public string TypedText => State.TypedText;
    /// <inheritdoc/>
    public void CaptureKeyboard() => _capturedUntil = State.FrameIndex + 1;
    /// <inheritdoc/>
    public bool IsTextKeyDown(Key key) => State.IsKeyDown(key);
    /// <inheritdoc/>
    public bool WasTextKeyPressed(Key key) => State.WasKeyPressed(key);

    // ---- Raw (delegated) ---------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public bool IsKeyDown(Key key) => !IsCaptured(key) && State.IsKeyDown(key);
    /// <inheritdoc/>
    public bool WasKeyPressed(Key key) => !IsCaptured(key) && State.WasKeyPressed(key);
    /// <inheritdoc/>
    public bool WasKeyReleased(Key key) => !IsCaptured(key) && State.WasKeyReleased(key);
    /// <inheritdoc/>
    public bool IsMouseDown(MouseButton button) => State.IsMouseDown(button);
    /// <inheritdoc/>
    public bool WasMousePressed(MouseButton button) => State.WasMousePressed(button);
    /// <inheritdoc/>
    public bool WasMouseReleased(MouseButton button) => State.WasMouseReleased(button);
    /// <inheritdoc/>
    public Vector2 MousePosition => State.MousePosition;
    /// <inheritdoc/>
    public float MouseScroll => State.MouseScroll;
    /// <inheritdoc/>
    public Vector2 MouseMove => State.MouseMove;
    /// <inheritdoc/>
    public bool IsMouseLocked => State.IsMouseLocked;
    /// <inheritdoc/>
    public void LockMouse(bool locked) => State.LockMouse(locked);
    /// <inheritdoc/>
    public void KeepMouseFree() => State.KeepMouseFree();
    /// <inheritdoc/>
    public bool IsGamepadButtonDown(GamepadButton button, int gamepad = 0) => State.IsGamepadButtonDown(button, gamepad);
    /// <inheritdoc/>
    public float GetGamepadAxis(GamepadAxis axis, int gamepad = 0) => State.GetGamepadAxis(axis, gamepad);

    // ---- Actions -----------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public bool IsActionDown(string action) => FindAction(action) is { } a && AnyDown(a);

    /// <inheritdoc/>
    public bool WasActionPressed(string action) => FindAction(action) is { } a && AnyPressed(a) && !AnyDownLastFrame(a);

    /// <inheritdoc/>
    public bool WasActionReleased(string action) => FindAction(action) is { } a && AnyReleased(a) && !AnyDown(a);

    private InputAction? FindAction(string name)
    {
        if (_map.TryGetAction(name, out var a)) return a;
        name ??= "(null)";
        if (_warnedActions.Add(name))
            Log.Warn("input", $"Unknown input action '{name}' (returns false). Defined actions: {string.Join(", ", _map.Actions.Select(x => x.Name))}. " +
                              $"Add it to {InputMap.FileRelativePath} under \"actions\".");
        return null;
    }

    private bool AnyDown(InputAction a)
    {
        foreach (var k in a.Keys) if (IsKeyDown(k)) return true;
        foreach (var m in a.MouseButtons) if (State.IsMouseDown(m)) return true;
        foreach (var b in a.GamepadButtons) if (PadQuery(b, 0)) return true;
        return false;
    }

    private bool AnyPressed(InputAction a)
    {
        foreach (var k in a.Keys) if (WasKeyPressed(k)) return true;
        foreach (var m in a.MouseButtons) if (State.WasMousePressed(m)) return true;
        foreach (var b in a.GamepadButtons) if (PadQuery(b, 1)) return true;
        return false;
    }

    private bool AnyReleased(InputAction a)
    {
        foreach (var k in a.Keys) if (WasKeyReleased(k)) return true;
        foreach (var m in a.MouseButtons) if (State.WasMouseReleased(m)) return true;
        foreach (var b in a.GamepadButtons) if (PadQuery(b, 2)) return true;
        return false;
    }

    private bool AnyDownLastFrame(InputAction a)
    {
        foreach (var k in a.Keys) if (State.WasKeyDownLastFrame(k)) return true;
        foreach (var m in a.MouseButtons) if (State.WasMouseDownLastFrame(m)) return true;
        foreach (var b in a.GamepadButtons) if (PadQuery(b, 3)) return true;
        return false;
    }

    /// <summary>query: 0 down, 1 pressed, 2 released, 3 down last frame; on the selected pad or any pad.</summary>
    private bool PadQuery(GamepadButton b, int query)
    {
        if (Gamepad >= 0) return PadQuery(b, query, Gamepad);
        for (int p = 0; p < InputState.MaxGamepads; p++)
            if (PadQuery(b, query, p)) return true;
        return false;
    }

    private bool PadQuery(GamepadButton b, int query, int pad) => query switch
    {
        0 => State.IsGamepadButtonDown(b, pad),
        1 => State.WasGamepadButtonPressed(b, pad),
        2 => State.WasGamepadButtonReleased(b, pad),
        _ => State.WasGamepadButtonDownLastFrame(b, pad),
    };

    // ---- Axes --------------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public float GetAxis(string axis)
    {
        if (!_map.TryGetAxis(axis, out var a))
        {
            var name = axis ?? "(null)";
            if (_warnedAxes.Add(name))
                Log.Warn("input", $"Unknown input axis '{name}' (returns 0). Defined axes: {string.Join(", ", _map.Axes.Select(x => x.Name))}. " +
                                  $"Add it to {InputMap.FileRelativePath} under \"axes\".");
            return 0f;
        }

        float keyboard = 0f;
        foreach (var k in a.PositiveKeys) if (IsKeyDown(k)) { keyboard += 1f; break; }
        foreach (var k in a.NegativeKeys) if (IsKeyDown(k)) { keyboard -= 1f; break; }

        float pad = 0f;
        if (a.GamepadAxis is { } ga)
        {
            if (Gamepad >= 0) pad = ApplyDeadZone(State.GetGamepadAxis(ga, Gamepad), a.DeadZone);
            else
                for (int p = 0; p < InputState.MaxGamepads; p++)
                {
                    var v = ApplyDeadZone(State.GetGamepadAxis(ga, p), a.DeadZone);
                    if (MathF.Abs(v) > MathF.Abs(pad)) pad = v;
                }
        }

        var value = MathF.Abs(pad) > MathF.Abs(keyboard) ? pad : keyboard;
        if (a.Invert) value = -value;
        return Math.Clamp(value, -1f, 1f);
    }

    /// <summary>
    /// Removes the dead zone from an analog value and rescales the rest: |v| &lt;= deadZone → 0, otherwise
    /// sign(v)·(|v| − deadZone)/(1 − deadZone). Invalid dead zones are clamped to 0..<see cref="InputMap.MaxDeadZone"/>.
    /// </summary>
    public static float ApplyDeadZone(float value, float deadZone)
    {
        if (!float.IsFinite(value)) return 0f;
        if (!float.IsFinite(deadZone)) deadZone = InputMap.DefaultDeadZone;
        deadZone = Math.Clamp(deadZone, 0f, InputMap.MaxDeadZone);
        var mag = MathF.Abs(value);
        if (mag <= deadZone) return 0f;
        var scaled = Math.Min(1f, (mag - deadZone) / (1f - deadZone));
        return value < 0 ? -scaled : scaled;
    }
}
