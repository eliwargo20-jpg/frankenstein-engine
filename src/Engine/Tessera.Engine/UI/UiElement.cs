using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.UI;

/// <summary>The corner, edge or middle something is attached to.</summary>
public enum UiAnchor { TopLeft, Top, TopRight, Left, Center, Right, BottomLeft, Bottom, BottomRight }

/// <summary>In which directions an element is as large as what it is in.</summary>
public enum UiStretch { None, Width, Height, Both }

/// <summary>An upright rectangle in screen units: the screen is 10 units high and (0,0) is its middle.</summary>
public readonly record struct UiRect(Vector2 Min, Vector2 Max)
{
    public Vector2 Size => Max - Min;
    /// <summary>A point of the rectangle: (0,0) = bottom-left … (1,1) = top-right.</summary>
    public Vector2 At(Vector2 fraction) => Min + Size * fraction;
    public bool Contains(Vector2 p) => p.X >= Min.X && p.Y >= Min.Y && p.X <= Max.X && p.Y <= Max.Y;
    /// <summary>The rectangle with a border of this width around it.</summary>
    public UiRect Outset(float by) => new(Min - new Vector2(by), Max + new Vector2(by));
    /// <summary>The rectangle without a border of this width (never turned inside out).</summary>
    public UiRect Inset(float by)
    {
        var d = Vector2.Min(new Vector2(MathF.Max(by, 0)), Size / 2);
        return new UiRect(Min + d, Max - d);
    }
}

/// <summary>
/// Something fixed to the screen: a panel, text, button, bar … It is attached to a corner, edge or the middle of the screen,
/// or of the element its object is in. The object's position is the offset from there. Because the screen is always 10
/// units high, elements keep their share of the screen at every window size.
/// </summary>
public abstract class UiElement : Component, ISpriteSource2D
{
    [Property("Corner, edge or middle of the screen (or of the element this object is in) it is attached to. The object's position is the offset from there.")]
    public UiAnchor Anchor { get; set; } = UiAnchor.Center;

    [Property("Width and height. The screen is 10 units high.")]
    public Vector2 Size { get; set; } = new(3, 1);

    [Property("Makes it as wide or high as the screen (or the element it is in), on every screen.")]
    public UiStretch Stretch { get; set; }

    [Property("Space left at both sides in the stretched directions.", Min = 0)]
    public float Margin { get; set; }

    [Property("Elements in the same place: higher layers draw on top. Elements inside another one are always above it.")]
    public int Layer { get; set; }

    [Property("Whether it is on the screen. Hiding it also hides everything inside it.")]
    public bool Visible { get; set; } = true;

    [Property("Whether it can be used. When off, it and everything inside it are dimmed and don't react.")]
    public bool Enabled { get; set; } = true;

    /// <summary>Raised when the player clicks it.</summary>
    public event Action<UiElement>? Clicked;
    /// <summary>Raised when the player changes its value or text.</summary>
    public event Action<UiElement>? Changed;

    /// <summary>True for elements that react to the mouse themselves (buttons, sliders …). Others pass a click on to the one they are in.</summary>
    public virtual bool IsInteractive => false;
    /// <summary>True for elements that can be chosen in a menu with the arrow keys.</summary>
    public virtual bool CanBeChosen => IsInteractive;
    /// <summary>False when the mouse goes through it to what is behind.</summary>
    public virtual bool CatchesPointer => true;

    /// <summary>(0,0) = bottom-left … (1,1) = top-right.</summary>
    public static Vector2 AnchorPoint(UiAnchor anchor) => new((int)anchor % 3 * 0.5f, 1 - (int)anchor / 3 * 0.5f);

    /// <summary>Draws the element. Everything a call adds is on top of what it added before.</summary>
    internal abstract void Draw(UiPainter paint, UiPlaced placed);

