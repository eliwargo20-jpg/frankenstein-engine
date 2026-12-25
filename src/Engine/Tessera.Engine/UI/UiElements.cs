using System.Globalization;
using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.VisualScripting;

namespace Tessera.UI;

/// <summary>An element whose number blocks can read and change: a bar or a slider.</summary>
public abstract class UiValueElement : UiElement
{
    [Property("Value to start with.")]
    public float Value { get; set; } = 100;

    [Property("The value at which it is full.")]
    public float Max { get; set; } = 100;

    [Property("Name of a variable it always shows, e.g. \"health\". Use one that is for all objects, or one of a script on this object. Empty = blocks change it.")]
    public string Variable { get; set; } = "";

    internal virtual float Lowest => 0;

    /// <summary>The value it shows: that of the variable while the game runs, between the lowest and highest one.</summary>
    public float CurrentValue
    {
        get
        {
            float v = VariableText.Find(GameObject, Game, Variable) is { } live ? (float)live.AsNumber() : Value;
            if (!float.IsFinite(v)) v = 0;
            return Max > Lowest ? Math.Clamp(v, Lowest, Max) : Lowest;
        }
    }

    /// <summary>How full it is, from 0 to 1.</summary>
    public float Fraction => Max > Lowest ? (CurrentValue - Lowest) / (Max - Lowest) : 0;

    /// <summary>Changes the value, and the variable it shows.</summary>
    public void SetValue(double value)
    {
        Value = double.IsFinite(value) ? (float)value : 0;
        if (Max > Lowest) Value = Math.Clamp(Value, Lowest, Max);
        VariableText.Set(GameObject, Game, Variable, BlockValue.Number(Math.Round(Value, 5)));
    }

    internal static string Format(float v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);
}

/// <summary>A box to put other elements in.</summary>
[ComponentInfo("UiPanel", Category = "UI", Description = "A box on the screen, with a color or picture. Put other elements inside it to move, show and hide them together.")]
public sealed class UiPanel : UiBox
{
    [Property("While it is shown, the player can choose the buttons in it with the arrow keys and press them with Enter or Space. On a gamepad: the left stick or cross, and A.")]
    public bool Menu { get; set; }

    [Property("Menu only: name of the button in it that Escape, or B on a gamepad, presses. Empty = none.")]
    public string BackButton { get; set; } = "";

    [Property("Menu only: color of the frame around the chosen button.")]
    public Color MenuColor { get; set; } = Color.White;

    /// <summary>The element that is chosen when the menu is shown. It stays the same when the menu is hidden for a while.</summary>
    internal UiElement? Chosen { get; set; }

    /// <summary>The nearest menu an element is in, or null.</summary>
    public static UiPanel? MenuOf(UiElement element)
    {
        var scene = element.GameObject?.Scene;
        var at = element.GameObject;
        for (int guard = 0; scene is not null && at is not null && guard < 200; guard++)
        {
            at = scene.Find(at.ParentId);
            if (at?.GetComponent<UiElement>() is UiPanel { Menu: true } menu) return menu;
        }
        return null;
    }

    internal override void Draw(UiPainter paint, UiPlaced placed) => DrawBox(paint, placed.Rect, Color);
}

/// <summary>Text on the screen.</summary>
[ComponentInfo("UiLabel", Category = "UI", Description = "Text on the screen that wraps inside its box. {name} shows the variable 'name' while the game runs, e.g. \"Score: {score}\".")]
public sealed class UiLabel : UiElement, IHasText, IHasFont
{
    [Property("Text to show. {name} shows a variable. It gets smaller when it doesn't fit its box.", Multiline = true)]
    public string Text { get; set; } = "Text";

    [Property("Letter height. The screen is 10 units high.", Min = 0.05)]
    public float TextSize { get; set; } = 0.5f;

    [Property("Font file to use. Import a .ttf or .otf file in Assets. Empty = the built-in font.", AssetType = AssetType.Font)]
    public AssetRef Font { get; set; }

    [Property("Text color.")]
    public Color TextColor { get; set; } = Color.White;

    [Property("Where in its box the text is.")]
    public UiAnchor Align { get; set; } = UiAnchor.Center;

    public string DisplayText => VariableText.Fill(Text, GameObject, Game);

    public override bool CatchesPointer => false;

    internal override void Draw(UiPainter paint, UiPlaced placed) => paint.Text(0, DisplayText, placed.Rect, TextSize, TextColor, AnchorPoint(Align));
}

