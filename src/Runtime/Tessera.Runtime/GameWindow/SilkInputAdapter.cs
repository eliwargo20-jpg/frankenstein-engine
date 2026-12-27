using System.Numerics;
using Silk.NET.Input;
using Tessera.Debugging;
using Tessera.Input;
using SilkKey = Silk.NET.Input.Key;
using SilkMouseButton = Silk.NET.Input.MouseButton;
using TKey = Tessera.Input.Key;
using TMouseButton = Tessera.Input.MouseButton;

namespace Tessera.Runtime;

/// <summary>
/// Feeds a Tessera <see cref="InputState"/> from a Silk.NET <see cref="IInputContext"/> (keyboard, mouse, gamepads)
/// and, optionally, a <see cref="SimulatedInputScript"/>.
/// <para>
/// Frame protocol (all on the window thread):
/// <list type="number">
/// <item>Silk.NET raises keyboard/mouse events while it processes window events (before <c>IWindow.Update</c>);
/// they are written into the state immediately, so presses and releases are collected for the coming frame.</item>
/// <item><see cref="BeginFrame"/> — call at the start of the window's Update callback, before
/// <c>SceneRunner.Update</c>: polls the gamepads (only changed buttons/axes are reported) and applies the simulated
/// script for <see cref="Frame"/>.</item>
/// <item>Run the game update (components read <see cref="IInput"/>).</item>
/// <item><see cref="EndFrame"/> — call right after <c>SceneRunner.Update</c>: clears this frame's pressed/released
/// flags and scroll (<see cref="InputState.NextFrame"/>) and advances <see cref="Frame"/>.</item>
/// </list>
/// </para>
/// <para>
/// Gamepad conventions: GLFW (Silk.NET's backend) reports stick Y as positive DOWN; Tessera's convention is positive
/// UP, so LeftY/RightY are negated here. GLFW reports triggers in -1 (released)..1 (fully pressed); once a negative
/// trigger value is seen the trigger is remapped to Tessera's 0..1 with (v + 1) / 2 (backends that already report
/// 0..1 are passed through). Gamepad i in Tessera is the i-th entry of <see cref="IInputContext.Gamepads"/>
/// (at most <see cref="InputState.MaxGamepads"/>).
/// </para>
/// </summary>
public sealed class SilkInputAdapter : IDisposable
{
    private static readonly int ButtonCount = Enum.GetValues<GamepadButton>().Length;

    private readonly List<IKeyboard> _keyboards = [];
    private readonly List<IMouse> _mice = [];
    private readonly bool[,] _padButtons = new bool[InputState.MaxGamepads, ButtonCount];
    private readonly float[,] _padAxes = new float[InputState.MaxGamepads, 6];
    private readonly bool[,] _triggerSigned = new bool[InputState.MaxGamepads, 2];
    private readonly bool[] _padSeen = new bool[InputState.MaxGamepads];
    private IInputContext? _context;