    /// <inheritdoc />
    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (queue.Ui(scene).Find(this) is not { Visible: true } placed) return;
        var paint = new UiPainter(queue, this, placed);
        Draw(paint, placed);
        if (Game?.Get<UiInput>() is { Menu: { } menu } ui && ui.Chosen == this) paint.Frame(KeyRect(placed), 0.07f, menu.MenuColor);
    }

    /// <inheritdoc />
    public override void OnUpdate(float deltaTime)
    {
        if (Game is { } game && GameObject?.Scene is { } scene) UiInput.For(game).Update(game, scene);
    }

    /// <summary>The player pressed the mouse button on it.</summary>
    internal virtual void PointerDown(UiPlaced placed, Vector2 at, UiInput ui) { }
    /// <summary>The mouse moves while the button, which was pressed on it, is held.</summary>
    internal virtual void PointerHeld(UiPlaced placed, Vector2 at, UiInput ui) { }
    /// <summary>The button was pressed and let go on it. Runs before <see cref="Clicked"/>.</summary>
    internal virtual void PointerClicked(UiPlaced placed, Vector2 at) { }

    /// <summary>The player goes on in a menu while it is chosen. True when it uses the direction itself, such as a slider for left and right.</summary>
    internal virtual bool KeyMoved(UiPlaced placed, UiDirection to) => false;
    /// <summary>It was chosen in a menu with a key or gamepad button. Runs before <see cref="Clicked"/>.</summary>
    internal virtual void KeyClicked(UiPlaced placed, UiInput ui) => PointerClicked(placed, KeyRect(placed).At(new Vector2(0.5f)));
    /// <summary>What gets a frame around it while it is chosen in a menu.</summary>
    internal virtual UiRect KeyRect(UiPlaced placed) => placed.Rect;

    internal void RaiseClicked() => Clicked?.Invoke(this);
    internal void RaiseChanged() => Changed?.Invoke(this);

    // Laying out text is slow compared to drawing it, so each text of an element is kept until it changes.
    private readonly List<((string, float, Vector2, float, bool, TextFont) Key, TextLayout? Layout)> _layouts = [];

    internal TextLayout LayOut(int slot, string text, float size, Vector2 room, float align, bool wrap, TextFont font)
    {
        while (_layouts.Count <= slot) _layouts.Add((default, null));
        var key = (text, size, room, align, wrap, font);
        if (_layouts[slot].Layout is { } kept && _layouts[slot].Key == key) return kept;
        // Text that doesn't fit gets smaller, down to a third.
        TextLayout layout;
        for (float s = size; ; s *= 0.92f)
        {
            layout = TextLayout.Create(text, s, wrap ? MathF.Max(room.X, 0.01f) : 0, align, font);
            if (s <= size / 3 || (layout.Size.X <= room.X + 0.001f && layout.Size.Y <= room.Y + 0.001f)) break;
        }
        _layouts[slot] = (key, layout);
        return layout;
    }
}

/// <summary>An element with a background: a colored box, or a picture.</summary>
public abstract class UiBox : UiElement
{
    [Property("Color of the box, or tint of the picture.")]
    public Color Color { get; set; } = Color.FromBytes(0x1E, 0x23, 0x2B, 0xE6);

    [Property("How round the corners are.", Min = 0)]
    public float CornerRadius { get; set; } = 0.15f;

    [Property("Width of the edge line (0 = none).", Min = 0)]
    public float BorderWidth { get; set; }

    [Property("Color of the edge line. It lies under the box, so it shines through a see-through one.")]
    public Color BorderColor { get; set; } = Color.White;

    [Property("Picture drawn instead of the colored box, stretched to its size.", AssetType = AssetType.Texture)]
    public AssetRef Image { get; set; }

    public override bool CatchesPointer => Color.A > 0;

    /// <summary>Draws the background with a color that may differ from <see cref="Color"/> (such as under the mouse).</summary>
    internal void DrawBox(UiPainter paint, UiRect r, Color color)
    {
        if (!Image.IsEmpty) paint.Picture(r, Image.Id!, -1, color);
        else paint.Box(r, CornerRadius, color, BorderWidth, BorderColor);
    }

