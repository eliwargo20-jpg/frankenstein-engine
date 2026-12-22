using System.Numerics;
using Tessera.Core;
using Tessera.Input;

namespace Tessera.UI;

/// <summary>A direction to go in a menu.</summary>
internal enum UiDirection { None, Up, Down, Left, Right }

/// <summary>
/// Choosing the buttons of a menu with the arrow keys or a gamepad. A menu is a panel with <see cref="UiPanel.Menu"/> on;
/// when several are shown, the front one gets the keys. A button is clicked when the key is let go, as with the mouse, so
/// that the press doesn't also do something in the game that goes on.
/// </summary>
internal sealed class UiMenuControl
{
    private const float RepeatDelay = 0.4f, RepeatEvery = 0.12f, StickOn = 0.55f;
    private UiDirection _direction, _ignored;
    private float _repeat;
    private bool _padA, _padB, _byBack;

    /// <summary>The menu that gets the keys, or null.</summary>
    public UiPanel? Menu { get; private set; }
    /// <summary>The element chosen in the menu, or null when no menu is shown.</summary>
    public UiElement? Chosen { get; private set; }
    /// <summary>The element a key or gamepad button is held on.</summary>
    public UiElement? Held { get; private set; }
    /// <summary>True while keys or a gamepad were used last. The mouse hides the frame around the chosen element.</summary>
    public bool InUse { get; set; } = true;
    /// <summary>True in the frame in which gamepad button A, or B, went down.</summary>
    public bool PadAPressed { get; private set; }
    public bool PadBPressed { get; private set; }

    /// <summary>Takes in the gamepad buttons. Runs every frame, also without a menu, so that a held button doesn't count as a new press.</summary>
    public void ReadButtons(IInput input)
    {
        bool a = PadDown(input, GamepadButton.A), b = PadDown(input, GamepadButton.B);
        (PadAPressed, PadBPressed) = (a && !_padA, b && !_padB);
        (_padA, _padB) = (a, b);
    }

    /// <summary>Lets go of the menu, such as while the player types.</summary>
    public void Leave() => (Menu, Chosen, Held) = (null, null, null);

    /// <summary>Takes in the keys. Returns the element to click, or null.</summary>
    /// <param name="layout">Where everything is.</param>
    /// <param name="input">Keys and gamepads.</param>
    /// <param name="seconds">Real time since the last frame.</param>
    /// <param name="pointedAt">What the mouse is on; the keys go on from there.</param>
    /// <param name="use">Runs a change the player makes to an element, such as a slider.</param>
    public UiPlaced? Update(UiLayout layout, IInput input, float seconds, UiElement? pointedAt, Action<UiElement, Action> use)
    {
        var menu = layout.All.LastOrDefault(p => p is { Visible: true, Enabled: true, Element: UiPanel { Menu: true } });
        if (menu is null) { Leave(); return null; }
        var panel = (UiPanel)menu.Element;
        var usable = Usable(layout, menu);
        var wish = Direction(input);
        bool isNew = Menu != panel;
        if (isNew)
        {
            // What was held in the game, such as the key to walk, doesn't count here.
            (Menu, Held, _direction, _ignored) = (panel, null, UiDirection.None, wish);
        }

        if (!InUse && usable.Exists(p => p.Element == pointedAt)) panel.Chosen = pointedAt;
        if (!usable.Exists(p => p.Element == panel.Chosen)) panel.Chosen = First(usable)?.Element;
        Chosen = panel.Chosen;
        if (!usable.Exists(p => p.Element == Held)) Held = null;
        if (isNew) return null;

        if (Held is { } held && !(_byBack ? input.IsKeyDown(Key.Escape) || _padB : input.IsKeyDown(Key.Enter) || input.IsKeyDown(Key.Space) || _padA))
        {
            Held = null;
            return layout.Find(held);
        }

        Go(usable, wish, seconds, input, use);

        if (input.WasKeyPressed(Key.Enter) || input.WasKeyPressed(Key.Space) || PadAPressed)
        {
            if (InUse) (Held, _byBack) = (Chosen, false);
            InUse = true; // after the mouse, the first press only shows which one is chosen
        }
        else if ((input.WasKeyPressed(Key.Escape) || PadBPressed) && panel.BackButton.Length > 0
            && usable.Find(p => p.Element.GameObject is { } o && (o.Name == panel.BackButton || o.Id == panel.BackButton)) is { } back)
            (Held, _byBack) = (back.Element, true);
        return null;
    }