/// <summary>A picture on the screen.</summary>
[ComponentInfo("UiImage", Category = "UI", Description = "A picture on the screen, such as an icon, a logo or a menu background.")]
public sealed class UiImage : UiElement
{
    [Property("The picture. Without one, a plain box is drawn.", AssetType = AssetType.Texture)]
    public AssetRef Image { get; set; }

    [Property("Which frame of a sprite sheet to show (-1 = the whole picture).", Min = -1)]
    public int Frame { get; set; } = -1;

    [Property("Tint. White leaves the picture as it is.")]
    public Color Color { get; set; } = Color.White;

    internal override void Draw(UiPainter paint, UiPlaced placed)
    {
        if (Image.IsEmpty) paint.Box(placed.Rect, 0, Color);
        else paint.Picture(placed.Rect, Image.Id!, Frame, Color);
    }
}

/// <summary>Something to click.</summary>
[ComponentInfo("UiButton", Category = "UI", Description = "A button. The block \"when … is clicked\" runs when the player clicks it.")]
public sealed class UiButton : UiBox, IHasText, IHasFont
{
    public UiButton() => Color = Color.FromBytes(0x2F, 0x6F, 0xDE);

    [Property("Text on the button. {name} shows a variable. It gets smaller when it doesn't fit.")]
    public string Text { get; set; } = "Button";

    [Property("Letter height. The screen is 10 units high.", Min = 0.05)]
    public float TextSize { get; set; } = 0.45f;

    [Property("Font file to use. Import a .ttf or .otf file in Assets. Empty = the built-in font.", AssetType = AssetType.Font)]
    public AssetRef Font { get; set; }

    [Property("Text color.")]
    public Color TextColor { get; set; } = Color.White;

    public string DisplayText => VariableText.Fill(Text, GameObject, Game);

    public override bool IsInteractive => true;
    public override bool CatchesPointer => true;

    internal override void Draw(UiPainter paint, UiPlaced placed)
    {
        var ui = Game?.Get<UiInput>();
        bool over = placed.Enabled && ui?.Highlighted == this;
        DrawBox(paint, placed.Rect, Shade(Color, over, over && ui!.IsPressed(this)));
        paint.Text(0, DisplayText, placed.Rect.Inset(MathF.Max(BorderWidth, 0) + 0.1f), TextSize, TextColor, new Vector2(0.5f));
    }
}

/// <summary>What a bar writes on itself.</summary>
public enum UiBarText { None, Value, ValueAndMax, Percent }

/// <summary>Which way a bar grows.</summary>
public enum UiBarDirection { Right, Left, Up, Down }

/// <summary>A progress or health bar.</summary>
[ComponentInfo("UiBar", Category = "UI", Description = "A bar that shows how full something is: health, progress, time left. Name a variable and it follows it by itself.")]
public sealed class UiBar : UiValueElement, IHasFont
{
    [Property("Color of the full part.")]
    public Color FillColor { get; set; } = Color.FromBytes(0x4C, 0xC4, 0x6A);

    [Property("Color of the full part when little is left (see Low Percent).")]
    public Color LowColor { get; set; } = Color.FromBytes(0xE5, 0x48, 0x4D);

    [Property("At this percentage and below, the bar uses the Low Color (0 = never).", Min = 0, Max = 100)]
    public float LowPercent { get; set; }

    [Property("Color of the empty part.")]
    public Color Color { get; set; } = Color.FromBytes(0x1E, 0x23, 0x2B, 0xE6);

    [Property("How round the corners are.", Min = 0)]
    public float CornerRadius { get; set; } = 0.15f;

    [Property("Space between the edge and the full part.", Min = 0)]
    public float Padding { get; set; } = 0.06f;

    [Property("Which way the bar grows.")]
    public UiBarDirection Direction { get; set; }

    [Property("What is written on the bar.")]
    public UiBarText ShowText { get; set; }

    [Property("Font file to use. Import a .ttf or .otf file in Assets. Empty = the built-in font.", AssetType = AssetType.Font)]
    public AssetRef Font { get; set; }

    [Property("Color of what is written on the bar.")]
    public Color TextColor { get; set; } = Color.White;

