using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Tessera.Editor.Debugger;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Breakpoints on blocks, what the running game reports shown on the blocks, and the Debugger tab.</summary>
public sealed class BlockDebuggerEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-debugger-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private Window? _window;

    public BlockDebuggerEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _project = ProjectCreator.Create(_dir, "Game");
        var doc = BlockCode.Parse("script \"A\"\nvar score = 0\nwhen gameStarts {\n    score = 1\n    score = 2\n    score = 3\n}\n").Document!;
        doc.Id = "a";
        var file = _project.FullPath("VisualScripts/A.blocks.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, doc.Serialize());
    }

    public void Dispose()
    {
        _window?.Close();
        Directory.Delete(_dir, true);
    }

    private BlockWorkspace Show()
    {
        var blocks = new BlockWorkspace();
        blocks.Attach(new EditorSession(_project, new Scene("Main")));
        Assert.True(blocks.OpenScriptById("a"));
        _window = new Window { Width = 1000, Height = 600, Content = blocks };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return blocks;
    }

    private static LNode Block(BlockWorkspace w, int i) => w.Canvas.Stacks.Single(s => s.Header is not null).Blocks[i];

    [AvaloniaFact]
    public void Breakpoints_AreSetOnStatements_AndReportedByPath()
    {
        var w = Show();
        var changes = 0;
        w.BreakpointsChanged += () => changes++;
        w.ToggleBreakpoint(Block(w, 1));
        Assert.Equal([new BlockLocation("a", "scripts[0].body[1]")], w.Breakpoints());
        w.ToggleBreakpoint(w.Canvas.Stacks.Single(s => s.Header is not null).Header); // a hat can't have one
        w.ToggleBreakpoint(Block(w, 1));
        Assert.Empty(w.Breakpoints());
        Assert.Equal(2, changes);
    }

    [AvaloniaFact]
    public void Breakpoints_FollowTheirBlock_ThroughEditsUndoAndRedo()
    {
        var w = Show();
        w.ToggleBreakpoint(Block(w, 2));
        w.Canvas.Reveal(Block(w, 0).Node!);
        w.DeleteSelected();                       // the block above goes away
        Assert.Equal([new BlockLocation("a", "scripts[0].body[1]")], w.Breakpoints());
        w.Undo();
        Assert.Equal([new BlockLocation("a", "scripts[0].body[2]")], w.Breakpoints());
        w.Redo();
        Assert.Equal([new BlockLocation("a", "scripts[0].body[1]")], w.Breakpoints());
    }

    [AvaloniaFact]
    public void DeletedBlocks_LoseTheirBreakpoint()
    {
        var w = Show();
        w.ToggleBreakpoint(Block(w, 0));
        w.Canvas.Reveal(Block(w, 0).Node!);
        w.DeleteSelected();
        Assert.Empty(w.Breakpoints());
    }

    [AvaloniaFact]
    public void GameReports_AreDrawnOnTheBlocks_AndRevealFindsThem()
    {
        var w = Show();
        var state = new BlockDebugState();
        Assert.True(state.Apply("""{"type":"threads","threads":[{"object":"o1","objectName":"Hero","script":"a","stack":"scripts[0]","at":"scripts[0].body[0]","waiting":true}]}"""));
        Assert.True(state.Apply("""{"type":"paused","reason":"breakpoint","object":"o1","objectName":"Hero","script":"a","scriptName":"A","path":"scripts[0].body[1]","variables":[{"name":"score","scope":"object","kind":"number","value":"1"}]}"""));
        Assert.True(state.Apply("""{"type":"error","objectName":"Hero","script":"a","path":"scripts[0].body[2].inputs.value","message":"Can't divide by zero. The script was stopped."}"""));
        Assert.False(state.Apply("not json"));
        Assert.False(state.Apply("""{"type":"something else"}"""));
        w.ShowDebugState(state);
        var o = w.Canvas.DebugOverlay!;
        Assert.Contains("scripts[0].body[0]", o.Running);
        Assert.Equal("scripts[0].body[1]", o.Paused);
        Assert.True(o.Errors.ContainsKey("scripts[0].body[2].inputs.value"));
        Assert.True(w.RevealBlock("a", "scripts[0].body[2].inputs.value")); // the block holding the failed input
        Assert.Same(Block(w, 2), w.Canvas.Selected);
        Assert.False(w.RevealBlock("missing", "scripts[0].body[0]"));

        state.Apply("""{"type":"resumed"}""");
        w.ShowDebugState(state);
        Assert.Null(w.Canvas.DebugOverlay!.Paused);
        w.ShowDebugState(null);
        Assert.Null(w.Canvas.DebugOverlay);
    }

    [AvaloniaFact]
    public void DebuggerTab_ShowsThePause_TheVariables_AndOnlyUsefulButtons()
    {
        var view = new BlockDebuggerView { ScriptName = id => id == "a" ? "A" : id };
        _window = new Window { Width = 1000, Height = 300, Content = view };
        _window.Show();
        var state = new BlockDebugState();
        view.Show(state, running: false);
        Dispatcher.UIThread.RunJobs();
        Button Btn(string text) => view.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == text);
        Assert.False(Btn("Continue").IsEnabled);
        Assert.False(Btn("Next Block").IsEnabled);
        Assert.False(Btn("Next Frame").IsEnabled);

        state.Apply("""{"type":"paused","reason":"breakpoint","object":"o1","objectName":"Hero","script":"a","scriptName":"A","path":"scripts[0].body[1]","variables":[{"name":"score","scope":"object","kind":"number","value":"1"},{"name":"spot","scope":"global","kind":"vector","value":"(1, 2)"}]}""");
        view.Show(state, running: true);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Btn("Continue").IsEnabled);
        Assert.True(Btn("Next Block").IsEnabled);
        var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.Contains("Stopped at a block of 'A' on 'Hero'"));
        var items = view.GetLogicalDescendants().OfType<ListBox>().SelectMany(l => l.ItemsSource!.Cast<object>()).Select(o => o.ToString()).ToList();
        Assert.Contains("score = 1    (this object)", items);
        Assert.Contains("spot = (1, 2)    (whole game, vector)", items);

        string? revealed = null;
        view.RevealRequested += (s, p) => revealed = s + "|" + p;
        Btn("Show Block").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("a|scripts[0].body[1]", revealed);
    }
}
