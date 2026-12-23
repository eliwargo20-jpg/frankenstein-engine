using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.Updates;
using Tessera.Projects;

namespace Tessera.Editor.Tests;

/// <summary>Projects, controls and settings of a newer version, opened in the real window.</summary>
public sealed class NewerVersionEditorTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-newer-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly GameProject _open, _newer;
    private readonly MainWindow.MainWindow _w;

    public NewerVersionEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
        _open = ProjectCreator.Create(_dir, "Open", "blank");
        _newer = ProjectCreator.Create(_dir, "Later", "blank");
        _w = new MainWindow.MainWindow { Width = 1300, Height = 800 };
        _w.Show();
        Wait(_w.OpenProjectAsync(_open.ProjectFilePath));
    }

    public void Dispose()
    {
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private static void Wait(Task task)
    {
        for (int i = 0; i < 500 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "Did not finish.");
    }

    private Window Dialog(Window? not = null)
    {
        for (int i = 0; i < 400 && (_w.OwnedWindows.Count == 0 || _w.OwnedWindows[0] == not); i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        var dialog = Assert.Single(_w.OwnedWindows);
        dialog.UpdateLayout();
        return dialog;
    }

    private static string Says(Window dialog) => string.Join("\n", dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static void Press(Window dialog, string button)
    {
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Change(string file, Action<JsonObject> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        change(root);
        File.WriteAllText(file, root.ToJsonString());
    }

    private static List<string> Everything(GameProject p) => Directory.EnumerateFileSystemEntries(p.RootPath, "*", SearchOption.AllDirectories).Order()
        .Select(f => f + (File.Exists(f) ? Convert.ToHexString(File.ReadAllBytes(f)) : "")).ToList();

    private EditorSession? Session => (EditorSession?)typeof(MainWindow.MainWindow).GetField("_session", Private)!.GetValue(_w);

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANewerProject_IsNotOpened_AndTheOpenOneStays(bool wholeProject)
    {
        if (wholeProject) Change(_newer.ProjectFilePath, r => { r["formatVersion"] = 2; r["engineVersion"] = "3.1.0"; });
        else Change(Directory.GetFiles(Path.Combine(_newer.RootPath, "Scenes"), "*.scene.json")[0], r => r["formatVersion"] = 2);
        var before = Everything(_newer);
        var was = Session;

        var opening = _w.OpenProjectAsync(_newer.ProjectFilePath);
        var dialog = Dialog();
        var text = Says(dialog);
        Assert.Contains("'Later' was made with a newer version of Frankenstein Engine" + (wholeProject ? " (3.1.0)" : "."), text);
        Assert.Contains(EngineInfo.Version, text);
        Assert.Contains("Nothing in it was changed", text);
        Assert.DoesNotContain("TS1007", text);
        Press(dialog, "OK");
        Wait(opening);

        Assert.Same(was, Session);
        Assert.Equal(before, Everything(_newer));
    }

    private sealed class NoGh : IGitHubCli
    {
        public Task<GitHubCliResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancel) => throw new IOException("There is no internet in this test.");
    }

    [AvaloniaFact]
    public void TheMessage_CanCheckForUpdates()
    {
        typeof(MainWindow.MainWindow).GetField("_updates", Private)!.SetValue(_w, new UpdateService(new NoGh()));
        Change(_newer.ProjectFilePath, r => r["formatVersion"] = 2);
        var opening = _w.OpenProjectAsync(_newer.ProjectFilePath);
        var first = Dialog();
        Press(first, "Check for updates");
        var second = Dialog(not: first);
        Assert.Contains("no internet in this test", Says(second));
        Press(second, "OK");
        Wait(opening);
    }

    [AvaloniaFact]
    public void ANewerEngineWithTheSameFormat_OpensWithoutAQuestion()
    {
        Change(_newer.ProjectFilePath, r => r["engineVersion"] = "99.0.0");
        Wait(_w.OpenProjectAsync(_newer.ProjectFilePath));
        Assert.Equal("Later", Session!.Project.Name);
    }

    private Window OpenControls()
    {
        _w.FindControl<MenuItem>("MenuInputMap")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Dialog();
    }

    private string ControlsFile => Path.Combine(_open.RootPath, "Settings", "input.json");

    [AvaloniaFact]
    public void EditingTheControls_KeepsWhatTheDialogCannotShow()
    {
        File.WriteAllText(ControlsFile, """{ "formatVersion": 1, "gestures": 1, "actions": { "Jump": { "keys": ["Space"], "hold": 0.5 }, "Odd": 7 }, "axes": {} }""");
        var dialog = OpenControls();
        Assert.Contains("Saving keeps it in the file", Says(dialog));
        var name = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Text == "Jump");
        name.Text = "Leap";
        Dispatcher.UIThread.RunJobs();
        Press(dialog, "Save");
        Assert.Empty(_w.OwnedWindows);
        var saved = JsonNode.Parse(File.ReadAllText(ControlsFile))!;
        Assert.Equal(1, (int)saved["gestures"]!);
        Assert.Equal(7, (int)saved["actions"]!["Odd"]!);
        Assert.Equal(0.5, (double)saved["actions"]!["Leap"]!["hold"]!);
        Assert.Null(saved["actions"]!["Jump"]);
    }

    [AvaloniaTheory]
    [InlineData("""{ "formatVersion": 2, "actions": {} }""", "newer version", "OK")]
    [InlineData("""{ "formatVersion": 1, "actions": """, "can't be read", "Cancel")]
    public void ControlsThatCannotBeRead_AreNotReplaced(string json, string says, string button)
    {
        File.WriteAllText(ControlsFile, json);
        var dialog = OpenControls();
        Assert.Contains(says, Says(dialog));
        Press(dialog, button);
        Assert.Empty(_w.OwnedWindows);
        Assert.Equal(json, File.ReadAllText(ControlsFile));
    }

    [AvaloniaFact]
    public void DamagedControls_CanBeStartedOver_WithABackup()
    {
        const string broken = """{ "formatVersion": 1, "actions": """;
        File.WriteAllText(ControlsFile, broken);
        var first = OpenControls();
        Press(first, "Start over with the default controls");
        Press(Dialog(not: first), "Save");
        Assert.Contains("\"Jump\"", File.ReadAllText(ControlsFile));
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(_open.RootPath, ".tessera", "backups"), "input*", SearchOption.AllDirectories), f => File.ReadAllText(f) == broken);
    }

    [AvaloniaFact]
    public void EditorSettings_KeepWhatANewerVersionAdded_AndACopyOfADamagedFile()
    {
        var file = Path.Combine(_dir, "settings.json");
        File.WriteAllText(file, """{ "LeftPanelWidth": 300, "Theme": { "name": "blue" }, "Draw": { "Rulers": true } }""");
        var settings = EditorSettings.Load();
        Assert.Equal(300, settings.LeftPanelWidth);
        settings.Save();
        var saved = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal("blue", (string?)saved["Theme"]!["name"]);
        Assert.True((bool)saved["Draw"]!["Rulers"]!);

        File.WriteAllText(file, "{ \"LeftPanelWidth\": ");
        EditorSettings.Load().Save();
        Assert.Equal("{ \"LeftPanelWidth\": ", File.ReadAllText(file + ".damaged"));
        Assert.Equal(260, EditorSettings.Load().LeftPanelWidth);
    }
}
