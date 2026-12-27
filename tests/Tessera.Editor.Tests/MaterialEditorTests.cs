using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.Materials;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;
using Tessera.Rendering3D;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>A material from the button in the Inspector to the scene on disk, in the real window.</summary>
public sealed class MaterialEditorTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-matwin-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private readonly GameProject _project;
    private readonly MainWindow.MainWindow _w;

    public MaterialEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
        _project = ProjectCreator.Create(_dir, "Game", "3d");
        _w = new MainWindow.MainWindow { Width = 1400, Height = 850 };
        _w.Show();
        Wait(_w.OpenProjectAsync(_project.ProjectFilePath));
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
    private static void Wait(Task task)
    {
        for (int i = 0; i < 1000 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "Did not finish.");
        Run();
    }

    private Button InInspector(string label) => _w.Inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);

    [AvaloniaFact]
    public void ANewMaterial_IsMadeUsedChangedAndSaved()
    {
        var box = Session.CreateObject("Crate", null, o => o.AddComponent(new MeshRenderer()));
        Run();
        MaterialWindow? shown = null;
        int times = 0;
        _w.AskMaterialName = name => { Assert.Equal("Crate", name); return Task.FromResult<string?>("Old Wood"); };
        _w.ShowMaterialWindow = w =>
        {
            shown = w;
            times++;
            w.Show();
            Run();
            if (times > 1) return Task.CompletedTask; // only looked at
            w.GetVisualDescendants().OfType<Slider>().Single(s => Avalonia.Automation.AutomationProperties.GetName(s) == "Metal").Value = 80;
            Run();
            Assert.True(w.Save());
            return Task.CompletedTask;
        };
        InInspector("New…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 400 && times == 0; i++) { Run(); Thread.Sleep(5); }
        Run();
        Assert.Contains("Old Wood", shown!.Title);
        shown.Close();
        var made = MaterialLibrary.Load(_project.RootPath, new IssueList()).All.Single(m => m.Name == "Old Wood");
        Assert.Equal(0.8f, made.Metallic);
        Assert.Equal(made.Id, box.GetComponent<MeshRenderer>()!.Material.Id);

        InInspector("Edit…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 400 && times == 1; i++) { Run(); Thread.Sleep(5); }
        Assert.Equal(0.8f, shown!.Material.Metallic);
        shown.Close();

        Session.Undo(); // the object is plain again, and the file stays
        Assert.True(Session.Scene.Find(box.Id)!.GetComponent<MeshRenderer>()!.Material.IsEmpty);
        Assert.True(File.Exists(_project.FullPath("Materials/Old Wood.material.json")));
    }
}
