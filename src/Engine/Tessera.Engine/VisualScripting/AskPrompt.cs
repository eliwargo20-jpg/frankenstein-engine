using System.Text;
using Tessera.Input;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.VisualScripting;

/// <summary>
/// The box "ask … and wait" opens at the bottom of the screen. One per game: when several scripts ask, the questions
/// come one after the other. While it is open, keys go into the answer instead of controlling the game.
/// </summary>
public sealed class AskPrompt : SceneManagement.ISceneService
{
    /// <summary>Characters an answer can have.</summary>
    public const int MaxLength = 200;
    private const float RepeatDelay = 0.45f, RepeatEvery = 0.04f;

    private sealed record Question(VisualScript Script, ScriptThread Thread, string Text);

    private readonly List<Question> _questions = new();
    private readonly StringBuilder _typed = new();
    private long _frame = -1;
    private float _repeat;

    /// <summary>The last answer the player gave (empty before the first one).</summary>
    public string Answer { get; private set; } = "";
    /// <summary>The question on the screen, or null.</summary>
    public string? Current => _questions.Count > 0 ? _questions[0].Text : null;
    /// <summary>What the player has typed so far.</summary>
    public string Typed => _typed.ToString();

    internal static AskPrompt For(GameServices game)
    {
        if (game.Get<AskPrompt>() is { } p) return p;
        game.Register(p = new AskPrompt());
        return p;
    }

    internal void Ask(VisualScript script, ScriptThread thread, string text) => _questions.Add(new Question(script, thread, text));

    internal bool IsWaiting(ScriptThread? thread) => _questions.Any(q => q.Thread == thread);

    /// <summary>Answers the question on the screen.</summary>
    public void Submit(string answer)
    {
        if (_questions.Count == 0) return;
        Answer = answer;
        _questions.RemoveAt(0);
        _typed.Clear();
    }

    /// <summary>Takes in what was typed. Called by every running script, and does its work once per frame.</summary>
    internal void Update(GameServices game)
    {
        if (_questions.Count == 0 || _frame == game.Time.FrameCount) return;
        _frame = game.Time.FrameCount;
        // The script that asked may have been stopped or its object deleted.
        var first = _questions[0];
        _questions.RemoveAll(q => q.Thread.Done || q.Script.GameObject?.Scene is null);
        if (_questions.Count == 0 || _questions[0] != first) _typed.Clear();
        if (_questions.Count == 0 || game.Input is not ITextInput keys) return;

        keys.CaptureKeyboard();
        foreach (var r in keys.TypedText.EnumerateRunes())
            if (!Rune.IsControl(r) && _typed.Length + r.Utf16SequenceLength <= MaxLength) _typed.Append(r.ToString());
        if (keys.WasTextKeyPressed(Key.Backspace)) { Erase(); _repeat = RepeatDelay; }
        else if (keys.IsTextKeyDown(Key.Backspace))
            for (_repeat -= game.Time.UnscaledDeltaTime; _repeat <= 0; _repeat += RepeatEvery) Erase();
        if (keys.WasTextKeyPressed(Key.Enter)) Submit(_typed.ToString());
    }

    private void Erase()
    {
        if (_typed.Length == 0) return;
        _typed.Length -= _typed.Length > 1 && char.IsLowSurrogate(_typed[^1]) ? 2 : 1;
    }

    internal void Draw(RenderQueue2D queue, long frame)
    {
        if (Current is { } question) queue.AddAskBox(question, Typed, cursor: frame / 30 % 2 == 0);
    }
}