    /// <summary>The color under the mouse, and while the button is held.</summary>
    internal static Color Shade(Color c, bool pointedAt, bool pressed)
    {
        if (!pointedAt && !pressed) return c;
        float to = pressed ? 0 : 1, by = pressed ? 0.22f : 0.18f;
        return new Color(c.R + (to - c.R) * by, c.G + (to - c.G) * by, c.B + (to - c.B) * by, c.A);
    }
}

/// <summary>Draws the parts of one element. Later calls draw on top of earlier ones.</summary>
internal readonly struct UiPainter(RenderQueue2D queue, UiElement element, UiPlaced placed)
{
    private readonly Matrix4x4 _at = queue.ScreenPlacement(new Vector2(0.5f, 0.5f));

    public AssetDatabase? Assets => queue.Assets;
    /// <summary>The font the element's text is written in.</summary>
    public TextFont Font => ProjectFonts.For(queue.Assets, (element as IHasFont)?.Font ?? default);

    private Color Dim(Color c) => placed.Enabled ? c : c with { A = c.A * 0.45f };

    public void Box(UiRect r, float radius, Color color, float border = 0, Color borderColor = default)
    {
        if (border > 0 && borderColor.A > 0)
        {
            queue.AddPanel(_at, r.Min, r.Size, radius, Dim(borderColor), placed.Layer, placed.Order, element.GameObject, screen: true);
            r = r.Inset(border);
            radius = MathF.Max(0, radius - border);
        }
        queue.AddPanel(_at, r.Min, r.Size, radius, Dim(color), placed.Layer, placed.Order, element.GameObject, screen: true);
    }

    public void Picture(UiRect r, string texture, int frame, Color tint)
    {
        if (!(r.Size.X > 0) || !(r.Size.Y > 0)) return;
        queue.AddQuad(Matrix4x4.CreateTranslation(r.Min.X, r.Min.Y, 0) * _at, r.Size, Vector2.Zero, texture, frame, Dim(tint), placed.Layer, placed.Order, element.GameObject, screen: true);
    }

    /// <summary>Four lines around a rectangle, with a thin dark edge so that they stand out on every color.</summary>
    public void Frame(UiRect r, float width, Color color)
    {
        Lines(r.Outset(0.03f + width + 0.03f), width + 0.06f, Color.Black with { A = color.A * 0.7f });
        Lines(r.Outset(0.03f + width), width, color);
    }

    private void Lines(UiRect r, float width, Color color)
    {
        Vector2 a = r.Min, b = r.Max;
        Box(new UiRect(a, new Vector2(b.X, a.Y + width)), 0, color);
        Box(new UiRect(new Vector2(a.X, b.Y - width), b), 0, color);
        Box(new UiRect(new Vector2(a.X, a.Y + width), new Vector2(a.X + width, b.Y - width)), 0, color);
        Box(new UiRect(new Vector2(b.X - width, a.Y + width), new Vector2(b.X, b.Y - width)), 0, color);
    }

    /// <summary>Text inside a rectangle. It gets smaller when it doesn't fit.</summary>
    /// <param name="slot">Number of this text within the element.</param>
    /// <param name="at">Where in the rectangle: (0,0) = bottom-left … (1,1) = top-right.</param>
    /// <param name="part">How much of the text is there yet, from 0 to 1.</param>
    public void Text(int slot, string text, UiRect r, float size, Color color, Vector2 at, bool wrap = true, float part = 1)
    {
        if (text.Length == 0 || !(r.Size.X > 0) || !(r.Size.Y > 0)) return;
        var layout = element.LayOut(slot, text, size, r.Size, at.X, wrap, Font);
        var p = r.At(at);
        queue.AddText(layout, Matrix4x4.CreateTranslation(p.X, p.Y, 0) * _at, at, Dim(color), placed.Layer, placed.Order, element.GameObject, screen: true,
            count: part >= 1 ? int.MaxValue : (int)(layout.Glyphs.Count * MathF.Max(part, 0)));
    }
}
