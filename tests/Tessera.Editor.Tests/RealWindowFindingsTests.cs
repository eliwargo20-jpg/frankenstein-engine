using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.Backups;
using Tessera.Editor.Debugger;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>Regressions of what testing the Windows editor by hand found: scenes and autosaves that can't be read, and the camera of new 3D scenes.</summary>
public sealed class RealWindowFindingsTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-unreadable-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly GameProject _project;
    private readonly string _sceneFile, _sceneId;
    private readonly MainWindow.MainWindow _w;
    private static Task? _open;

    public RealWindowFindingsTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
        _project = ProjectCreator.Create(_dir, "Game", "blank");
        _sceneId = _project.Settings.StartupScene!;
        var scene = _project.LoadScene(_sceneId, new IssueList())!;
        scene.CreateObject("Hero");
        _project.SaveScene(scene);
        scene.CreateObject("Dragon");
        _sceneFile = _project.FullPath(_project.SaveScene(scene)); // the version with only the hero is now a backup
        _w = new MainWindow.MainWindow { Width = 1300, Height = 800 };
        _w.Show();
    }

    public void Dispose()
    {
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    private EditorSession Session => (EditorSession)typeof(MainWindow.MainWindow).GetField("_session", Private)!.GetValue(_w)!;
    private static void Run() { for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs(); }
    private static string TextOf(Avalonia.Visual of) => string.Join("\n", of.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static void Until(Func<bool> done)
    {
        for (int i = 0; i < 1000 && !done() && _open?.IsFaulted != true; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.Null(_open?.Exception);
        Assert.True(done());
        Run();
    }

    private Window Dialog(string title)
    {
        Until(() => _w.OwnedWindows.Any(o => o.Title == title));
        return _w.OwnedWindows.Single(o => o.Title == title);
    }

    private static void Press(Avalonia.Visual of, string button)
    {
        of.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Run();
    }

    [AvaloniaTheory]
    [InlineData("cut off")]
    [InlineData("empty")]
    [InlineData("zeros")] // what Windows can leave behind when the power goes out
    [InlineData("no id")]
    public void ADamagedScene_IsReported_LeftAlone_AndRestoredFromItsBackup(string damage)
    {
        var good = File.ReadAllText(_sceneFile);
        File.WriteAllText(_sceneFile, damage switch { "cut off" => good[..(good.Length / 2)], "empty" => "", "zeros" => new string('\0', good.Length), _ => good.Replace("\"id\": \"" + _sceneId, "\"was\": \"" + _sceneId) });
        var damaged = File.ReadAllBytes(_sceneFile);
        var open = _open = _w.OpenProjectAsync(_project.ProjectFilePath);
        var told = Dialog("A scene can't be opened");
        Assert.Contains("Scenes/", TextOf(told));
        Assert.Contains("Nothing in it was changed", TextOf(told));

        // Saving what is open instead neither touches the damaged file nor makes the other scene the start scene.
        Session.Save();
        Assert.Equal(damaged, File.ReadAllBytes(_sceneFile));
        Assert.Equal(_sceneId, ProjectLoader.Open(_project.RootPath).Project!.Settings.StartupScene);

        Press(told, "Restore a Backup…");
        var backups = (BackupsWindow)Dialog("Restore a Backup");
        var list = backups.GetVisualDescendants().OfType<ListBox>().First();
        var chosen = Assert.IsType<BackupItem>((list.SelectedItem as Control)?.Tag); // it is selected already
        Assert.EndsWith(Path.GetFileName(_sceneFile), chosen.Target, StringComparison.Ordinal);
        Press(backups, "Restore");
        Until(() => open.IsCompleted);
        Assert.Null(open.Exception);
        Assert.Equal(_sceneId, Session.Scene.Id);
        Assert.NotNull(Session.Scene.FindByName("Hero"));
        Assert.Empty(Session.Project.UnreadableScenes);
    }

    [AvaloniaFact]
    public void TheProblemsTab_ShowsTheProblemsItCounts()
    {
        File.WriteAllText(_sceneFile, "{");
        var open = _open = _w.OpenProjectAsync(_project.ProjectFilePath);
        Press(Dialog("A scene can't be opened"), "Not Now");
        Until(() => open.IsCompleted);
        var bottom = _w.GetVisualDescendants().OfType<BottomPanel>().Single();
        Assert.Contains("Problems (1)", TextOf(bottom));
        Assert.Contains("TS1001", TextOf(bottom));
    }

    /// <summary>The camera of a 2D scene stands in the middle. From there it would not see what is added in 3D.</summary>
    [AvaloniaFact]
    public void ASceneThatBecomes3D_ShowsWhatIsInItsMiddle()
    {
        var open = _open = _w.OpenProjectAsync(_project.ProjectFilePath);
        Until(() => open.IsCompleted);
        var camera = Session.Scene.FindByName("Main Camera")!.Transform!;
        var before = camera.Position;
        void Switch(SceneManagement.SceneDimension d) { typeof(MainWindow.MainWindow).GetMethod("SetDimension", Private)!.Invoke(_w, [d]); Run(); camera = Session.Scene.FindByName("Main Camera")!.Transform!; }
        Switch(SceneManagement.SceneDimension.ThreeD);
        var angle = camera.Rotation.X * MathF.PI / 180;
        var ahead = new System.Numerics.Vector3(0, MathF.Sin(angle), -MathF.Cos(angle));
        var toMiddle = System.Numerics.Vector3.Normalize(-camera.Position);
        Assert.True(System.Numerics.Vector3.Dot(ahead, toMiddle) > 0.99f, $"Looks {ahead}, the middle is {toMiddle}.");
        Switch(SceneManagement.SceneDimension.TwoD);
        Assert.Equal(before, camera.Position);
        Assert.Equal(System.Numerics.Vector3.Zero, camera.Rotation);
    }

    [AvaloniaFact]
    public void ADamagedAutosave_IsReported_AndTheSavedSceneStays()
    {
        var saved = File.ReadAllBytes(_sceneFile);
        var autosave = Path.Combine(_project.InternalPath, "autosave", _sceneId + EngineInfo.SceneExtension);
        Directory.CreateDirectory(Path.GetDirectoryName(autosave)!);
        File.WriteAllText(autosave, "{ \"formatVersion\": 1, \"obj");
        File.SetLastWriteTimeUtc(autosave, DateTime.UtcNow.AddMinutes(1));
        var open = _open = _w.OpenProjectAsync(_project.ProjectFilePath);
        Press(Dialog("Recover unsaved changes?"), "Recover");
        Press(Dialog("Cannot recover"), "OK");
        Until(() => open.IsCompleted);
        Assert.Null(open.Exception);
        Assert.NotNull(Session.Scene.FindByName("Dragon"));
        Assert.False(Session.IsDirty);
        Assert.Equal(saved, File.ReadAllBytes(_sceneFile));
        Assert.True(File.Exists(autosave));
    }
}