    private void Go(List<UiPlaced> usable, UiDirection wish, float seconds, IInput input, Action<UiElement, Action> use)
    {
        if (wish != _ignored) _ignored = UiDirection.None;
        if (wish == UiDirection.None || wish == _ignored) { _direction = UiDirection.None; return; }
        if (wish != _direction || KeyOf(wish) is var key && input.WasKeyPressed(key)) (_direction, _repeat) = (wish, RepeatDelay);
        else if ((_repeat -= seconds) > 0) return;
        else _repeat = RepeatEvery;

        if (!InUse) { InUse = true; return; }
        if (usable.Find(p => p.Element == Chosen) is not { } from) return;
        Held = null;
        bool stays = false;
        use(from.Element, () => stays = from.Element.KeyMoved(from, wish));
        if (stays || Next(usable, from, wish) is not { } next) return;
        Menu!.Chosen = Chosen = next.Element;
    }

    /// <summary>What the player can choose in a menu, from the back to the front.</summary>
    private static List<UiPlaced> Usable(UiLayout layout, UiPlaced menu)
    {
        var found = new List<UiPlaced>();
        foreach (var p in layout.All)
        {
            if (!p.Visible || !p.Enabled || !p.Element.CanBeChosen || !(p.Rect.Size.X > 0) || !(p.Rect.Size.Y > 0)) continue;
            for (var up = p.Parent; up is not null; up = up.Parent)
                if (up == menu) { found.Add(p); break; }
        }
        return found;
    }

    /// <summary>The top one; of several at the same height, the left one.</summary>
    private static UiPlaced? First(List<UiPlaced> usable) =>
        usable.OrderByDescending(p => MathF.Round(p.Rect.Max.Y, 1)).ThenBy(p => p.Rect.Min.X).FirstOrDefault();

    /// <summary>The nearest element in a direction. Past the last one it goes on at the other end of the row or column.</summary>
    internal static UiPlaced? Next(List<UiPlaced> usable, UiPlaced from, UiDirection to)
    {
        bool sideways = to is UiDirection.Left or UiDirection.Right;
        float sign = to is UiDirection.Up or UiDirection.Right ? 1 : -1;
        // (along the direction, across it), with "along" growing in the direction.
        (float Near, float Far, float Middle, float Low, float High) Span(UiRect r)
        {
            var (a, b) = sideways ? (r.Min.X * sign, r.Max.X * sign) : (r.Min.Y * sign, r.Max.Y * sign);
            var (low, high) = sideways ? (r.Min.Y, r.Max.Y) : (r.Min.X, r.Max.X);
            return (MathF.Min(a, b), MathF.Max(a, b), (a + b) / 2, low, high);
        }

        var f = Span(from.Rect);
        UiPlaced? best = null, wrap = null;
        float bestScore = float.MaxValue, wrapAt = float.MaxValue;
        foreach (var p in usable)
        {
            if (p == from) continue;
            var s = Span(p.Rect);
            float apart = MathF.Max(0, MathF.Max(s.Low - f.High, f.Low - s.High)); // 0 = in the same row or column
            float off = MathF.Abs(s.Low + s.High - f.Low - f.High) / 2;
            if (s.Near >= f.Middle && s.Middle > f.Middle)
            {
                float score = MathF.Max(0, s.Near - f.Far) + apart * 3 + off * 0.1f;
                if (score < bestScore) (best, bestScore) = (p, score);
            }
            else if (apart <= 0 && s.Middle < f.Middle && s.Middle + off * 0.1f < wrapAt) (wrap, wrapAt) = (p, s.Middle + off * 0.1f);
        }
        return best ?? wrap;
    }

    private static Key KeyOf(UiDirection d) => d switch { UiDirection.Up => Key.Up, UiDirection.Down => Key.Down, UiDirection.Left => Key.Left, _ => Key.Right };

    private static UiDirection Direction(IInput input)
    {
        foreach (var d in (ReadOnlySpan<UiDirection>)[UiDirection.Up, UiDirection.Down, UiDirection.Left, UiDirection.Right])
            if (input.IsKeyDown(KeyOf(d)) || input.WasKeyPressed(KeyOf(d)) || PadDown(input, GamepadButton.DPadUp + ((int)d - 1))) return d;
        for (int pad = 0; pad < InputState.MaxGamepads; pad++)
        {
            float x = input.GetGamepadAxis(GamepadAxis.LeftX, pad), y = input.GetGamepadAxis(GamepadAxis.LeftY, pad);
            if (MathF.Max(MathF.Abs(x), MathF.Abs(y)) < StickOn) continue;
            return MathF.Abs(x) > MathF.Abs(y) ? x > 0 ? UiDirection.Right : UiDirection.Left : y > 0 ? UiDirection.Up : UiDirection.Down;
        }
        return UiDirection.None;
    }

    private static bool PadDown(IInput input, GamepadButton button)
    {
        for (int pad = 0; pad < InputState.MaxGamepads; pad++) if (input.IsGamepadButtonDown(button, pad)) return true;
        return false;
    }
}
