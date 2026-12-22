using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Games are made with blocks only: the editor has no text code view, and nothing written earlier is lost.</summary>
public sealed class BlockOnlyEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-blockonly-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private Window? _window;

    private const string File1 = "VisualScripts/A.blocks.json";

    public BlockOnlyEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _project = ProjectCreator.Create(_dir, "Game");
        var doc = BlockCode.Parse("script \"A\"\nvar score = 0\nwhen gameStarts {\n    score = 1\n}\n").Document!;
        doc.Id = "a";
        Directory.CreateDirectory(Path.GetDirectoryName(_project.FullPath(File1))!);
        File.WriteAllText(_project.FullPath(File1), doc.Serialize());
    }

    public void Dispose()
    {
        _window?.Close();
        Directory.Delete(_dir, true);
    }

    private BlockWorkspace ShowWorkspace()
    {
        var blocks = new BlockWorkspace();
        blocks.Attach(new EditorSession(_project, new Scene("Main")));
        Assert.True(blocks.OpenScriptById("a"));
        _window = new Window { Width = 1000, Height = 600, Content = blocks };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return blocks;
    }

    private static IEnumerable<string> ButtonTexts(ILogical root) =>
        root.GetLogicalDescendants().OfType<ContentControl>().Where(c => c is Button or ToggleButton or TabItem)
            .Select(c => (c as HeaderedContentControl)?.Header as string ?? c.Content as string ?? "").Where(t => t.Length > 0);

    [AvaloniaFact]
    public void BlockWorkspace_HasNoCodeSwitch_ButCanMakeDictionaries()
    {
        var texts = ButtonTexts(ShowWorkspace()).ToList();
        Assert.DoesNotContain(texts, t => t.Contains("Code", StringComparison.OrdinalIgnoreCase) || t.Contains("C#"));
        Assert.Contains("Make a Variable", texts);
        Assert.Contains("Make a List", texts);
        Assert.Contains("Make a Dictionary", texts);
        Assert.Contains(BlockCategories.Dictionaries, texts);
        Assert.Contains(BlockCategories.Vectors, texts);
    }

    [AvaloniaFact]
    public void AnOldTextDraft_ComesBackAsBlocks_AndABrokenOneIsLeftAlone()
    {
        var blocks = ShowWorkspace();
        Assert.True(blocks.RestoreDraft(new Draft(File1 + ".code", "script \"A\"\nvar score = 0\nwhen gameStarts {\n    score = 7\n}\n", DateTime.UtcNow)));
        Assert.True(blocks.IsDirty);
        Assert.Contains("\"value\": 7", blocks.Current!.Serialize());
        blocks.Undo();
        Assert.Contains("\"value\": 1", blocks.Current!.Serialize());

        Assert.False(blocks.RestoreDraft(new Draft(File1 + ".code", "when gameStarts {\n    score = \n", DateTime.UtcNow)));
        Assert.Contains("\"value\": 1", blocks.Current!.Serialize()); // nothing changed; the caller keeps the draft file
    }

    [AvaloniaFact]
    public async Task MainWindow_OpensAnotherScript_WhileAnObjectWithAScriptIsSelected()
    {
        var other = BlockCode.Parse("script \"B\"").Document!;
        other.Id = "b";
        File.WriteAllText(_project.FullPath("VisualScripts/B.blocks.json"), other.Serialize());
        var old = Environment.GetEnvironmentVariable("FRANKENSTEIN_SETTINGS");
        Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", Path.Combine(_dir, "editor-settings.json"));
        try
        {
            var w = new Tessera.Editor.MainWindow.MainWindow(Directory.GetFiles(_project.RootPath, "*.gameproj").Single()) { Width = 1400, Height = 820 };
            _window = w;
            w.Show();
            T? Get<T>(string field) => (T?)typeof(Tessera.Editor.MainWindow.MainWindow).GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w);
            for (int i = 0; i < 100 && Get<EditorSession>("_session") is null; i++) await Task.Delay(50);
            var session = Get<EditorSession>("_session")!;
            var hero = session.Scene.CreateObject("Hero");
            hero.AddComponent(new VisualScript { Script = new Tessera.Core.AssetRef("a") });
            session.Select(hero);
            var tabs = w.FindControl<TabControl>("Workspaces")!;
            tabs.SelectedItem = w.FindControl<TabItem>("TabBlocks");
            Dispatcher.UIThread.RunJobs();
            var blocks = Get<BlockWorkspace>("_blocks")!;
            Assert.Equal("a", blocks.Current!.Id); // switching to the blocks shows the script of the object
            Assert.True(blocks.OpenScriptById("b"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("b", blocks.Current!.Id); // and choosing another one stays
        }
        finally { Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", old); }
    }

    [AvaloniaFact]
    public async Task MainWindow_HasNoCodeWorkspace()
    {
        var old = Environment.GetEnvironmentVariable("FRANKENSTEIN_SETTINGS");
        Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", Path.Combine(_dir, "editor-settings.json"));
        try
        {
            var w = new Tessera.Editor.MainWindow.MainWindow(Directory.GetFiles(_project.RootPath, "*.gameproj").Single()) { Width = 1400, Height = 820 };
            _window = w;
            w.Show();
            for (int i = 0; i < 100 && w.GetType().GetField("_session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w) is null; i++)
                await Task.Delay(50);
            var tabs = w.FindControl<TabControl>("Workspaces")!.Items.OfType<TabItem>().Select(t => t.Header as string).ToList();
            Assert.Contains("Visual Scripts", tabs);
            Assert.DoesNotContain("Code", tabs);
            Assert.DoesNotContain(ButtonTexts(w), t => t.Equals("Code", StringComparison.OrdinalIgnoreCase) || t.Contains("C# Script"));
        }
        finally { Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", old); }
    }
}