    /// <summary>Creates an adapter writing into <paramref name="state"/>, optionally replaying <paramref name="script"/>.</summary>
    public SilkInputAdapter(InputState state, SimulatedInputScript? script = null)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        Script = script;
    }

    /// <summary>The state being fed.</summary>
    public InputState State { get; }

    /// <summary>Scripted input applied in <see cref="BeginFrame"/> (null = none). Set before the first frame.</summary>
    public SimulatedInputScript? Script { get; set; }

    /// <summary>Index of the current frame (0 for the first). Advanced by <see cref="EndFrame"/>; used for <see cref="Script"/>.</summary>
    public long Frame { get; private set; }

    /// <summary>
    /// Subscribes to the keyboards and mice of <paramref name="context"/> (also ones connected later) and remembers it
    /// for gamepad polling. Calling it again first detaches from the previous context.
    /// </summary>
    public void Attach(IInputContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Detach();
        _context = context;
        for (int i = 0; i < context.Keyboards.Count; i++) Hook(context.Keyboards[i]);
        for (int i = 0; i < context.Mice.Count; i++) Hook(context.Mice[i]);
        context.ConnectionChanged += OnConnectionChanged;
    }

    /// <summary>Unsubscribes from all devices. Held inputs are released. Safe to call more than once.</summary>
    public void Detach()
    {
        if (_context is not null) _context.ConnectionChanged -= OnConnectionChanged;
        foreach (var kb in _keyboards) { kb.KeyDown -= OnKeyDown; kb.KeyUp -= OnKeyUp; kb.KeyChar -= OnKeyChar; }
        foreach (var m in _mice) { m.MouseDown -= OnMouseDown; m.MouseUp -= OnMouseUp; m.MouseMove -= OnMouseMove; m.Scroll -= OnScroll; }
        _keyboards.Clear();
        _mice.Clear();
        if (_context is not null) State.ReleaseAll();
        _context = null;
        Array.Clear(_padButtons);
        Array.Clear(_padAxes);
        Array.Clear(_triggerSigned);
        Array.Clear(_padSeen);
    }

    /// <summary>Starts a frame: polls gamepads and applies <see cref="Script"/> for <see cref="Frame"/>. Never throws.</summary>
    public void BeginFrame()
    {
        try { PollGamepads(); }
        catch (Exception ex) { Log.Warn("input", $"Gamepad polling failed: {ex.Message}"); }
        Script?.Apply(State, Frame);
    }

    /// <summary>Ends a frame: clears pressed/released flags and scroll, then advances <see cref="Frame"/>.</summary>
    public void EndFrame()
    {
        State.NextFrame();
        Frame++;
    }

    /// <summary>Call when the window loses focus: releases everything so keys don't stay stuck.</summary>
    public void OnFocusLost()
    {
        State.ReleaseAll();
        _mouseWasAt = null;
        // Forget the last polled gamepad values too: otherwise a pad button or stick still held after refocus matches the
        // cache and is never re-reported, so it reads as released until it changes.
        Array.Clear(_padButtons);
        Array.Clear(_padAxes);
    }

    /// <inheritdoc/>
    public void Dispose() => Detach();

    // ---- Device events -------------------------------------------------------------------------------------------

    private void OnConnectionChanged(IInputDevice device, bool connected)
    {
        if (!connected)
        {
            if (device is IKeyboard kb && _keyboards.Remove(kb)) { kb.KeyDown -= OnKeyDown; kb.KeyUp -= OnKeyUp; kb.KeyChar -= OnKeyChar; }
            if (device is IMouse m && _mice.Remove(m)) { m.MouseDown -= OnMouseDown; m.MouseUp -= OnMouseUp; m.MouseMove -= OnMouseMove; m.Scroll -= OnScroll; }
            return;
        }
        if (device is IKeyboard k) Hook(k);
        else if (device is IMouse mouse) Hook(mouse);
        // Gamepads are polled every frame; nothing to subscribe.
    }

    private void Hook(IKeyboard kb)
    {
        if (_keyboards.Contains(kb)) return;
        _keyboards.Add(kb);
        kb.KeyDown += OnKeyDown;
        kb.KeyUp += OnKeyUp;
        kb.KeyChar += OnKeyChar;
    }

    private void Hook(IMouse m)
    {
        if (_mice.Contains(m)) return;
        _mice.Add(m);
        m.MouseDown += OnMouseDown;
        m.MouseUp += OnMouseUp;
        m.MouseMove += OnMouseMove;
        m.Scroll += OnScroll;
        State.SetMousePosition(m.Position);
    }

    private void OnKeyDown(IKeyboard _, SilkKey key, int scancode) => State.SetKey(MapKey(key), true);
    private void OnKeyUp(IKeyboard _, SilkKey key, int scancode) => State.SetKey(MapKey(key), false);

    private void OnKeyChar(IKeyboard _, char c) => State.AddText(c.ToString());

    private void OnMouseDown(IMouse _, SilkMouseButton button)
    {
        if (MapMouseButton(button) is { } b) State.SetMouseButton(b, true);
    }

    private void OnMouseUp(IMouse _, SilkMouseButton button)
    {
        if (MapMouseButton(button) is { } b) State.SetMouseButton(b, false);
    }

    private Vector2? _mouseWasAt;
    private bool _holdsPointer;

    private void OnMouseMove(IMouse _, Vector2 position)
    {
        if (Script is null && _mouseWasAt is { } before) State.AddMouseMove(position - before); // a scripted run is the same every time
        _mouseWasAt = position;
        if (!_holdsPointer) State.SetMousePosition(position);
    }

    /// <summary>
    /// Holds the pointer in the window or lets it go, as the game wants it. Call once per frame. For the game, a pointer that is held is in
    /// the middle of the picture, so a ray through the mouse goes where the player looks.
    /// </summary>
    public void HoldPointer(bool hold, Vector2 windowSize)
    {
        // A scripted run never takes the mouse away from whoever sits at the computer.
        if (hold && Script is null) State.SetMousePosition(windowSize / 2);
        if (hold == _holdsPointer) return;
        _holdsPointer = hold;
        _mouseWasAt = null; // the jump to the middle is no movement
        if (Script is not null) { if (hold) State.SetMousePosition(windowSize / 2); return; }
        foreach (var m in _mice)
        {
            var mode = !hold ? CursorMode.Normal : m.Cursor.IsSupported(CursorMode.Raw) ? CursorMode.Raw : CursorMode.Disabled;
            if (m.Cursor.CursorMode != mode) m.Cursor.CursorMode = mode;
        }
        if (!hold && _mice.Count > 0) State.SetMousePosition(_mice[0].Position);
    }
    private void OnScroll(IMouse _, ScrollWheel wheel) => State.AddScroll(wheel.Y);

    // ---- Gamepads ------------------------------------------------------------------------------------------------

    private void PollGamepads()
    {
        var ctx = _context;
        if (ctx is null) return;
        var pads = ctx.Gamepads;
        for (int p = 0; p < InputState.MaxGamepads; p++)
        {
            var gp = p < pads.Count ? pads[p] : null;
            if (gp is null || !gp.IsConnected)
            {
                if (_padSeen[p])
                {
                    _padSeen[p] = false;
                    State.DisconnectGamepad(p);
                    for (int b = 0; b < ButtonCount; b++) _padButtons[p, b] = false;
                    for (int a = 0; a < 6; a++) _padAxes[p, a] = 0;
                    _triggerSigned[p, 0] = _triggerSigned[p, 1] = false;
                }
                continue;
            }
            _padSeen[p] = true;

            var buttons = gp.Buttons;
            for (int i = 0; i < buttons.Count; i++)
            {
                var btn = buttons[i];
                if (MapGamepadButton(btn.Name) is not { } tb) continue;
                if (_padButtons[p, (int)tb] == btn.Pressed) continue; // report changes only (scripts may drive the same button)
                _padButtons[p, (int)tb] = btn.Pressed;
                State.SetGamepadButton(p, tb, btn.Pressed);
            }

            var sticks = gp.Thumbsticks;
            if (sticks.Count > 0) { Axis(p, GamepadAxis.LeftX, sticks[0].X); Axis(p, GamepadAxis.LeftY, -sticks[0].Y); }
            if (sticks.Count > 1) { Axis(p, GamepadAxis.RightX, sticks[1].X); Axis(p, GamepadAxis.RightY, -sticks[1].Y); }
            var triggers = gp.Triggers;
            if (triggers.Count > 0) Axis(p, GamepadAxis.LeftTrigger, Trigger(p, 0, triggers[0].Position));
            if (triggers.Count > 1) Axis(p, GamepadAxis.RightTrigger, Trigger(p, 1, triggers[1].Position));
        }
    }

    private float Trigger(int pad, int index, float raw)
    {
        if (!float.IsFinite(raw)) return 0;
        if (raw < -1e-4f) _triggerSigned[pad, index] = true;
        return _triggerSigned[pad, index] ? Math.Clamp((raw + 1f) * 0.5f, 0f, 1f) : Math.Clamp(raw, 0f, 1f);
    }

    private void Axis(int pad, GamepadAxis axis, float value)
    {
        if (!float.IsFinite(value)) value = 0;
        if (_padAxes[pad, (int)axis] == value) return; // report changes only
        _padAxes[pad, (int)axis] = value;
        State.SetGamepadAxis(pad, axis, value);
    }

    // ---- Mapping tables ------------------------------------------------------------------------------------------

    /// <summary>
    /// Maps a Silk.NET key to a Tessera key. Every Tessera key has exactly one Silk.NET source; keys Tessera does not
    /// define (F13-F25, keypad operators, CapsLock, Super, Menu, ...) map to <see cref="TKey.Unknown"/> and are ignored.
    /// </summary>
    public static TKey MapKey(SilkKey key) => key switch
    {
        SilkKey.A => TKey.A, SilkKey.B => TKey.B, SilkKey.C => TKey.C, SilkKey.D => TKey.D, SilkKey.E => TKey.E,
        SilkKey.F => TKey.F, SilkKey.G => TKey.G, SilkKey.H => TKey.H, SilkKey.I => TKey.I, SilkKey.J => TKey.J,
        SilkKey.K => TKey.K, SilkKey.L => TKey.L, SilkKey.M => TKey.M, SilkKey.N => TKey.N, SilkKey.O => TKey.O,
        SilkKey.P => TKey.P, SilkKey.Q => TKey.Q, SilkKey.R => TKey.R, SilkKey.S => TKey.S, SilkKey.T => TKey.T,
        SilkKey.U => TKey.U, SilkKey.V => TKey.V, SilkKey.W => TKey.W, SilkKey.X => TKey.X, SilkKey.Y => TKey.Y,
        SilkKey.Z => TKey.Z,
        SilkKey.Number0 => TKey.D0, SilkKey.Number1 => TKey.D1, SilkKey.Number2 => TKey.D2, SilkKey.Number3 => TKey.D3,
        SilkKey.Number4 => TKey.D4, SilkKey.Number5 => TKey.D5, SilkKey.Number6 => TKey.D6, SilkKey.Number7 => TKey.D7,
        SilkKey.Number8 => TKey.D8, SilkKey.Number9 => TKey.D9,
        SilkKey.F1 => TKey.F1, SilkKey.F2 => TKey.F2, SilkKey.F3 => TKey.F3, SilkKey.F4 => TKey.F4,
        SilkKey.F5 => TKey.F5, SilkKey.F6 => TKey.F6, SilkKey.F7 => TKey.F7, SilkKey.F8 => TKey.F8,
        SilkKey.F9 => TKey.F9, SilkKey.F10 => TKey.F10, SilkKey.F11 => TKey.F11, SilkKey.F12 => TKey.F12,
        SilkKey.Space => TKey.Space, SilkKey.Enter => TKey.Enter, SilkKey.Escape => TKey.Escape, SilkKey.Tab => TKey.Tab,
        SilkKey.Backspace => TKey.Backspace, SilkKey.Delete => TKey.Delete, SilkKey.Insert => TKey.Insert,
        SilkKey.Home => TKey.Home, SilkKey.End => TKey.End, SilkKey.PageUp => TKey.PageUp, SilkKey.PageDown => TKey.PageDown,
        SilkKey.Left => TKey.Left, SilkKey.Right => TKey.Right, SilkKey.Up => TKey.Up, SilkKey.Down => TKey.Down,
        SilkKey.ShiftLeft => TKey.LeftShift, SilkKey.ShiftRight => TKey.RightShift,
        SilkKey.ControlLeft => TKey.LeftControl, SilkKey.ControlRight => TKey.RightControl,
        SilkKey.AltLeft => TKey.LeftAlt, SilkKey.AltRight => TKey.RightAlt,
        SilkKey.Minus => TKey.Minus, SilkKey.Equal => TKey.Equal, SilkKey.LeftBracket => TKey.LeftBracket,
        SilkKey.RightBracket => TKey.RightBracket, SilkKey.Semicolon => TKey.Semicolon, SilkKey.Apostrophe => TKey.Apostrophe,
        SilkKey.Comma => TKey.Comma, SilkKey.Period => TKey.Period, SilkKey.Slash => TKey.Slash,
        SilkKey.BackSlash => TKey.Backslash, SilkKey.GraveAccent => TKey.GraveAccent,
        SilkKey.Keypad0 => TKey.Keypad0, SilkKey.Keypad1 => TKey.Keypad1, SilkKey.Keypad2 => TKey.Keypad2,
        SilkKey.Keypad3 => TKey.Keypad3, SilkKey.Keypad4 => TKey.Keypad4, SilkKey.Keypad5 => TKey.Keypad5,
        SilkKey.Keypad6 => TKey.Keypad6, SilkKey.Keypad7 => TKey.Keypad7, SilkKey.Keypad8 => TKey.Keypad8,
        SilkKey.Keypad9 => TKey.Keypad9,
        _ => TKey.Unknown,
    };

    /// <summary>Maps a Silk.NET mouse button (Left/Right/Middle); extra buttons (Button4+) return null.</summary>
    public static TMouseButton? MapMouseButton(SilkMouseButton button) => button switch
    {
        SilkMouseButton.Left => TMouseButton.Left,
        SilkMouseButton.Right => TMouseButton.Right,
        SilkMouseButton.Middle => TMouseButton.Middle,
        _ => null,
    };

    /// <summary>Maps a Silk.NET gamepad button (Xbox names); Home and Unknown return null.</summary>
    public static GamepadButton? MapGamepadButton(ButtonName name) => name switch
    {
        ButtonName.A => GamepadButton.A,
        ButtonName.B => GamepadButton.B,
        ButtonName.X => GamepadButton.X,
        ButtonName.Y => GamepadButton.Y,
        ButtonName.LeftBumper => GamepadButton.LeftBumper,
        ButtonName.RightBumper => GamepadButton.RightBumper,
        ButtonName.Back => GamepadButton.Back,
        ButtonName.Start => GamepadButton.Start,
        ButtonName.LeftStick => GamepadButton.LeftStick,
        ButtonName.RightStick => GamepadButton.RightStick,
        ButtonName.DPadUp => GamepadButton.DPadUp,
        ButtonName.DPadDown => GamepadButton.DPadDown,
        ButtonName.DPadLeft => GamepadButton.DPadLeft,
        ButtonName.DPadRight => GamepadButton.DPadRight,
        _ => null,
    };
}
