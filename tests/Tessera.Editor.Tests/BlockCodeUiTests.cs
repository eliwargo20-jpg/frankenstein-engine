using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Tessera.Core;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Switching a script between blocks and code in the real workspace, with real typing.</summary>
public sealed class BlockCodeUiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-code-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly BlockWorkspace _blocks = new();
    private readonly Window _window;

    private const string File1 = "VisualScripts/A.blocks.json", File2 = "VisualScripts/B.blocks.json";

    public BlockCodeUiTests()
    {
        Directory.CreateDirectory(_dir);
        _project = ProjectCreator.Create(_dir, "Game");
        Write(File1, "script \"A\"\nvar score = 0\nwhen gameStarts {\n    score = 1\n}\n", "a");
        Write(File2, "script \"B\"\nwhen gameStarts {\n    stop\n}\n", "b");
        _blocks.Attach(new EditorSession(_project, new Scene("Main")));
        Assert.True(_blocks.OpenScriptById("a"));
        _window = new Window { Width = 1000, Height = 600, Content = _blocks };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
    }

    public void Dispose()
    {
        _window.Close();
        Directory.Delete(_dir, true);
    }

    private void Write(string file, string code, string id)
    {
        var doc = BlockCode.Parse(code).Document!;
        doc.Id = id;
        doc.Scripts[0].Position = new(300, 200);
        Directory.CreateDirectory(Path.GetDirectoryName(_project.FullPath(file))!);
        File.WriteAllText(_project.FullPath(file), doc.Serialize());
    }

    private BlockScriptDocument Saved(string file) => BlockScriptDocument.Deserialize(File.ReadAllText(_project.FullPath(file)), new IssueList())!;

    /// <summary>Puts the caret behind a piece of the text and types there.</summary>
    private void TypeAfter(string at, string text)
    {
        Dispatcher.UIThread.RunJobs(); // a view that was just shown gets its parts here
        var editor = _blocks.Code.TextEditor;
        editor.CaretOffset = editor.Text.IndexOf(at, StringComparison.Ordinal) + at.Length;
        editor.TextArea.Focus();
        _window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void CodeAndBlocks_ShowTheSameProgram_InBothDirections()
    {
        Assert.True(_blocks.SetCodeMode(true));
        Assert.Contains("score = 1", _blocks.Code.Text);
        Assert.False(_blocks.IsDirty);

        TypeAfter("score = 1", "5");
        Assert.True(_blocks.IsDirty); // at once, also before the text was read
        Assert.True(_blocks.SetCodeMode(false));
        var set = _blocks.Canvas.Stacks.Single(s => s.Script is not null).Script!.Body[0];
        Assert.Equal(15, set.Inputs["value"].Literal!.Value.AsNumber());
        Assert.Equal(new System.Numerics.Vector2(300, 200), _blocks.Current!.Scripts[0].Position);

        // A change made with blocks shows up in the code.
        _blocks.Canvas.SetField(_blocks.Canvas.Stacks.SelectMany(s => s.Blocks).SelectMany(b => b.Items).Select(i => i.Input).First(i => i?.Name == "value")!, "7");
        Assert.True(_blocks.SetCodeMode(true));
        Assert.Contains("score = 7", _blocks.Code.Text);

        Assert.True(_blocks.SaveAll());
        Assert.False(_blocks.IsDirty);
        Assert.Equal(7, Saved(File1).Scripts[0].Body[0].Inputs["value"].Literal!.Value.AsNumber());
    }

    [AvaloniaFact]
    public void AllTypingInCode_IsOneUndoStepForTheBlocks()
    {
        var before = _blocks.Current!.Serialize();
        _blocks.SetCodeMode(true);
        TypeAfter("score = 1", "2");
        _blocks.Code.Flush();
        TypeAfter("score = 12", "3");
        _blocks.Undo(); // in code mode this is the undo of the text
        _blocks.Code.Flush();
        Assert.DoesNotContain("123", _blocks.Code.Text);
        _blocks.Redo();
        _blocks.SetCodeMode(false);
        var after = _blocks.Current!.Serialize();
        Assert.Contains("123", after);
        _blocks.Undo();
        Assert.Equal(before, _blocks.Current!.Serialize());
        Assert.False(_blocks.IsDirty);
        Assert.False(_blocks.CanUndo);
        _blocks.Redo();
        Assert.Equal(after, _blocks.Current!.Serialize());
    }

    [AvaloniaFact]
    public void BrokenCode_IsNeverLost_AndTheBlocksKeepTheLastWorkingVersion()
    {
        var saved = File.ReadAllText(_project.FullPath(File1));
        _blocks.SetCodeMode(true);
        TypeAfter("score = 1", " +");
        var broken = _blocks.Code.Text;

        Assert.False(_blocks.SetCodeMode(false)); // stays in code and says why
        Assert.True(_blocks.CodeMode);
        Assert.Contains("Fix line", _blocks.Code.Message);

        // Saving keeps the text open and the file as it was.
        _blocks.SaveAll();
        Assert.True(_blocks.IsDirty);
        Assert.Equal(saved, File.ReadAllText(_project.FullPath(File1)));

        // Another script and back.
        _blocks.OpenScriptById("b");
        Assert.Contains("script \"B\"", _blocks.Code.Text);
        Assert.Null(_blocks.Code.Message);
        _blocks.OpenScriptById("a");
        Assert.Equal(broken, _blocks.Code.Text);
        Assert.NotNull(_blocks.Code.Message);

        // After a crash it is still there.
        var drafts = new DraftStore(_project);
        _blocks.SaveDrafts(drafts);
        var draft = Assert.Single(drafts.Find());
        var again = new BlockWorkspace();
        again.Attach(new EditorSession(_project, new Scene("Main")));
        Assert.True(again.RestoreDraft(draft));
        Assert.True(again.CodeMode);
        Assert.Equal(broken, again.Code.Text);

        // Fixing it makes everything normal again, and the draft goes away.
        TypeAfter("score = 1 +", " 2");
        Assert.True(_blocks.SetCodeMode(false));
        Assert.Equal("math.add", _blocks.Current!.Scripts[0].Body[0].Inputs["value"].Node!.Block);
        _blocks.SaveAll();
        _blocks.SaveDrafts(drafts);
        Assert.Empty(drafts.Find());
    }

    [AvaloniaFact]
    public void CuttingAnEventAndPastingItBack_KeepsItsPlaceOnTheCanvas()
    {
        _blocks.SetCodeMode(true);
        var id = _blocks.Current!.Scripts[0].Id;
        var text = _blocks.Code.Text;
        _blocks.Code.Replace(text[..text.IndexOf("when", StringComparison.Ordinal)]);
        _blocks.Code.Flush();
        Assert.Empty(_blocks.Current!.Scripts);
        _blocks.Undo();
        Assert.True(_blocks.SetCodeMode(false));
        Assert.Equal(id, _blocks.Current!.Scripts[0].Id);
        Assert.False(_blocks.IsDirty);
        Assert.False(_blocks.CanUndo);
    }

    [AvaloniaFact]
    public void Typing_IndentsAndSuggests()
    {
        _blocks.SetCodeMode(true);
        TypeAfter("score = 1", "");
        foreach (var line in new[] { "forever {", "mov" })
        {
            _window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            foreach (var c in line) _window.KeyTextInput(c.ToString());
        }
        Assert.Contains("    forever {\n        mov", _blocks.Code.Text.ReplaceLineEndings("\n"));
        var at = _blocks.Code.Text.IndexOf("        mov", StringComparison.Ordinal) + 8;
        var steps = _blocks.Code.Suggestions(at).Cast<BlockCodeView.Suggestion>().ToList();
        Assert.Contains(steps, s => s.Code == "movement.moveBy(dx: 1, dy: 0)");
        Assert.Contains(steps, s => s.Code == "score = ");
        Assert.DoesNotContain(steps, s => s.Text == "movement.x"); // a value is not a step

        _blocks.Code.Load("var score = 0\nwhen \nwhen gameStarts {\n    score = \n    debug.log(\"in text\")\n    // note\n}\n");
        _blocks.Code.Program = _blocks.Current;
        List<string> At(string after) => _blocks.Code.Suggestions(_blocks.Code.Text.IndexOf(after, StringComparison.Ordinal) + after.Length).Select(s => s.Text).ToList();
        Assert.Contains("keyPressed", At("= 0\nwhen "));
        Assert.Contains("movement.x", At("score = \n"[..8] + ""));
        Assert.Empty(At("in te"));
        Assert.Empty(At("// no"));
        Assert.Contains("when gameStarts", At("}\n"));
    }

    /// <summary>Every suggestion gives code without mistakes, so none of them misleads.</summary>
    [AvaloniaFact]
    public void EverySuggestion_IsValidCode()
    {
        foreach (var (before, after) in new[] { ("", ""), ("when ", ""), ("when gameStarts {\n    ", "\n}"), ("when gameStarts {\n    score = ", "\n}") })
        {
            var start = "var score = 0\nvar items = []\n" + before;
            _blocks.Code.Load(start + after);
            _blocks.Code.Program = _blocks.Current;
            var all = _blocks.Code.Suggestions(start.Length).Cast<BlockCodeView.Suggestion>().ToList();
            Assert.True(all.Count > 5);
            foreach (var s in all.Where(s => s.Text is not ("and" or "or" or "not" or "return")))
            {
                var code = s.Code.EndsWith("= ", StringComparison.Ordinal) ? s.Code + "1" : s.Code;
                var r = BlockCode.Parse(start + code + after);
                Assert.True(r.Document is not null && !r.HasErrors, $"{s.Text}: {code}\n{string.Join("\n", r.Issues)}");
            }
        }
    }

    [AvaloniaFact]
    public void Words_AreExplained()
    {
        _blocks.SetCodeMode(true);
        string? Help(string word) => _blocks.Code.Explain(_blocks.Code.Text.IndexOf(word, StringComparison.Ordinal));
        Assert.Contains("when game", BlockLibrary.Default.Get("events.whenGameStarts")!.Label);
        Assert.Contains("Runs once", Help("gameStarts"));
        Assert.Contains("Variable of this object", Help("score ="));
        TypeAfter("score = 1", "\nscor = 2");
        _blocks.Code.Flush();
        Assert.Contains("Did you mean score?", Help("scor = 2"));
    }

    [AvaloniaFact]
    public void Formatting_TidiesTheText_AndCanBeUndone()
    {
        _blocks.SetCodeMode(true);
        TypeAfter("score = 1", "\nmovement.moveBy( 1,2 ) // go");
        var typed = _blocks.Code.Text;
        _blocks.Code.Flush();
        var button = _window.GetLogicalButton("Format");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("    // go\n    movement.moveBy(dx: 1, dy: 2)", _blocks.Code.Text);
        _blocks.Undo();
        Assert.Equal(typed, _blocks.Code.Text);
    }
}

internal static class LogicalTree
{
    public static Button GetLogicalButton(this Window window, string text) =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<Button>().Single(b => b.Content as string == text);
}
