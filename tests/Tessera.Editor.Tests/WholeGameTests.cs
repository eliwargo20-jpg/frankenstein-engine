using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Drawings;
using Tessera.Editor.Drawings;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.EntityComponentSystem;
using InputState = Tessera.Input.InputState;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.UI;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>
/// Whole workflows through the real window: opening, editing, saving, closing, reopening and running a game. Set FRANKENSTEIN_AUDIT_OUT to a
/// folder to keep the made projects (docs: FUNCTIONALITY_AUDIT.md).
/// </summary>
public sealed class WholeGameTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-whole-" + Guid.NewGuid().ToString("N"));
    private readonly (string Name, string? Old)[] _environment;
    private MainWindow.MainWindow? _w;

    public WholeGameTests()
    {
        Directory.CreateDirectory(_dir);
        _environment = new[] { ("FRANKENSTEIN_SETTINGS", "settings.json"), ("TESSERA_TRUST_FILE", "trust.json"), ("FRANKENSTEIN_SAVES", "saves"), ("FRANKENSTEIN_NO_UPDATE_CHECK", "1") }
            .Select(v =>
            {
                var old = Environment.GetEnvironmentVariable(v.Item1);
                Environment.SetEnvironmentVariable(v.Item1, v.Item2 == "1" ? "1" : Path.Combine(_dir, v.Item2));
                return (v.Item1, old);
            }).ToArray();
    }

    public void Dispose()
    {
        CloseWindow();
        foreach (var (name, old) in _environment) Environment.SetEnvironmentVariable(name, old);
        Directory.Delete(_dir, true);
    }

    // ---- the window

    private T Get<T>(string field) => (T)typeof(MainWindow.MainWindow).GetField(field, Private)!.GetValue(_w)!;
    private EditorSession Session => Get<EditorSession>("_session");
    private BlockWorkspace Blocks => Get<BlockWorkspace>("_blocks");

    private void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        _w!.CaptureRenderedFrame()?.Dispose();
        Dispatcher.UIThread.RunJobs();
    }

    private void Open(string project)
    {
        _w = new MainWindow.MainWindow { Width = 1440, Height = 880 };
        _w.Show();
        var task = _w.OpenProjectAsync(project);
        for (int i = 0; i < 2000 && !task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(task.IsCompletedSuccessfully, task.Exception?.ToString() ?? "Did not open.");
        Settle();
    }

    private void CloseWindow()
    {
        if (_w is null) return;
        typeof(MainWindow.MainWindow).GetField("_closingConfirmed", Private)!.SetValue(_w, true);
        _w.Close();
        _w = null;
    }

    private T Named<T>(string name) where T : Control => _w!.GetVisualDescendants().OfType<T>().First(c => (AutomationProperties.GetName(c) == name || (c as Button)?.Content as string == name) && c.IsEffectivelyVisible);
    private void Click(Button b) { Assert.True(b.IsEffectivelyEnabled); b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Settle(); }
    private void Tab(string tab) { _w!.FindControl<TabControl>("Workspaces")!.SelectedItem = _w.FindControl<TabItem>(tab); Settle(); }
    private void Press(PhysicalKey key, RawInputModifiers mod) { _w!.KeyPressQwerty(key, mod); _w.KeyReleaseQwerty(key, mod); Settle(); }
    private void SaveAll() { Press(PhysicalKey.S, RawInputModifiers.Control); }

    private void Drag(Point from, Point to)
    {
        _w!.MouseMove(from);
        _w.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 6; i++) _w.MouseMove(from + (to - from) * i / 6, RawInputModifiers.LeftMouseButton);
        _w.MouseUp(to, MouseButton.Left);
        Settle();
    }

    private static Dictionary<string, string> Files(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Where(f => !f.StartsWith(".tessera/", StringComparison.Ordinal))
        .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, f)))));

    private static void Copy(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(from, f);
            if (rel.StartsWith(".tessera", StringComparison.Ordinal) || rel.StartsWith("Builds", StringComparison.Ordinal)) continue;
            var t = Path.Combine(to, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t, true);
        }
    }

    private static void Keep(string project)
    {
        if (Environment.GetEnvironmentVariable("FRANKENSTEIN_AUDIT_OUT") is { Length: > 0 } dir) Copy(project, Path.Combine(dir, Path.GetFileName(project)));
    }

    private static string Example(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "examples", name))) return Path.Combine(d.FullName, "examples", name);
        throw new DirectoryNotFoundException(name);
    }

    // ---- the workflows

    [AvaloniaFact]
    public void CrimsonCircle_IsOpenedEditedSavedClosedReopenedAndPlayed()
    {
        var root = Path.Combine(_dir, "CrimsonCircleBlocks");
        Copy(Example("CrimsonCircleBlocks"), root);
        var project = Directory.GetFiles(root, "*.gameproj").Single();
        var before = Files(root);
        var clock = Stopwatch.StartNew();
        Open(project);
        Console.WriteLine($"Opening took {clock.ElapsedMilliseconds} ms");
        Tab("TabBlocks");
        foreach (var id in Blocks.ScriptIds.ToList()) { Assert.True(Blocks.OpenScriptById(id)); Settle(); }

        SaveAll(); // nothing was changed: the scene may only get its default values written out
        var saved = Files(root);
        Assert.All(saved.Where(f => before[f.Key] != f.Value), f => Assert.EndsWith(".scene.json", f.Key, StringComparison.Ordinal));
        static string Scene(string file) => new SceneSerializer().Serialize(new SceneSerializer().Deserialize(File.ReadAllText(file), new IssueList())!);
        foreach (var f in Directory.GetFiles(Path.Combine(root, "Scenes"))) Assert.Equal(Scene(Path.Combine(Example("CrimsonCircleBlocks"), "Scenes", Path.GetFileName(f))), Scene(f));
        SaveAll();
        Assert.Equal(saved, Files(root));
        before = saved;

        // Change the number of a "wait" block by clicking it and typing.
        var (script, wait) = Blocks.Documents.SelectMany(d => d.AllNodes().Where(n => n.Block == "logic.wait" && n.Inputs.TryGetValue("seconds", out var a) && a.Node is null).Select(n => (d.Id, n))).First();
        Assert.True(Blocks.OpenScriptById(script));
        Settle();
        var node = Blocks.Current!.AllNodes().First(n => n.Path == wait.Path);
        Blocks.Canvas.Reveal(node);
        Settle();
        var at = Blocks.Canvas.TranslatePoint(Blocks.Canvas.PlaceOf(node, "seconds")!.Value.Center, _w!)!.Value;
        _w!.MouseDown(at, MouseButton.Left);
        _w.MouseUp(at, MouseButton.Left);
        Settle();
        _w.KeyTextInput("0.77");
        Press(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(Blocks.IsDirty);
        SaveAll();
        Assert.False(Blocks.IsDirty);
        var after = Files(root);
        var changed = after.Where(f => before.GetValueOrDefault(f.Key) != f.Value).Select(f => f.Key).ToList();
        Assert.Single(changed);
        Assert.EndsWith(".blocks.json", changed[0], StringComparison.Ordinal);
        Assert.Equal(before.Count, after.Count);

        CloseWindow();
        Open(project);
        Tab("TabBlocks");
        Assert.True(Blocks.OpenScriptById(script));
        Assert.Equal(0.77, Blocks.Current!.AllNodes().First(n => n.Path == wait.Path).Inputs["seconds"].Literal!.Value.AsNumber(), 3);
        CloseWindow();

        var report = ProjectValidator.Validate(root);
        Assert.True(report.IsValid, string.Join("\n", report.Issues));
        Keep(root);
    }

    [AvaloniaFact]
    public void ASecondGame_IsMadeWithDrawingsBlocksPhysicsAndScreenElements()
    {
        var made = ProjectCreator.Create(_dir, "SecondGame", "blank");
        Open(made.ProjectFilePath);

        // Draw a hero with two costumes and put it in the scene.
        Click(Named<Button>("Draw"));
        Click(Named<Button>("Draw with Shapes"));
        var page = Get<DrawingWorkspace>("_drawingWorkspace");
        void Shape(Rgba color)
        {
            page.Editor.Set(o => { o.Fill = DrawPaint.Solid(color); o.Stroke = o.Stroke with { Width = 0 }; });
            Click(Named<ToggleButton>("Rectangle"));
            Point On(float x, float y) => page.Canvas.TranslatePoint(page.Canvas.ToScreen(new(x, y)), _w!)!.Value;
            Drag(On(40, 40), On(210, 210));
        }
        Shape(new(255, 80, 0));
        page.Editor.AddCostume(CostumeKind.Vector);
        Settle();
        Shape(new(0, 160, 255));
        var costumes = page.Editor.Drawing!.Costumes.Select(c => c.Name).ToList();
        SaveAll();
        page.Editor.SelectCostume(page.Editor.Drawing.Costumes[0].Id);
        Click(Named<Button>("Add to Scene"));
        var hero = Session.Selected!;

        // Physics and a floor, a label and a bar: what the menus of the Hierarchy, Inspector and UI Designer do.
        Session.Execute("Physics", () => { hero.Name = "Hero"; hero.AddComponent(new Rigidbody2D()); hero.AddComponent(new BoxCollider2D { Size = new(1.6f, 1.6f) }); });
        Session.Execute("Floor", () =>
        {
            var floor = Session.Scene.CreateObject("Floor");
            floor.Tag = "Ground";
            floor.Transform!.Position = new(0, -3, 0);
            floor.AddComponent(new SpriteRenderer { Size = new(16, 1) });
            floor.AddComponent(new BoxCollider2D { Size = new(16, 1) });
        });
        Click(Named<Button>("UI"));
        Click(Named<Button>("Add Label"));
        var label = Session.Selected!;
        Assert.NotNull(label.GetComponent<UiLabel>());
        Session.Execute("Name", () => label.Name = "Info");

        // The script: written as text here, because dragging every block is what TutorialTests do.
        var read = BlockCode.Parse($$"""
            script "Hero"
            var landed = 0
            var jumps = 0
            when collision("Ground") {
                landed += 1
                costume.switch("{{costumes[1]}}")
                ui.setText("Landed " & landed, "Info")
            }
            when keyPressed("Space") {
                jumps += 1
                movement.jump(8)
            }
            """);
        Assert.True(read.Document is not null && !read.Issues.Any(i => i.Severity == IssueSeverity.Error), string.Join("\n", read.Issues));
        read.Document!.Id = "hero";
        SaveAll();
        SafeFile.WriteAllText(made.FullPath("VisualScripts/Hero" + BlockScriptDocument.FileExtension), read.Document.Serialize());
        CloseWindow();

        Open(made.ProjectFilePath);
        hero = Session.Scene.Objects.Single(o => o.Name == "Hero");
        Session.Select(hero);
        Tab("TabBlocks");
        Assert.True(Blocks.OpenScriptById("hero"));
        Settle();
        Click(Assert.IsType<Button>(Blocks.AttachButton));
        SaveAll();
        CloseWindow();

        var report = ProjectValidator.Validate(made.RootPath);
        Assert.True(report.IsValid && report.Issues.Count == 0, string.Join("\n", report.Issues));
        Keep(made.RootPath);

        // Play it like the player does, without a window.
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = made.RootPath }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        var keys = new InputState();
        using var run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, keys));
        for (int i = 0; i < 240; i++)
        {
            if (i is 120 or 125) keys.SetKey(Tessera.Input.Key.Space, i == 120);
            run.Update(1f / 60);
            keys.NextFrame();
        }
        var played = run.Scene.Objects.Single(o => o.Name == "Hero");
        var script = played.GetComponent<VisualScript>()!;
        Assert.Equal((2, 1), (script.GetVariable("landed").AsNumber(), script.GetVariable("jumps").AsNumber()));
        Assert.Equal(1, played.GetComponent<SpriteRenderer>()!.Frame);
        Assert.Equal("Landed 2", run.Scene.Objects.Single(o => o.Name == "Info").GetComponent<UiLabel>()!.Text);
    }
}
