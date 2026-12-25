using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Rendering2D;
using Tessera.VisualScripting;

namespace Tessera.UI;

/// <summary>A box in which characters talk. The block "… says … in … and wait" writes in it letter by letter.</summary>
[ComponentInfo("UiDialogue", Category = "UI", Description = "A box in which characters talk, letter by letter. A click on it, Space, Enter or A on a gamepad goes on. It is hidden until a block uses it.")]
public sealed class UiDialogue : UiBox, IHasText, IHasFont
{
    private float _shown;
    private int _closing;
    private object? _speech;

    public UiDialogue()
    {
        Size = new Vector2(12, 2.4f);
        Anchor = UiAnchor.Bottom;
    }

    [Property("Who is talking (empty = nobody). In the editor this is an example; blocks set it.")]
    public string Speaker { get; set; } = "Name";

    [Property("What is said. In the editor this is an example; blocks set it.", Multiline = true)]
    public string Text { get; set; } = "Hello! Click to go on.";

    [Property("Letter height. The screen is 10 units high.", Min = 0.05)]
    public float TextSize { get; set; } = 0.42f;

    [Property("Font file to use. Import a .ttf or .otf file in Assets. Empty = the built-in font.", AssetType = AssetType.Font)]
    public AssetRef Font { get; set; }

    [Property("Text color.")]
    public Color TextColor { get; set; } = Color.White;

    [Property("Color of the name.")]
    public Color SpeakerColor { get; set; } = Color.FromBytes(0xF2, 0xC1, 0x4E);

    [Property("How many letters appear per second (0 = all at once).", Min = 0)]
    public float LettersPerSecond { get; set; } = 40;

    [Property("Hidden when the game starts, until a block writes in it.")]
    public bool HideAtStart { get; set; } = true;

    public string DisplayText => VariableText.Fill(Text, GameObject, Game);
    public override bool IsInteractive => true;
    public override bool CatchesPointer => true;
    public override bool CanBeChosen => false; // Space and Enter go on by themselves

    /// <summary>True until the player has gone on.</summary>
    public bool IsTalking => _speech is not null;

    /// <summary>How much of the text is written, from 0 to 1.</summary>
    public float Written => _speech is null || LettersPerSecond <= 0 ? 1 : Math.Clamp(_shown / Math.Max(1, DisplayText.Length), 0, 1);

    /// <summary>Shows the box and starts writing.</summary>
    /// <param name="text">What is said.</param>
    /// <param name="speaker">Who says it (empty = nobody).</param>
    /// <param name="by">Whoever wants to know with <see cref="IsSaying"/> when it is over.</param>
    public void Say(string text, string speaker, object? by = null)
    {
        (Text, Speaker) = (text, speaker);
        _shown = 0;
        _closing = 0;
        Visible = true;
        _speech = by ?? new object();
    }

    /// <summary>True while the last speech of <paramref name="by"/> is still in the box. Another one, or hiding the box, ends it.</summary>
    public bool IsSaying(object? by) =>
        by is not null && ReferenceEquals(_speech, by) && Visible && GameObject is { Scene: { } scene } o && scene.IsActiveInHierarchy(o);

    /// <summary>Shows the rest of the text, or ends the speech when all of it is there.</summary>
    public void Advance()
    {
        if (_speech is null) return;
        if (Written < 1) { _shown = float.MaxValue; return; }
        _speech = null;
        _closing = 3; // the next line of a conversation comes within two frames; until then the box stays
    }

    public override void OnStart()
    {
        if (HideAtStart && _speech is null) Visible = false;
    }

    public override void OnUpdate(float deltaTime)
    {
        base.OnUpdate(deltaTime);
        if (_closing > 0 && --_closing == 0 && _speech is null) Visible = false;
        if (_speech is null || Game is not { } game) return;
        if (!Visible) { _speech = null; return; } // hidden by a block
        if (_shown < float.MaxValue) _shown += game.Time.UnscaledDeltaTime * LettersPerSecond;
        if (game.Get<AskPrompt>()?.Current is not null || UiInput.For(game).Typing is not null) return;
        if (UiInput.For(game).GamepadConfirms) { Advance(); return; }
        if (game.Input is ITextInput keys)
        {
            keys.CaptureKeyboard();
            if (keys.WasTextKeyPressed(Key.Space) || keys.WasTextKeyPressed(Key.Enter)) Advance();
        }
    }

    internal override void PointerClicked(UiPlaced placed, Vector2 at) => Advance();

    internal override void Draw(UiPainter paint, UiPlaced placed)
    {
        DrawBox(paint, placed.Rect, Color);
        var r = placed.Rect.Inset(MathF.Max(BorderWidth, 0) + 0.25f);
        if (Speaker.Length > 0)
        {
            float line = TextSize * 1.35f;
            paint.Text(0, Speaker, new UiRect(new Vector2(r.Min.X, r.Max.Y - line), r.Max), TextSize, SpeakerColor, new Vector2(0, 1), wrap: false);
            r = new UiRect(r.Min, r.Max - new Vector2(0, line));
        }
        paint.Text(1, DisplayText, r, TextSize, TextColor, new Vector2(0, 1), part: Written);
        if (_speech is not null && Written >= 1 && Game is { } game && game.Time.FrameCount / 30 % 2 == 0)
            paint.Text(2, "▼", new UiRect(placed.Rect.Min, placed.Rect.Max - new Vector2(0.2f, 0)), 0.3f, TextColor, new Vector2(1, 0), wrap: false);
    }
}
