using System.Numerics;

namespace Tessera.Input;

/// <summary>
/// Raw keyboard, mouse and gamepad state with per-frame edge detection. A device backend (the runtime's
/// <c>SilkInputAdapter</c>, a <see cref="SimulatedInputScript"/>, or a test) reports changes with <see cref="SetKey"/>,
/// <see cref="SetMouseButton"/>, <see cref="SetGamepadButton"/> etc. while a frame is being collected; game code reads
/// the result through <see cref="IInput"/>; the host calls <see cref="NextFrame"/> after the frame's updates ran.
/// <para>
/// Edge rules: "pressed" is true for the frame in which a button went from up to down, "released" for the frame in
/// which it went from down to up. A press and a release reported in the same frame (a very fast tap) make both
/// <see cref="WasKeyPressed"/> and <see cref="WasKeyReleased"/> true while <see cref="IsKeyDown"/> is false, so the tap
/// is never lost. Repeated "down" reports for a held button (OS key repeat) do not create new presses.
/// </para>
/// <para>
/// Named actions/axes are not handled here: <see cref="IsActionDown"/> etc. always return false/0. Use
/// <see cref="ActionInput"/>, which combines this state with an <see cref="InputMap"/>.
/// </para>
/// Not thread-safe: report changes and read state on the same (game loop) thread. Allocation free after construction.
/// </summary>
public sealed class InputState : IInput, IMouseLook
{
    /// <summary>Number of gamepads tracked (indices 0..MaxGamepads-1). Reports for other indices are ignored.</summary>
    public const int MaxGamepads = 4;

    private static readonly int KeyCount = Enum.GetValues<Key>().Length;
    private static readonly int MouseCount = Enum.GetValues<MouseButton>().Length;
    private static readonly int PadButtonCount = Enum.GetValues<GamepadButton>().Length;
    private static readonly int PadAxisCount = Enum.GetValues<GamepadAxis>().Length;

    private readonly ButtonSet _keys = new(KeyCount);
    private readonly ButtonSet _mouse = new(MouseCount);
    private readonly ButtonSet[] _pads = new ButtonSet[MaxGamepads];
    private readonly float[] _axes = new float[MaxGamepads * PadAxisCount];
    private readonly bool[] _padConnected = new bool[MaxGamepads];
    private readonly System.Text.StringBuilder _typed = new();
    private float _scroll;

    /// <summary>Creates an empty state (nothing held, mouse at 0,0, no gamepads connected).</summary>
    public InputState()
    {
        for (int i = 0; i < MaxGamepads; i++) _pads[i] = new ButtonSet(PadButtonCount);
    }

    /// <summary>Number of times <see cref="NextFrame"/> has been called.</summary>
    public long FrameIndex { get; private set; }

    // ---- Reporting (device backends) ---------------------------------------------------------------------------

    /// <summary>Reports a key going down (<paramref name="down"/> = true) or up. <see cref="Key.Unknown"/> and invalid values are ignored.</summary>
    public void SetKey(Key key, bool down)
    {
        if (key == Key.Unknown) return;
        if (key == Key.Escape && down) _mouseLetGo = true;
        _keys.Set((int)key, down);
    }

    /// <summary>Reports typed characters (after the keyboard layout and Shift). Several in one frame are kept in order.</summary>
    public void AddText(string text)
    {
        if (_typed.Length + text.Length <= 4096) _typed.Append(text);
    }

    /// <summary>Characters typed this frame.</summary>
    public string TypedText => _typed.Length == 0 ? "" : _typed.ToString();

    /// <summary>Reports a mouse button going down or up. Invalid values are ignored.</summary>
    public void SetMouseButton(MouseButton button, bool down) => _mouse.Set((int)button, down);

    /// <summary>Sets the mouse position in window pixels (origin top-left). Non-finite values are ignored.</summary>
    public void SetMousePosition(Vector2 position)
    {
        if (float.IsFinite(position.X) && float.IsFinite(position.Y)) MousePosition = position;
    }

