using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Editor.Debugger;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.Projects;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>The Profiler tab in the real window, with reports like the running game sends them.</summary>
public sealed class ProfilerEditorTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-profiler-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly MainWindow.MainWindow _w;

    public ProfilerEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        foreach (var id in new[] { "enemy", "hero" })
        {
            var doc = BlockCode.Parse($"script \"{id}\"\nwhen gameStarts {{\n    wait 1\n}}\n").Document!;
            doc.Id = id;
            SafeFile.WriteAllText(project.FullPath($"VisualScripts/{id}.blocks.json"), doc.Serialize());
        }
        _w = new MainWindow.MainWindow { Width = 1300, Height = 800 };
        _w.Show();
        var open = _w.OpenProjectAsync(project.ProjectFilePath);
        for (int i = 0; i < 2000 && !open.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        Assert.True(open.IsCompletedSuccessfully);
    }

    public void Dispose()
    {
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private T Get<T>(string field) => (T)typeof(MainWindow.MainWindow).GetField(field, Private)!.GetValue(_w)!;
    private BottomPanel Bottom => _w.FindControl<BottomPanel>("Bottom")!;
    private ProfilerView View => Bottom.Profiler;
    private EditorSession Session => Get<EditorSession>("_session");

    private static ProfileReport Report(double scripts = 2, params ProfileItem[] items) => new(30, 16.7, scripts, 1, 0.5, 1.5, 0.25, 1, 9, "Enemy Brain", 6, items);
    private static ProfileCounts Counts(params (string, string, int)[] touching) => new(120, 40, 900, 30, 25, 130, 4, 55, touching);
    private static ProfileItem Item(ProfileKind kind, string id, string name = "Name") => new(kind, id, name, 1.5, 6, 12, "Enemy 3");

    private string Texts() => string.Join("\n", View.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));
    private ListBox List(int i) => View.GetVisualDescendants().OfType<ListBox>().ElementAt(i);
    private Button Hold => View.GetVisualDescendants().OfType<Button>().First();
    private static void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private static string OpenScript(BlockWorkspace blocks)
    {
        var current = typeof(BlockWorkspace).GetField("_current", Private)!.GetValue(blocks)!;
        var member = current.GetType().GetProperty("Doc", Private | BindingFlags.Public)?.GetValue(current) ?? current.GetType().GetField("Doc", Private | BindingFlags.Public)!.GetValue(current);
        return ((BlockScriptDocument)member!).Id;
    }

    private void Open()
    {
        typeof(MainWindow.MainWindow).GetMethod("ShowProfiler", Private)!.Invoke(_w, null);
        Dispatcher.UIThread.RunJobs();
        View.SetRunning(true, false);
    }

    [AvaloniaFact]
    public void Tab_ShowsTheParts_TheNames_AndTheCounts()
    {
        Open();
        Assert.True(Bottom.IsProfilerOpen);
        Assert.Equal("Measuring…", View.Status);
        Assert.False(Hold.IsEnabled);
        View.Show(Report(2, Item(ProfileKind.Script, "enemy", "Enemy Brain")), Counts(("x", "Floor", 9)));
        Dispatcher.UIThread.RunJobs();
        var text = Texts();
        foreach (var expected in new[] { "2.00 ms", "11.45 ms", "Enemy Brain", "Floor: 9", "120 objects", "900 particles", "25 contacts", "6.00 ms" }) Assert.Contains(expected, text);
        Assert.StartsWith("60 frames a second. The game works 5.25 ms", View.Status);
        Assert.DoesNotContain("waits", View.Status);
        View.Show(Report() with { FrameMs = 40 }, Counts());
        Assert.Contains("waits 34.75 ms: for the graphics card", View.Status);
        View.Show(Report(20) with { FrameMs = 60, PhysicsSteps = 3.6 }, Counts()); // much work, but only because the frames are long
        Assert.DoesNotContain("smoothly", View.Status);
        Assert.Contains("The physics runs 3.6 times in each frame", View.Status);
        View.Show(Report(20) with { FrameMs = 24 }, Counts());
        Assert.Contains("can't run smoothly", View.Status);
        if (Environment.GetEnvironmentVariable("ZZSHOT") is { Length: > 0 } shot)
        {
            View.Show(Report(2, Item(ProfileKind.Script, "enemy", "Enemy Brain"), Item(ProfileKind.Effect, "f", "Fire")), Counts(("x", "Floor", 9), ("y", "Player", 3)));
            Dispatcher.UIThread.RunJobs();
            _w.CaptureRenderedFrame()!.Save(shot);
        }
    }

    [AvaloniaFact]
    public void HoldNumbers_KeepsThem_AndANewGameStartsOver()
    {
        Open();
        var first = Report();
        View.Show(first, Counts());
        Click(Hold);
        View.Show(Report(9), Counts());
        Assert.Same(first, View.Report);
        Assert.StartsWith("On hold.", View.Status);
        Click(Hold);
        View.Show(Report(9), Counts());
        Assert.NotSame(first, View.Report);
        View.SetRunning(true, true);
        Assert.StartsWith("The game is paused.", View.Status);
        View.SetRunning(false, false);
        Assert.StartsWith("The game has stopped.", View.Status);
        View.SetRunning(true, false);
        Assert.Null(View.Report);
    }

    [AvaloniaFact]
    public void ClickingAName_ShowsTheScript_OrTheObject()
    {
        var body = Session.CreateObject("Ball", null, _ => { });
        Session.Select((GameObject?)null);
        Open();
        View.Show(Report(2, Item(ProfileKind.Script, "enemy"), Item(ProfileKind.Script, "hero"), Item(ProfileKind.Body, body.Id), Item(ProfileKind.Script, "gone")), Counts((body.Id, "Ball", 2), ("copy", "Copy", 1)));
        Dispatcher.UIThread.RunJobs();
        var blocks = Get<BlockWorkspace>("_blocks");
        foreach (var (row, script) in new[] { (1, "hero"), (0, "enemy"), (1, "hero") })
        {
            List(0).SelectedIndex = row;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(script, OpenScript(blocks));
            Assert.Equal(-1, List(0).SelectedIndex);
        }
        List(0).SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Assert.Same(body, Session.Selected);
        List(0).SelectedIndex = 3; // a script that was deleted: says so
        Session.Select((GameObject?)null);
        List(1).SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Same(body, Session.Selected);
        List(1).SelectedIndex = 1; // an object made while the game ran: nothing to select, no error
        Dispatcher.UIThread.RunJobs();
        Assert.Same(body, Session.Selected);
    }

    [AvaloniaFact]
    public void OtherTabs_StillOpenByName()
    {
        int changes = 0;
        Bottom.TabChanged += () => changes++;
        Open();
        Bottom.ShowAssets();
        Dispatcher.UIThread.RunJobs();
        Assert.False(Bottom.IsProfilerOpen);
        Assert.True(Bottom.Assets.IsAttachedToVisualTree());
        Bottom.SetBuildOutput("built", focus: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(Bottom.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "built" && t.IsEffectivelyVisible);
        Assert.Equal(3, changes);
    }

    [AvaloniaFact]
    public void Play_LeavesTheProfilerOpen_AndOtherwiseShowsTheConsole()
    {
        Open();
        Bottom.ShowForPlay();
        Assert.True(Bottom.IsProfilerOpen);
        Bottom.ShowAssets();
        Bottom.ShowForPlay();
        Dispatcher.UIThread.RunJobs();
        Assert.False(Bottom.IsProfilerOpen);
        Assert.False(Bottom.Assets.IsAttachedToVisualTree());
    }

    /// <summary>Acceptance test 11, the editor's side: a long report is shown quickly enough to keep the editor smooth.</summary>
    [AvaloniaFact]
    public void ALongReport_IsShownQuickly()
    {
        Open();
        var items = Enumerable.Range(0, 160).Select(i => Item((ProfileKind)(i % 4), "s" + i, "Name " + i)).ToArray();
        double least = double.MaxValue;
        for (int i = 0; i < 6; i++)
        {
            long from = Stopwatch.GetTimestamp();
            View.Show(Report(2, items), Counts(("x", "Floor", 9)));
            Dispatcher.UIThread.RunJobs();
            least = Math.Min(least, Stopwatch.GetElapsedTime(from).TotalMilliseconds);
        }
        Assert.True(least < 100, $"Showing a report took {least:0.0} ms.");
    }
}
