using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Renaming, deleting and showing variables in the block editor.</summary>
public sealed class VariableToolsEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-vars-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly Scene _scene = new("Main");
    private readonly EditorSession _session;
    private Window? _window;

    public VariableToolsEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _project = ProjectCreator.Create(_dir, "Game");
        foreach (var id in new[] { "a", "b" })
        {
            var doc = BlockCode.Parse($"script \"{id}\"\nvar own = 0\nglobal var score = 0\nwhen gameStarts {{\n    score = 1\n}}\n").Document!;
            doc.Id = id;
            var file = _project.FullPath($"VisualScripts/{id}.blocks.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, doc.Serialize());
        }
        _session = new EditorSession(_project, _scene);
    }

    public void Dispose()
    {
        _window?.Close();
        Directory.Delete(_dir, true);
    }

    private BlockWorkspace ShowWorkspace(string id = "a")
    {
        var blocks = new BlockWorkspace();
        blocks.Attach(_session);
        Assert.True(blocks.OpenScriptById(id));
        _window = new Window { Width = 1200, Height = 900, Content = blocks };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return blocks;
    }

    [AvaloniaFact]
    public void Rename_Everywhere_ChangesBothScriptsAndTheTextsOfTheScene()
    {
        var label = _scene.CreateObject("Label").AddComponent(new TextRenderer { Text = "Score {score}" });
        var blocks = ShowWorkspace();
        Assert.Null(blocks.RenameVariable("score", "points", everywhere: true));
        Assert.Equal("Score {points}", label.Text);
        Assert.Contains("points", blocks.Current!.Serialize());
        Assert.DoesNotContain("score", blocks.Current!.Serialize());
        Assert.True(blocks.OpenScriptById("b"));
        Assert.DoesNotContain("score", blocks.Current!.Serialize());
        blocks.Undo();
        Assert.Contains("score", blocks.Current!.Serialize());
    }

    [AvaloniaFact]
    public void Rename_OnlyHere_LeavesTheOtherScriptAndTheTexts()
    {
        var label = _scene.CreateObject("Label").AddComponent(new TextRenderer { Text = "Score {score}" });
        var blocks = ShowWorkspace();
        Assert.Null(blocks.RenameVariable("score", "points", everywhere: false));
        Assert.Equal("Score {score}", label.Text);
        Assert.True(blocks.OpenScriptById("b"));
        Assert.Contains("score", blocks.Current!.Serialize());
    }

    [AvaloniaFact]
    public void Rename_ToATakenName_ChangesNothing()
    {
        var blocks = ShowWorkspace();
        var before = blocks.Current!.Serialize();
        Assert.Contains("already exists", blocks.RenameVariable("score", "OWN", everywhere: true));
        Assert.Equal(before, blocks.Current!.Serialize());
        Assert.False(blocks.IsDirty);
    }

    [AvaloniaFact]
    public void Delete_CanBeUndone_AndKeepsTheBlocks()
    {
        var blocks = ShowWorkspace();
        blocks.DeleteVariable("score");
        Assert.DoesNotContain(blocks.Current!.Variables, v => v.Name == "score");
        Assert.Single(VariableTools.Uses(blocks.Current!, "score"));
        blocks.Undo();
        Assert.Contains(blocks.Current!.Variables, v => v.Name == "score");
    }

    [AvaloniaFact]
    public void ClickingTheCheckbox_ShowsTheVariable_AndUndoTakesItBack()
    {
        var blocks = ShowWorkspace();
        var palette = blocks.GetVisualDescendants().OfType<BlockPalette>().Single();
        palette.SetFilter("score");
        Dispatcher.UIThread.RunJobs();
        var place = palette.VariableAt("score")!.Value;
        Assert.True(place.Check.Right < place.Block.Left);
        var at = palette.TranslatePoint(place.Check.Center, _window!)!.Value;
        _window!.MouseDown(at, MouseButton.Left);
        _window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(blocks.Current!.Variables.Single(v => v.Name == "score").Show);
        blocks.Undo();
        Assert.False(blocks.Current!.Variables.Single(v => v.Name == "score").Show);
    }

    [AvaloniaFact]
    public async Task RightClick_Rename_AsksForTheName_AndRenamesInThisScriptOnly()
    {
        var blocks = ShowWorkspace();
        var palette = blocks.GetVisualDescendants().OfType<BlockPalette>().Single();
        palette.SetFilter("score");
        Dispatcher.UIThread.RunJobs();
        var at = palette.TranslatePoint(palette.VariableAt("score")!.Value.Block.Center, _window!)!.Value;
        _window!.MouseDown(at, MouseButton.Right);
        _window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var items = Popups().SelectMany(r => r.GetVisualDescendants()).OfType<MenuItem>().ToList();
        Assert.Equal(["Rename variable 'score'…", "Show on the screen while the game runs", "Delete variable 'score'…"], items.Select(m => m.Header as string));
        items[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        var prompt = await Dialog();
        prompt.GetVisualDescendants().OfType<TextBox>().Single().Text = " points ";
        Click(prompt, "OK");
        var where = await Dialog(not: prompt); // the other script shares it
        Click(where, "Only in this script");
        for (int n = 0; n < 50 && blocks.Current!.Variables.All(v => v.Name != "points"); n++) await Task.Delay(10);
        Assert.Contains(blocks.Current!.Variables, v => v.Name == "points");
        Assert.True(blocks.OpenScriptById("b"));
        Assert.Contains(blocks.Current!.Variables, v => v.Name == "score");
    }

    private IEnumerable<Visual> Popups() => _window!.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.OverlayPopupHost>().Cast<Visual>()
        .Concat(_window!.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Select(p => p.Host as Visual).OfType<Visual>()).Distinct();

    private async Task<Window> Dialog(Window? not = null)
    {
        for (int n = 0; n < 100; n++)
        {
            Dispatcher.UIThread.RunJobs();
            if (_window!.OwnedWindows.FirstOrDefault(w => w != not) is { } d) return d;
            await Task.Delay(10);
        }
        throw new TimeoutException("No dialog opened.");
    }

    private static void Click(Window dialog, string text) =>
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}