    /// <summary>Adds mouse movement for this frame in pixels (y down). Several reports in one frame are summed.</summary>
    public void AddMouseMove(Vector2 by)
    {
        if (float.IsFinite(by.X) && float.IsFinite(by.Y)) MouseMove += by;
    }

    // ---- holding the pointer

    private bool _wantsMouse, _mouseLetGo, _clickIsForButton;

    /// <inheritdoc/>
    public Vector2 MouseMove { get; private set; }
    /// <inheritdoc/>
    public bool IsMouseLocked => _wantsMouse && !_mouseLetGo;
    /// <inheritdoc/>
    public void LockMouse(bool locked) => (_wantsMouse, _mouseLetGo) = (locked, false);
    /// <inheritdoc/>
    public void KeepMouseFree() => _clickIsForButton = true;

    /// <summary>Adds scroll wheel movement for this frame (positive = up). Several reports in one frame are summed.</summary>
    public void AddScroll(float delta)
    {
        if (float.IsFinite(delta)) _scroll += delta;
    }

    /// <summary>Reports a gamepad button state. Reporting any state marks the gamepad as connected.</summary>
    public void SetGamepadButton(int gamepad, GamepadButton button, bool down)
    {
        if ((uint)gamepad >= MaxGamepads) return;
        _padConnected[gamepad] = true;
        _pads[gamepad].Set((int)button, down);
    }

    /// <summary>
    /// Sets a gamepad axis value. Sticks are clamped to -1..1 (Y positive UP), triggers to 0..1. Non-finite values
    /// become 0. Reporting any state marks the gamepad as connected.
    /// </summary>
    public void SetGamepadAxis(int gamepad, GamepadAxis axis, float value)
    {
        if ((uint)gamepad >= MaxGamepads || (uint)axis >= (uint)PadAxisCount) return;
        _padConnected[gamepad] = true;
        if (!float.IsFinite(value)) value = 0;
        var min = axis is GamepadAxis.LeftTrigger or GamepadAxis.RightTrigger ? 0f : -1f;
        _axes[gamepad * PadAxisCount + (int)axis] = Math.Clamp(value, min, 1f);
    }

    /// <summary>
    /// Marks a gamepad as disconnected: its held buttons are released (reported as "released" this frame) and its axes
    /// return to 0.
    /// </summary>
    public void DisconnectGamepad(int gamepad)
    {
        if ((uint)gamepad >= MaxGamepads) return;
        _padConnected[gamepad] = false;
        _pads[gamepad].ReleaseAll();
        Array.Clear(_axes, gamepad * PadAxisCount, PadAxisCount);
    }

    /// <summary>True when the gamepad has reported state and was not disconnected since.</summary>
    public bool IsGamepadConnected(int gamepad) => (uint)gamepad < MaxGamepads && _padConnected[gamepad];

    /// <summary>
    /// Releases every held key, mouse button and gamepad button (they report "released" this frame) and zeroes the
    /// gamepad axes. Call when the window loses focus so keys don't stay stuck.
    /// </summary>
    public void ReleaseAll()
    {
        _keys.ReleaseAll();
        _mouse.ReleaseAll();
        for (int i = 0; i < MaxGamepads; i++) _pads[i].ReleaseAll();
        Array.Clear(_axes);
    }

    /// <summary>
    /// Ends the current frame: clears the pressed/released flags and the scroll delta and remembers what is held now
    /// (for <see cref="WasKeyDownLastFrame"/>). Call once per frame after all game updates ran.
    /// </summary>
    public void NextFrame()
    {
        if (WasMousePressed(MouseButton.Left) && !_clickIsForButton) _mouseLetGo = false;
        _clickIsForButton = false;
        MouseMove = Vector2.Zero;
        _keys.NextFrame();
        _mouse.NextFrame();
        for (int i = 0; i < MaxGamepads; i++) _pads[i].NextFrame();
        _scroll = 0;
        _typed.Clear();
        FrameIndex++;
    }

