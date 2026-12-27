using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Input;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.UI;

/// <summary>What the player does with the elements on the screen: pointing, clicking, dragging, typing, and choosing in menus with keys or a gamepad. One per game.</summary>
public sealed class UiInput : SceneManagement.ISceneService
{
    private long _frame = -1;
    private Scene? _scene;
    private Vector2? _mouse;
    private readonly UiMenuControl _menu = new();

    /// <summary>Raised when the player clicks an element, after the element's own event.</summary>
    public event Action<UiElement>? Clicked;
    /// <summary>Raised when the player changes a slider or text box.</summary>
    public event Action<UiElement>? Changed;
    /// <summary>Raised when the player presses Enter in a text box.</summary>
    public event Action<UiElement>? Submitted;

    /// <summary>The mouse in screen units.</summary>
    public Vector2 Pointer { get; private set; }
    /// <summary>The element that would get a click now, or null.</summary>
    public UiElement? PointedAt { get; private set; }
    /// <summary>The element the mouse button was pressed on, until it is let go.</summary>
    public UiElement? Pressed { get; private set; }
    /// <summary>The menu that gets the arrow keys and gamepad now, or null.</summary>
    public UiPanel? Menu => _menu.Menu;
    /// <summary>The element chosen with the keys or a gamepad, or null while no menu is shown or the mouse is used.</summary>
    public UiElement? Chosen => _menu.InUse ? _menu.Chosen : null;
    /// <summary>The element that stands out: the one chosen with the keys, or else the one the mouse is on.</summary>
    public UiElement? Highlighted => Chosen ?? PointedAt;
    /// <summary>True while a mouse button, key or gamepad button is held on it.</summary>
    public bool IsPressed(UiElement e) => Pressed == e || _menu.Held == e;
    /// <summary>True in the frame in which button A of a gamepad went down.</summary>
    internal bool GamepadConfirms => _menu.PadAPressed;
    /// <summary>The text box the player is typing in, or null.</summary>
    public UiTextBox? Typing { get; internal set; }

    public static UiInput For(GameServices game)
    {
        if (game.Get<UiInput>() is { } ui) return ui;
        game.Register(ui = new UiInput());
        return ui;
    }

    /// <summary>Takes in the mouse and keys. Every element calls it; it does its work once per frame.</summary>
    internal void Update(GameServices game, Scene scene)
    {
        if (_frame == game.Time.FrameCount && _scene == scene) return;
        (_frame, _scene) = (game.Time.FrameCount, scene);
        float aspect = GameplayMath.ScreenAspect(game);
        var layout = UiLayout.Compute(scene, aspect);
        var size = game.ScreenSize;
        var mouse = game.Input.MousePosition;
        Pointer = size.X > 0 && size.Y > 0
            ? new Vector2((mouse.X / size.X - 0.5f) * RenderQueue2D.ScreenHeight * aspect, (0.5f - mouse.Y / size.Y) * RenderQueue2D.ScreenHeight) : Vector2.Zero;

        _mouse ??= mouse;
        if (Vector2.DistanceSquared(_mouse.Value, mouse) > 9 || game.Input.WasMousePressed(MouseButton.Left)) (_mouse, _menu.InUse) = (mouse, false);

        // A pointer that is held in the middle to look around isn't on anything.
        var target = game.Input is IMouseLook { IsMouseLocked: true } ? null : Target(layout, Pointer);
        PointedAt = target?.Element;
        // Gone or switched off while it was being used.
        if (layout.Find(Pressed) is not { Visible: true, Enabled: true }) Pressed = null;
        if (layout.Find(Typing) is not { Visible: true, Enabled: true }) Typing = null;

        if (game.Input.WasMousePressed(MouseButton.Left))
        {
            Typing = null;
            if (target is not null) (game.Input as IMouseLook)?.KeepMouseFree();
            Pressed = target is { Enabled: true } ? target.Element : null;
            if (Pressed is { } p) Watch(p, () => p.PointerDown(target!, Pointer, this));
        }
        else if (Pressed is { } held && game.Input.IsMouseDown(MouseButton.Left))
            Watch(held, () => held.PointerHeld(layout.Find(held)!, Pointer, this));

        if (Pressed is { } clicked && !game.Input.IsMouseDown(MouseButton.Left))
        {
            Pressed = null;
            if (clicked == PointedAt)
            {
                clicked.PointerClicked(target!, Pointer);
                Click(clicked);
            }
        }

        _menu.ReadButtons(game.Input);
        bool busy = game.Get<AskPrompt>()?.Current is not null || layout.All.Any(p => p is { Visible: true, Element: UiDialogue { IsTalking: true } });
        if (Typing is not null && (_menu.PadAPressed || _menu.PadBPressed)) Typing = null; // a gamepad can't press Enter
        else if (Typing is not null || busy) _menu.Leave();
        else if (_menu.Update(layout, game.Input, game.Time.UnscaledDeltaTime, PointedAt, Watch) is { } chosen)
        {
            Watch(chosen.Element, () => chosen.Element.KeyClicked(chosen, this));
            Click(chosen.Element);
        }

        if (Typing is { } box && game.Get<AskPrompt>()?.Current is null && game.Input is ITextInput keys)
        {
            void Enter(UiTextBox b) => Submitted?.Invoke(b);
            box.Submitted += Enter;
            try { Watch(box, () => { if (!box.Type(keys, game.Time)) Typing = null; }); }
            finally { box.Submitted -= Enter; }
        }
    }

    private void Click(UiElement e)
    {
        e.RaiseClicked();
        Clicked?.Invoke(e);
    }

    /// <summary>Passes on the changes the element reports during <paramref name="use"/>.</summary>
    private void Watch(UiElement e, Action use)
    {
        void Report(UiElement x) => Changed?.Invoke(x);
        e.Changed += Report;
        try { use(); }
        finally { e.Changed -= Report; }
    }

    /// <summary>The element that gets a click at a place: the front one there, or the button (or other usable element) that one is in.</summary>
    public static UiPlaced? Target(UiLayout layout, Vector2 at)
    {
        for (int i = layout.All.Count - 1; i >= 0; i--)
        {
            var hit = layout.All[i];
            if (!hit.Visible || !hit.Element.CatchesPointer || !hit.Rect.Contains(at)) continue;
            for (var p = hit; p is not null; p = p.Parent) if (p.Element.IsInteractive) return p;
            return hit;
        }
        return null;
    }
}
