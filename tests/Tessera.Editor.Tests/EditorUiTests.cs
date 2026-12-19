using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.SceneEditor;
using Tessera.Editor.VisualScriptEditor;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

[assembly: AvaloniaTestApplication(typeof(Tessera.Editor.Tests.TestApp))]

namespace Tessera.Editor.Tests;

/// <summary>Starts the real editor application without a screen. Drawing uses Skia, so what a view draws can be checked.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Drives the editor's views with real pointer input.</summary>
public sealed class EditorUiTests
{
    private static BlockScriptDocument Script(string body) => BlockScriptDocument.Deserialize("""
        { "formatVersion": 1, "id": "ui.test", "name": "Test",
          "variables": [ { "name": "coins", "default": 0 }, { "name": "bag", "default": [] }, { "name": "friends", "default": ["Ada"] } ],
          "scripts": [ { "event": { "block": "events.whenGameStarts" }, "position": [40, 40], "body": [ BODY ] } ] }
        """.Replace("BODY", body), new IssueList())!;

    private static (Window Window, BlockCanvas Canvas) ShowCanvas(BlockScriptDocument doc)
    {
        var canvas = new BlockCanvas();
        // The canvas starts 200 px from the left, like in the editor, where the palette is there.
        var window = new Window { Width = 900, Height = 500, Content = new Border { Padding = new Thickness(200, 0, 0, 0), Child = canvas } };
        window.Show();
        canvas.SetDocument(doc);
        canvas.ResetView(); // zoom 1, with world (-20, -20) at the top left
        Dispatcher.UIThread.RunJobs();
        return (window, canvas);
    }

    private static Point OnScreen(Point world) => new(world.X + 20 + 200, world.Y + 20);

    private static LInput Input(BlockCanvas canvas, string name) =>
        canvas.Stacks.SelectMany(s => s.Blocks).SelectMany(b => b.Items).Select(i => i.Input).First(i => i?.Name == name)!;

    private static void Click(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void EveryWindow_HasTheProgramIcon()
    {
        var window = new Window();
        window.Show();
        Assert.NotNull(window.Icon);
        window.Close();
    }

    [AvaloniaFact]
    public void ClickingAField_StartsEditingIt()
    {
        var (window, canvas) = ShowCanvas(Script("""{ "block": "variables.change", "inputs": { "variable": "coins", "amount": 1 } }"""));
        LInput? edited = null;
        canvas.EditFieldRequested += (f, _) => edited = f;
        Click(window, OnScreen(Input(canvas, "amount").Bounds.Center));
        Assert.Equal("amount", edited?.Name);
        window.Close();
    }

    [AvaloniaFact]
    public void ClickingAListPicker_OffersOnlyLists()
    {
        var (window, canvas) = ShowCanvas(Script("""{ "block": "lists.add", "inputs": { "item": "key", "list": "bag" } }"""));
        IReadOnlyList<string>? offered = null;
        canvas.ChoiceRequested += (_, options, _) => offered = options;
        Click(window, OnScreen(Input(canvas, "list").Bounds.Center));
        Assert.Equal(["bag", "friends"], offered);
        window.Close();
    }

    [AvaloniaFact]
    public void DraggingABlockOntoThePalette_DeletesIt()
    {
        var doc = Script("""{ "block": "lists.clear", "inputs": { "list": "bag" } }""");
        var (window, canvas) = ShowCanvas(doc);
        var block = canvas.Stacks.First().Blocks[0];
        var from = OnScreen(block.Bounds.TopLeft + new Vector(6, block.Bounds.Height / 2));
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(new Point(210, 250));
        window.MouseMove(new Point(50, 250));
        window.MouseUp(new Point(50, 250), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(doc.Scripts.SelectMany(s => s.Body)); // only the "when game starts" hat is left
        window.Close();
    }

    [AvaloniaFact]
    public void PickingAList_ChangesTheBlock_AndCanBeUndone()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tessera-ui-" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = ProjectCreator.Create(dir, "Game", "blank");
            var file = Path.Combine(project.RootPath, "VisualScripts", "Test.blocks.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, Script("""{ "block": "lists.clear", "inputs": { "list": "bag" } }""").Serialize());
            var workspace = new BlockWorkspace();
            var window = new Window { Width = 1200, Height = 700, Content = workspace };
            window.Show();
            workspace.Attach(new EditorSession(project, new Scene("Main")));
            workspace.Canvas.ResetView();
            Dispatcher.UIThread.RunJobs();

            string? Chosen() => workspace.Current!.Scripts[0].Body[0].Inputs["list"].Literal?.ToString();
            var field = Input(workspace.Canvas, "list").Bounds.Center;
            Click(window, workspace.Canvas.TranslatePoint(new Point(field.X + 20, field.Y + 20), window)!.Value);
            var choices = OpenPopups(window).SelectMany(p => p.GetVisualDescendants()).OfType<ListBox>().Single();
            Assert.Equal(["bag", "friends"], choices.ItemsSource!.Cast<string>());
            choices.SelectedItem = "friends";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("friends", Chosen());
            workspace.Undo();
            Assert.Equal("bag", Chosen());
            window.Close();
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    /// <summary>The content of open flyouts, which Avalonia shows either in the window's overlay or in their own popup.</summary>
    private static IEnumerable<Visual> OpenPopups(Window window)
    {
        if (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window) is { } overlay) yield return overlay;
        foreach (var popup in window.GetVisualDescendants().OfType<Control>()
                     .SelectMany(c => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(c)).OfType<Avalonia.Controls.Primitives.PopupRoot>().Distinct())
            yield return popup;
    }

    [AvaloniaFact]
    public void SceneView_DrawsText_WithoutErrors()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tessera-ui-" + Guid.NewGuid().ToString("N"));
        var errors = new List<string>();
        void OnLog(LogEntry e) { if (e.Level >= LogLevel.Warning) lock (errors) errors.Add(e.Message); }
        Log.Logged += OnLog;
        try
        {
            var project = ProjectCreator.Create(dir, "Game", "blank");
            var scene = new Scene("Main");
            scene.CreateObject("Main Camera").AddComponent(new Camera());
            scene.CreateObject("Title").AddComponent(new TextRenderer { Text = "HELLO", Size = 2, Color = new(1, 0, 0, 1) });
            var view = new SceneViewport();
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            view.Attach(new EditorSession(project, scene));
            Dispatcher.UIThread.RunJobs();

            using var frame = window.CaptureRenderedFrame()!;
            Assert.True(RedPixels(frame) > 500, "The text should be visible in the scene view.");
            Assert.Empty(errors);
            window.Close();
        }
        finally
        {
            Log.Logged -= OnLog;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    private static int RedPixels(Avalonia.Media.Imaging.WriteableBitmap frame)
    {
        using var fb = frame.Lock();
        var row = new byte[fb.RowBytes];
        int r = fb.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 2, count = 0;
        for (int y = 0; y < fb.Size.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(fb.Address + y * fb.RowBytes, row, 0, row.Length);
            for (int x = 0; x < fb.Size.Width; x++)
                if (row[x * 4 + r] > 200 && row[x * 4 + 1] < 40 && row[x * 4 + 2 - r] < 40) count++;
        }
        return count;
    }
}
