using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Editor.Inspector;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>"Start values" in the Inspector: one script, different numbers for every object.</summary>
public sealed class StartValueTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-start-" + Guid.NewGuid().ToString("N"));
    private readonly EditorSession _session;
    private readonly InspectorPanel _panel = new();
    private readonly Window _window;
    private VisualScript Bat => _session.Scene.FindByName("Bat")!.GetComponent<VisualScript>()!; // looked up again: undo makes new objects
    private VisualScript Slime => _session.Scene.FindByName("Slime")!.GetComponent<VisualScript>()!;

    public StartValueTests()
    {
        _session = new EditorSession(ProjectCreator.Create(_dir, "Game", "blank"), new Scene("S"));
        var script = BlockCode.Parse("script \"Enemy\"\nvar health = 10\nvar drops = [\"coin\"]\nscene var score = 0").Document!;
        script.Id = "enemy";
        foreach (var name in new[] { "Bat", "Slime" }) _session.Scene.CreateObject(name).AddComponent(new VisualScript { Script = new AssetRef("enemy") });
        _panel.FindScript = id => id == "enemy" ? script : null;
        _window = new Window { Content = new ScrollViewer { Content = _panel }, Width = 420, Height = 1200 };
        _window.Show();
        _panel.Attach(_session);
    }

    public void Dispose()
    {
        _window.Close();
        Directory.Delete(_dir, true);
    }

    private T Named<T>(string name) where T : Control => _panel.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);
    private void Select(params GameObject[] objects) { _session.Select(objects); Dispatcher.UIThread.RunJobs(); }

    private void Type(string variable, string text)
    {
        var box = Named<TextBox>(variable);
        box.Focus();
        box.SelectAll();
        _window.KeyTextInput(text);
        if (!box.AcceptsReturn) _window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        else _panel.GetVisualDescendants().OfType<TextBox>().First(b => b != box).Focus(); // leaving the field
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Typing_ChangesOnlyThisObject_AndCanBeUndoneOrReset()
    {
        Select(Bat.GameObject!);
        Assert.Equal("10", Named<TextBox>("health").Text);
        Assert.DoesNotContain(_panel.GetVisualDescendants().OfType<TextBox>(), b => AutomationProperties.GetName(b) == "score"); // shared by all objects
        Type("health", "50");
        Assert.Equal(50, Bat.StartValues.Get("health")!.Value.AsNumber());
        Assert.Null(Slime.StartValues.Get("health"));
        Type("drops", "heart");
        Assert.Equal("heart", Assert.Single(Bat.StartValues.Get("drops")!.Value.AsList()!.Items).AsText());

        Named<Button>("Reset health").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Bat.StartValues.Get("health"));
        Assert.Equal("10", Named<TextBox>("health").Text);
        _session.Undo();
        Assert.Equal(50, Bat.StartValues.Get("health")!.Value.AsNumber());
    }

    [AvaloniaFact]
    public void SeveralObjects_KeepTheirOwnValues_UntilOneIsTyped()
    {
        Select(Bat.GameObject!);
        Type("health", "50");
        Select(Bat.GameObject!, Slime.GameObject!);
        Assert.Equal("", Named<TextBox>("health").Text);
        Named<TextBox>("health").Focus();
        Named<TextBox>("drops").Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Slime.StartValues.Get("health"));
        Type("health", "7");
        Assert.Equal((7d, 7d), (Bat.StartValues.Get("health")!.Value.AsNumber(), Slime.StartValues.Get("health")!.Value.AsNumber()));
    }
}
