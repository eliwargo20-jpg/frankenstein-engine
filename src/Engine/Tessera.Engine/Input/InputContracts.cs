using System.Numerics;

namespace Tessera.Input;

/// <summary>Keyboard keys. Names are used verbatim in Settings/input.json bindings (e.g. "Space", "A", "Left").</summary>
public enum Key
{
    Unknown = 0,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Space, Enter, Escape, Tab, Backspace, Delete, Insert, Home, End, PageUp, PageDown,
    Left, Right, Up, Down,
    LeftShift, RightShift, LeftControl, RightControl, LeftAlt, RightAlt,
    Minus, Equal, LeftBracket, RightBracket, Semicolon, Apostrophe, Comma, Period, Slash, Backslash, GraveAccent,
    Keypad0, Keypad1, Keypad2, Keypad3, Keypad4, Keypad5, Keypad6, Keypad7, Keypad8, Keypad9,
}

/// <summary>Mouse buttons.</summary>
public enum MouseButton { Left, Right, Middle }

/// <summary>Gamepad buttons (Xbox layout names).</summary>
public enum GamepadButton { A, B, X, Y, LeftBumper, RightBumper, Back, Start, LeftStick, RightStick, DPadUp, DPadDown, DPadLeft, DPadRight }

/// <summary>Gamepad analog axes. Values are -1..1 (triggers 0..1). Stick Y is positive UP.</summary>
public enum GamepadAxis { LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger }

/// <summary>
/// Read-only input for game code. Raw device queries plus named actions ("Jump") and axes ("MoveX") defined in
/// Settings/input.json. "Pressed"/"Released" are true only during the frame the change happened.
/// </summary>
public interface IInput
{
    bool IsKeyDown(Key key);
    bool WasKeyPressed(Key key);
    bool WasKeyReleased(Key key);

    bool IsMouseDown(MouseButton button);
    bool WasMousePressed(MouseButton button);
    bool WasMouseReleased(MouseButton button);
    /// <summary>Mouse position in window pixels, origin top-left.</summary>
    Vector2 MousePosition { get; }
    /// <summary>Scroll wheel movement this frame (positive = up).</summary>
    float MouseScroll { get; }

    bool IsGamepadButtonDown(GamepadButton button, int gamepad = 0);
    float GetGamepadAxis(GamepadAxis axis, int gamepad = 0);

    /// <summary>True while any binding of the named action is held. Unknown actions return false.</summary>
    bool IsActionDown(string action);
    bool WasActionPressed(string action);
    bool WasActionReleased(string action);
    /// <summary>Value of a named axis in -1..1. Unknown axes return 0.</summary>
    float GetAxis(string axis);
}

/// <summary>
/// Typing, for text boxes in the game. While something is being typed, the keyboard is captured: the normal queries and
/// actions of <see cref="IInput"/> don't see the keys, so typing "a" doesn't move the player. Escape still gets through.
/// </summary>
public interface ITextInput
{
    /// <summary>Characters typed this frame, in order, with the keyboard layout and Shift applied.</summary>
    string TypedText { get; }
    /// <summary>Keeps the keyboard for typing for this frame and the next. Call it every frame while typing.</summary>
    void CaptureKeyboard();
    /// <summary>Like <see cref="IInput.IsKeyDown"/>, also while the keyboard is captured.</summary>
    bool IsTextKeyDown(Key key);
    /// <summary>Like <see cref="IInput.WasKeyPressed"/>, also while the keyboard is captured.</summary>
    bool WasTextKeyPressed(Key key);
}

/// <summary>
/// The mouse for games that look around with it: how far it moved, and holding the pointer in the window so that it never reaches an edge.
/// Escape lets go of the pointer, and a click into the game takes it again, so nobody is ever caught in a game.
/// </summary>
public interface IMouseLook
{
    /// <summary>How far the mouse moved in this frame, in pixels: x to the right, y down.</summary>
    Vector2 MouseMove { get; }
    /// <summary>True while the pointer is hidden and held in the middle of the window.</summary>
    bool IsMouseLocked { get; }
    /// <summary>Holds the pointer, or lets it go.</summary>
    void LockMouse(bool locked);
    /// <summary>Say it in the frame of a click that was meant for a button, so that this click doesn't take the pointer again.</summary>
    void KeepMouseFree();
}

/// <summary>Input that reports nothing pressed (edit mode, headless runs).</summary>
public sealed class NullInput : IInput
{
    public static readonly NullInput Instance = new();
    public bool IsKeyDown(Key key) => false;
    public bool WasKeyPressed(Key key) => false;
    public bool WasKeyReleased(Key key) => false;
    public bool IsMouseDown(MouseButton button) => false;
    public bool WasMousePressed(MouseButton button) => false;
    public bool WasMouseReleased(MouseButton button) => false;
    public Vector2 MousePosition => Vector2.Zero;
    public float MouseScroll => 0;
    public bool IsGamepadButtonDown(GamepadButton button, int gamepad = 0) => false;
    public float GetGamepadAxis(GamepadAxis axis, int gamepad = 0) => 0;
    public bool IsActionDown(string action) => false;
    public bool WasActionPressed(string action) => false;
    public bool WasActionReleased(string action) => false;
    public float GetAxis(string axis) => 0;
}