    internal override void Draw(UiPainter paint, UiPlaced placed)
    {
        paint.Box(placed.Rect, CornerRadius, Color);
        var r = placed.Rect.Inset(Padding);
        float full = Fraction;
        var size = r.Size;
        var part = Direction switch
        {
            UiBarDirection.Left => new UiRect(new Vector2(r.Max.X - size.X * full, r.Min.Y), r.Max),
            UiBarDirection.Up => new UiRect(r.Min, new Vector2(r.Max.X, r.Min.Y + size.Y * full)),
            UiBarDirection.Down => new UiRect(new Vector2(r.Min.X, r.Max.Y - size.Y * full), r.Max),
            _ => new UiRect(r.Min, new Vector2(r.Min.X + size.X * full, r.Max.Y)),
        };
        paint.Box(part, MathF.Max(0, CornerRadius - Padding), LowPercent > 0 && full * 100 <= LowPercent ? LowColor : FillColor);
        var text = ShowText switch
        {
            UiBarText.Value => Format(CurrentValue),
            UiBarText.ValueAndMax => $"{Format(CurrentValue)} / {Format(Max)}",
            UiBarText.Percent => $"{Math.Round(full * 100)} %",
            _ => "",
        };
        paint.Text(0, text, r, size.Y * 0.62f, TextColor, new Vector2(0.5f), wrap: false);
    }
}

/// <summary>A handle the player drags to choose a number.</summary>
[ComponentInfo("UiSlider", Category = "UI", Description = "A slider the player drags to choose a number, such as the volume. \"when … changes\" runs while it moves.")]
public sealed class UiSlider : UiValueElement
{
    [Property("The value at the left end.")]
    public float Min { get; set; }

    [Property("The value moves in steps of this size (0 = any value).", Min = 0)]
    public float Step { get; set; } = 1;

    [Property("Color of the line.")]
    public Color Color { get; set; } = Color.FromBytes(0x3A, 0x42, 0x4E);

    [Property("Color of the line left of the handle.")]
    public Color FillColor { get; set; } = Color.FromBytes(0x2F, 0x6F, 0xDE);

    [Property("Color of the handle.")]
    public Color HandleColor { get; set; } = Color.White;

    internal override float Lowest => Min;
    public override bool IsInteractive => true;

    internal override void PointerDown(UiPlaced placed, Vector2 at, UiInput ui) => Drag(placed, at);
    internal override void PointerHeld(UiPlaced placed, Vector2 at, UiInput ui) => Drag(placed, at);

    internal override void KeyClicked(UiPlaced placed, UiInput ui) { } // Enter doesn't move it

    internal override bool KeyMoved(UiPlaced placed, UiDirection to)
    {
        if (to is not (UiDirection.Left or UiDirection.Right)) return false;
        float before = CurrentValue;
        SetValue(before + (to == UiDirection.Right ? 1 : -1) * (double)(Step > 0 ? Step : (Max - Min) / 20));
        if (Math.Abs(CurrentValue - before) > 1e-6f) RaiseChanged();
        return true;
    }

    private static float Handle(UiRect r) => MathF.Min(r.Size.X, r.Size.Y) / 2;

    private void Drag(UiPlaced placed, Vector2 at)
    {
        float radius = Handle(placed.Rect), width = placed.Rect.Size.X - 2 * radius;
        if (!(width > 0) || !(Max > Min)) return;
        double v = Min + Math.Clamp((at.X - placed.Rect.Min.X - radius) / width, 0, 1) * (double)(Max - Min);
        if (Step > 0) v = Math.Clamp(Min + Math.Round((v - Min) / Step) * Step, Min, Max);
        float before = CurrentValue;
        SetValue(v);
        if (Math.Abs(CurrentValue - before) > 1e-6f) RaiseChanged();
    }

    internal override void Draw(UiPainter paint, UiPlaced placed)
    {
        var r = placed.Rect;
        float radius = Handle(r), y = (r.Min.Y + r.Max.Y) / 2, line = radius * 0.3f, x = r.Min.X + radius + (r.Size.X - 2 * radius) * Fraction;
        paint.Box(new UiRect(new Vector2(r.Min.X, y - line), new Vector2(r.Max.X, y + line)), line, Color);
        paint.Box(new UiRect(new Vector2(r.Min.X, y - line), new Vector2(x, y + line)), line, FillColor);
        var ui = Game?.Get<UiInput>();
        bool used = placed.Enabled && (ui?.Highlighted == this || ui?.Pressed == this);
        float size = radius * (used ? 1 : 0.85f);
        paint.Box(new UiRect(new Vector2(x - size, y - size), new Vector2(x + size, y + size)), size, HandleColor);
    }
}
