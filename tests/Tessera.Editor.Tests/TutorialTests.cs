using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Editor.Debugger;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.SceneEditor;
using Tessera.Editor.Tutorial;
using Tessera.Editor.VisualScriptEditor;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>
/// Follows "Make your first game" in the real window with the mouse and keyboard. The mouse only goes where the tutorial's
/// frames are, so a step passes only if its frame points at the right thing.
/// </summary>
public sealed class TutorialTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-tutorial-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private MainWindow.MainWindow _w = null!;

    public TutorialTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
    }

    public void Dispose()
    {
        if (_w is not null)
        {
            Set("_closingConfirmed", true);
            _w.Close();
        }
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    // ---- the window

    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private T Get<T>(string field) => (T)typeof(MainWindow.MainWindow).GetField(field, Private)!.GetValue(_w)!;
    private void Set(string field, object? value) => typeof(MainWindow.MainWindow).GetField(field, Private)!.SetValue(_w, value);
    private object? Call(string method, params object?[] args) => typeof(MainWindow.MainWindow).GetMethod(method, Private)!.Invoke(_w, args);

    private EditorSession Session => Get<EditorSession>("_session");
    private BlockWorkspace Blocks => Get<BlockWorkspace>("_blocks");
    private EditorSettings Settings => Get<EditorSettings>("_settings");
    private TutorialBar Bar => _w.FindControl<TutorialBar>("Guide")!;
    private IReadOnlyList<Rect> Frames => _w.FindControl<TutorialHighlight>("Highlight")!.Rects;

    private void Open(double width = 1440, double height = 880)
    {
        _w = new MainWindow.MainWindow { Width = width, Height = height };
        _w.Show();
        Look();
    }

    /// <summary>Lets the window catch up and the tutorial look again.</summary>
    private void Look()
    {
        for (int i = 0; i < 2; i++)
        {
            Dispatcher.UIThread.RunJobs();
            _w.UpdateLayout();
            Call("RefreshTutorial");
        }
    }

    private void At(string step)
    {
        Look();
        Assert.True(Bar.IsVisible);
        Assert.Equal(step, FirstGameTutorial.IdAt((TutorialState)Call("LookAtTutorial", true)!));
    }

    private void Click(Point at)
    {
        _w.MouseMove(at);
        _w.MouseDown(at, MouseButton.Left);
        _w.MouseUp(at, MouseButton.Left);
        Look();
    }

    private void ClickFrame() => Click(Assert.Single(Frames).Center);

    private void Drag(Point from, Point to)
    {
        _w.MouseMove(from);
        _w.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 6; i++) _w.MouseMove(from + (to - from) * i / 6, RawInputModifiers.LeftMouseButton);
        _w.MouseUp(to, MouseButton.Left);
        Look();
    }

    /// <summary>Drags the framed palette block to the framed place, opening its group first when it is scrolled away.</summary>
    private void DragFramedBlock(Point? to = null)
    {
        if (_w.InputHitTest(Frames[0].Center) is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is not null) Click(Frames[0].Center);
        Assert.IsType<BlockPalette>(_w.InputHitTest(Frames[0].Center));
        var from = Frames[0].TopLeft + new Point(12, 9);
        var slot = to is null && Bar.Text.Contains("slot");
        Drag(from, to ?? (slot ? Frames[1].Center : Frames[1].TopLeft + new Point(14, 14)));
    }

    /// <summary>Clicks a number or text slot, types, and presses Enter.</summary>
    private void TypeInFrame(string text)
    {
        ClickFrame();
        _w.KeyTextInput(text);
        _w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Look();
    }

    /// <summary>Clicks the framed key slot and picks from the list that opens.</summary>
    private void ChooseInFrame(string choice)
    {
        LInput? field = null;
        IReadOnlyList<string> offered = [];
        void Asked(LInput f, IReadOnlyList<string> options, Point at) => (field, offered) = (f, options);
        Blocks.Canvas.ChoiceRequested += Asked;
        ClickFrame();
        Blocks.Canvas.ChoiceRequested -= Asked;
        Assert.Contains(choice, offered.Take(6)); // near the top, so nobody has to search for it
        Blocks.Canvas.SetField(field!, choice);
        _w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Look();
    }

    private void Add(string template)
    {
        ClickFrame();
        var add = Assert.IsType<Button>(_w.FindControl<Hierarchy.HierarchyPanel>("Hierarchy")!.AddButton);
        var menu = Assert.IsType<MenuFlyout>(add.Flyout);
        Assert.True(menu.IsOpen);
        menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, template)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        Look();
    }

    /// <summary>Answers the open dialog: types into its first fields and presses a button.</summary>
    private void Answer(string button, params string[] fields)
    {
        Dispatcher.UIThread.RunJobs();
        var dialog = _w.OwnedWindows[^1];
        var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToList();
        for (int i = 0; i < fields.Length; i++) boxes[i].Text = fields[i];
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Look();
    }

    private void DragObjectTo(float x, float y)
    {
        var view = _w.FindControl<SceneViewport>("Viewport")!;
        var to = view.TranslatePoint(view.PlaceOf(new(x, y), 0.5f).Center, _w)!.Value;
        var from = Assert.Single(Frames).Center;
        Click(from);
        Drag(from + new Point(-7, 7), to + new Point(-7, 7)); // beside the arrows of the selected object
    }

    private async Task StartAsync()
    {
        var tutorial = _w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Make Your First Game"));
        Assert.Contains("accent", tutorial.Classes);
        tutorial.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Look();
        Answer("Create", "Test Game", _dir);
        for (int i = 0; i < 100 && Get<EditorSession?>("_session") is null; i++) { await Task.Delay(20); Look(); }
        At("player");
    }

    // ---- the tests

    [AvaloniaFact]
    public async Task FollowingTheFrames_MakesTheWholeGame()
    {
        Open();
        await StartAsync();

        Add("Character");
        At("script");
        ClickFrame(); // Logic
        ClickFrame(); // New Script
        Answer("OK", "Move");
        ClickFrame(); // Attach to Selection
        At("forever");
        DragFramedBlock();
        At("if");
        DragFramedBlock();
        At("key");
        DragFramedBlock();
        At("right");
        ChooseInFrame("Right");
        At("change");
        DragFramedBlock();
        At("speed");
        TypeInFrame("0.1");
        At("left");
        Click(Frames[0].TopLeft + new Point(12, 14)); // the word "if"
        _w.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        Look();
        Assert.Equal(2, Frames.Count);
        Drag(Frames[0].TopLeft + new Point(12, 14), Frames[1].TopLeft + new Point(14, 14));
        ChooseInFrame("Left");
        TypeInFrame("-0.1");
        At("play");

        // The game is another process, so its start and end are reported here the way it reports them.
        Call("TutorialPlayState", PlayState.Playing);
        Assert.Empty(Settings.TutorialDone);
        Call("TutorialPlayState", PlayState.Stopped);
        At("coin");

        ClickFrame(); // Scene
        Add("Coin");
        At("place");
        DragObjectTo(3, 0);
        At("coin-script");
        ClickFrame(); // Logic
        ClickFrame(); // New Script
        Answer("OK", "Coin");
        ClickFrame(); // Attach to Selection
        At("touch");
        var canvas = Blocks.Canvas;
        DragFramedBlock(canvas.TranslatePoint(new Point(60, 220), _w));
        At("score");
        ClickFrame();
        Answer("OK", "score");
        Answer("Scene");
        At("point");
        DragFramedBlock();
        At("vanish");
        DragFramedBlock();
        At("text");
        ClickFrame(); // Scene
        Add("Score Text (on screen)");
        At("more");
        for (int n = 0; n < 2; n++)
        {
            ClickFrame();
            _w.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
            Look();
            DragObjectTo(n == 0 ? 5 : -3, 0);
        }
        At("collect");

        var coins = Session.Scene.Objects.Where(o => o.Tag == "Coin").ToList();
        Assert.Equal(3, coins.Count);
        Assert.Equal(Session.Scene.Objects.Single(o => o.Tag == "Player").Id, (string?)Call("TutorialWatch"));
        void Report(string score) => Call("OnDebugMessage", $$"""{"type":"watch","object":"x","objectName":"Player","exists":true,"variables":[{"name":"score","scope":"scene","kind":"number","value":"{{score}}"}]}""");
        Report("0");
        At("collect");
        Report("1");
        At("export");

        Call("Save");
        var report = ProjectValidator.Validate(Session.Project.RootPath);
        Assert.True(report.IsValid, string.Join("\n", report.Issues));
        Call("TutorialEvent", FirstGameTutorial.Exported, Session);
        At("finished");
        Assert.Equal("You made a game!", Bar.Title);
        Assert.Empty(Frames);
    }

    [AvaloniaFact]
    public async Task UndoingAStep_GoesBackToIt()
    {
        Open();
        await StartAsync();
        Add("Character");
        At("script");
        Session.Undo();
        At("player");
        Session.Redo();
        At("script");
    }

    [AvaloniaFact]
    public async Task Leaving_HidesIt_AndTheHomeScreenGoesOn()
    {
        Open();
        await StartAsync();
        Add("Character");
        _w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Leave Tutorial")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Look();
        Assert.False(Bar.IsVisible);
        Assert.Empty(Frames);
        Assert.False(EditorSettings.Load().TutorialActive);

        var home = Get<HomeView>("_home");
        Call("Navigate", Enum.ToObject(typeof(MainWindow.MainWindow).GetNestedType("Destination", BindingFlags.NonPublic)!, 0));
        Look();
        home.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Continue Your First Game")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Answer("Go On");
        At("script");
    }

    [AvaloniaFact]
    public async Task AfterARestart_ItOffersToOpenTheGame()
    {
        Open();
        await StartAsync();
        Add("Character");
        Call("Save");
        _w.Close();
        Open();
        At("project");
        _w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Open My Game")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 100 && Get<EditorSession?>("_session") is null; i++) { await Task.Delay(20); Look(); }
        At("script");
    }

    [AvaloniaFact]
    public async Task CancellingTheNewProject_StaysAtTheFirstStep()
    {
        Open();
        _w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Make Your First Game")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Answer("Cancel");
        At("project");
        ClickFrame(); // New Project
        Answer("Create", "Second Try", _dir);
        for (int i = 0; i < 100 && Get<EditorSession?>("_session") is null; i++) { await Task.Delay(20); Look(); }
        At("player");
    }

    [AvaloniaFact]
    public async Task InASmallWindow_TheFramesStayInside_AndTheTextIsWhole()
    {
        Open(960, 600);
        await StartAsync();
        Add("Character");
        ClickFrame();
        foreach (var f in Frames) Assert.True(new Rect(_w.ClientSize).Contains(f), $"{f}");
        var text = Bar.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == Bar.Text);
        Assert.True(text.Bounds.Height >= text.DesiredSize.Height - text.Margin.Top - 1);
        Assert.True(Bar.Bounds.Height < 130, $"{Bar.Bounds.Height}");
    }
}
