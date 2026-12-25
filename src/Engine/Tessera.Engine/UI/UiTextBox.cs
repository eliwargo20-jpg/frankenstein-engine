using System.Numerics;
using System.Text;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.UI;

/// <summary>A box the player types in.</summary>
[ComponentInfo("UiTextBox", Category = "UI", Description = "A box the player clicks and types in, such as a name or a code. Enter or a click elsewhere finishes. While typing, keys don't control the game.")]
public sealed class UiTextBox : UiBox, IHasText, IHasFont
{
    private const float RepeatDelay = 0.45f, RepeatEvery = 0.04f;
    private float _repeat, _blink;

    public UiTextBox()
    {
        Size = new Vector2(4, 0.8f);
        Color = Color.FromBytes(0xF5, 0xF5, 0xF5);
    }

    [Property("Text that is in it at the start.")]
    public string Text { get; set; } = "";

    [Property("Pale text shown while it is empty.")]
    public string Hint { get; set; } = "Type here";

    [Property("How many characters fit in.", Min = 1, Max = 1000)]
    public int MaxLength { get; set; } = 30;

    [Property("Letter height. The screen is 10 units high.", Min = 0.05)]
    public float TextSize { get; set; } = 0.42f;

    [Property("Font file to use. Import a .ttf or .otf file in Assets. Empty = the built-in font.", AssetType = AssetType.Font)]
    public AssetRef Font { get; set; }

    [Property("Text color.")]
    public Color TextColor { get; set; } = Color.FromBytes(0x12, 0x12, 0x12);

    [Property("Name of a variable that gets what is typed (empty = none).")]
    public string Variable { get; set; } = "";

    /// <summary>Raised when the player presses Enter.</summary>
    public event Action<UiTextBox>? Submitted;

    public string DisplayText => Text;
    public override bool IsInteractive => true;
    public override bool CatchesPointer => true;

    /// <summary>True while the player is typing in it.</summary>
    public bool IsTyping => Game?.Get<UiInput>()?.Typing == this;

    internal override void PointerDown(UiPlaced placed, Vector2 at, UiInput ui)
    {
        ui.Typing = this;
        _blink = 0;
    }

    internal override void KeyClicked(UiPlaced placed, UiInput ui) => PointerDown(placed, default, ui);

    /// <summary>Takes in this frame's typing. Returns false when the player is done.</summary>
    internal bool Type(ITextInput keys, GameTime time)
    {
        keys.CaptureKeyboard();
        _blink += time.UnscaledDeltaTime;
        var text = new StringBuilder(Text);
        foreach (var r in keys.TypedText.EnumerateRunes())
            if (!Rune.IsControl(r) && text.Length + r.Utf16SequenceLength <= MaxLength) text.Append(r.ToString());
        if (keys.WasTextKeyPressed(Key.Backspace)) { Erase(text); _repeat = RepeatDelay; }
        else if (keys.IsTextKeyDown(Key.Backspace))
            for (_repeat -= time.UnscaledDeltaTime; _repeat <= 0; _repeat += RepeatEvery) Erase(text);
        if (text.ToString() is var now && now != Text)
        {
            Text = now;
            _blink = 0;
            VariableText.Set(GameObject, Game, Variable, BlockValue.Text(now));
            RaiseChanged();
        }
        if (keys.WasTextKeyPressed(Key.Enter)) { Submitted?.Invoke(this); return false; }
        return !keys.WasTextKeyPressed(Key.Escape);
    }

    private static void Erase(StringBuilder text)
    {
        if (text.Length > 0) text.Length -= text.Length > 1 && char.IsLowSurrogate(text[^1]) ? 2 : 1;
    }

    internal override void Draw(UiPainter paint, UiPlaced placed)
    {
        bool typing = IsTyping;
        DrawBox(paint, placed.Rect, Color);
        var r = placed.Rect.Inset(MathF.Max(BorderWidth, 0) + 0.05f);
        r = new UiRect(r.Min + new Vector2(0.12f, 0), r.Max - new Vector2(0.12f, 0));
        if (!(r.Size.X > 0) || !(r.Size.Y > 0)) return;
        var left = new Vector2(0, 0.5f);
        var font = paint.Font;
        float size = MathF.Min(TextSize, r.Size.Y / font.LineHeight);
        if (Text.Length == 0 && !typing) paint.Text(0, Hint, r, size, TextColor with { A = TextColor.A * 0.5f }, left, wrap: false);
        // The end of a long text stays visible: that is where the player types.
        var shown = Text;
        float width = TextLayout.Create(shown, size, font: font).Size.X;
        for (int skip = 1; width > r.Size.X - 0.08f && skip < Text.Length; skip++)
        {
            if (char.IsLowSurrogate(Text[skip])) continue;
            shown = Text[skip..];
            width = TextLayout.Create(shown, size, font: font).Size.X;
        }
        paint.Text(1, shown, r, size, TextColor, left, wrap: false);
        if (typing && _blink % 1 < 0.5f)
        {
            var at = new Vector2(r.Min.X + width + 0.03f, (r.Min.Y + r.Max.Y) / 2);
            paint.Box(new UiRect(at - new Vector2(0, size * 0.55f), at + new Vector2(0.04f, size * 0.55f)), 0, TextColor);
        }
    }
}