    // ---- IInput (raw half) ------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public bool IsKeyDown(Key key) => _keys.Down((int)key);
    /// <inheritdoc/>
    public bool WasKeyPressed(Key key) => _keys.Pressed((int)key);
    /// <inheritdoc/>
    public bool WasKeyReleased(Key key) => _keys.Released((int)key);
    /// <summary>True when the key was held at the end of the previous frame.</summary>
    public bool WasKeyDownLastFrame(Key key) => _keys.DownAtStart((int)key);

    /// <inheritdoc/>
    public bool IsMouseDown(MouseButton button) => _mouse.Down((int)button);
    /// <inheritdoc/>
    public bool WasMousePressed(MouseButton button) => _mouse.Pressed((int)button);
    /// <inheritdoc/>
    public bool WasMouseReleased(MouseButton button) => _mouse.Released((int)button);
    /// <summary>True when the mouse button was held at the end of the previous frame.</summary>
    public bool WasMouseDownLastFrame(MouseButton button) => _mouse.DownAtStart((int)button);

    /// <inheritdoc/>
    public Vector2 MousePosition { get; private set; }
    /// <inheritdoc/>
    public float MouseScroll => _scroll;

    /// <inheritdoc/>
    public bool IsGamepadButtonDown(GamepadButton button, int gamepad = 0) => (uint)gamepad < MaxGamepads && _pads[gamepad].Down((int)button);
    /// <summary>True during the frame the gamepad button went down.</summary>
    public bool WasGamepadButtonPressed(GamepadButton button, int gamepad = 0) => (uint)gamepad < MaxGamepads && _pads[gamepad].Pressed((int)button);
    /// <summary>True during the frame the gamepad button went up.</summary>
    public bool WasGamepadButtonReleased(GamepadButton button, int gamepad = 0) => (uint)gamepad < MaxGamepads && _pads[gamepad].Released((int)button);
    /// <summary>True when the gamepad button was held at the end of the previous frame.</summary>
    public bool WasGamepadButtonDownLastFrame(GamepadButton button, int gamepad = 0) => (uint)gamepad < MaxGamepads && _pads[gamepad].DownAtStart((int)button);

    /// <inheritdoc/>
    public float GetGamepadAxis(GamepadAxis axis, int gamepad = 0) =>
        (uint)gamepad < MaxGamepads && (uint)axis < (uint)PadAxisCount ? _axes[gamepad * PadAxisCount + (int)axis] : 0f;

    /// <summary>Always false: InputState has no action map. Use <see cref="ActionInput"/>.</summary>
    public bool IsActionDown(string action) => false;
    /// <summary>Always false: InputState has no action map. Use <see cref="ActionInput"/>.</summary>
    public bool WasActionPressed(string action) => false;
    /// <summary>Always false: InputState has no action map. Use <see cref="ActionInput"/>.</summary>
    public bool WasActionReleased(string action) => false;
    /// <summary>Always 0: InputState has no action map. Use <see cref="ActionInput"/>.</summary>
    public float GetAxis(string axis) => 0f;

    /// <summary>Down/pressed/released flags for a fixed set of buttons, indexed by enum value.</summary>
    private sealed class ButtonSet(int count)
    {
        private readonly bool[] _down = new bool[count];
        private readonly bool[] _downAtStart = new bool[count];
        private readonly bool[] _pressed = new bool[count];
        private readonly bool[] _released = new bool[count];

        public void Set(int i, bool down)
        {
            if ((uint)i >= (uint)_down.Length || _down[i] == down) return;
            _down[i] = down;
            if (down) _pressed[i] = true; else _released[i] = true;
        }

        public void ReleaseAll()
        {
            for (int i = 0; i < _down.Length; i++) Set(i, false);
        }

        public void NextFrame()
        {
            Array.Clear(_pressed);
            Array.Clear(_released);
            Array.Copy(_down, _downAtStart, _down.Length);
        }

        public bool Down(int i) => (uint)i < (uint)_down.Length && _down[i];
        public bool DownAtStart(int i) => (uint)i < (uint)_down.Length && _downAtStart[i];
        public bool Pressed(int i) => (uint)i < (uint)_down.Length && _pressed[i];
        public bool Released(int i) => (uint)i < (uint)_down.Length && _released[i];
    }
}
