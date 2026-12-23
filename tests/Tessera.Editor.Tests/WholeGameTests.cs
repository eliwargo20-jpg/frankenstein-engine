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

    [AvaloniaFact]
    public void A3DGame_IsMadeFromTheMenus_WithBlocksOnly_SavedReopenedAndPlayed()
    {
        var made = ProjectCreator.Create(_dir, "ThirdGame", "blank");
        Open(made.ProjectFilePath);
        Click(_w!.FindControl<Button>("Btn3D")!);
        var camera = Session.Scene.Objects.Single(o => o.GetComponent<Camera>() is not null);
        Assert.Equal((SceneDimension.ThreeD, CameraProjection.Perspective), (Session.Scene.Dimension, camera.GetComponent<Camera>()!.Projection));
        Press(PhysicalKey.Z, RawInputModifiers.Control); // one step back brings the flat scene and camera
        Assert.Equal((SceneDimension.TwoD, CameraProjection.Orthographic), (Session.Scene.Dimension, Session.Scene.Objects.Single(o => o.GetComponent<Camera>() is not null).GetComponent<Camera>()!.Projection));
        Click(_w.FindControl<Button>("Btn3D")!);

        // The entries of the + menu of the Hierarchy.
        foreach (var o in Session.Scene.Objects.Where(o => o.GetComponent<Camera>() is null).ToList()) Session.Delete(o);
        var templates = Tessera.Editor.Hierarchy.ObjectTemplates.All.Where(t => t.Group == Tessera.Editor.Hierarchy.ObjectTemplates.Group3D).ToList();
        foreach (var t in templates) Assert.NotNull(t.Create(Session, null).Transform);
        Settle();
        Session.Execute("Places", () =>
        {
            void Put(string name, float x, float y, float z) => Session.Scene.FindByName(name)!.Transform!.Position = new(x, y, z);
            Put("Box", 0, 0.5f, -7);
            Put("Falling Box", 0, 3, -4);
            Put("Ball", 6, 3, 0);
            Put("Coin", 0, 0.6f, -2);
        });

        // Scripts are written as text here, because dragging every block is what TutorialTests do.
        void Script(string id, string code)
        {
            var read = BlockCode.Parse($"script \"{id}\"\n{code}");
            Assert.True(read.Document is not null && !read.Issues.Any(i => i.Severity == IssueSeverity.Error), string.Join("\n", read.Issues));
            read.Document!.Id = id;
            SafeFile.WriteAllText(made.FullPath($"VisualScripts/{id}{BlockScriptDocument.FileExtension}"), read.Document.Serialize());
        }
        Script("walker", """
            global var coins = 0
            when gameStarts {
                camera.followFrom("me", vectors.make(0, 5, 8))
                forever { motion3d.walk(motion3d.walkDirection(), 4) }
            }
            when keyPressed("Space") { if motion3d.isGrounded() { motion3d.jump(6) } }
            """);
        Script("coin", """
            global var coins = 0
            when gameStarts { forever { motion3d.turn(0, 3, 0) } }
            when triggerEnter("Player") {
                coins += 1
                scene.destroySelf()
            }
            """);
        SaveAll();
        CloseWindow();

        Open(made.ProjectFilePath);
        Assert.Equal(templates.Count + 1, Session.Scene.Objects.Count);
        foreach (var (id, on) in new[] { ("walker", "Player"), ("coin", "Coin") })
        {
            Session.Select(Session.Scene.FindByName(on));
            Tab("TabBlocks");
            Assert.True(Blocks.OpenScriptById(id));
            Settle();
            Click(Assert.IsType<Button>(Blocks.AttachButton));
        }
        SaveAll();
        CloseWindow();
        Open(made.ProjectFilePath); // once more: what was saved is what was made
        Assert.Equal(("walker", "coin"), (Session.Scene.FindByName("Player")!.GetComponent<VisualScript>()!.Script.Id, Session.Scene.FindByName("Coin")!.GetComponent<VisualScript>()!.Script.Id));
        CloseWindow();

        var report = ProjectValidator.Validate(made.RootPath);
        Assert.True(report.IsValid && report.Issues.Count == 0, string.Join("\n", report.Issues));
        Keep(made.RootPath);
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = made.RootPath }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        var keys = new InputState();
        using var run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, keys));
        void Frames(int n) { for (int i = 0; i < n; i++) { run.Update(1f / 60); keys.NextFrame(); } }
        GameObject? Find(string name) => run.Scene.FindByName(name);
        Frames(60);
        Assert.Equal(1, Find("Player")!.Transform!.Position.Y, 0.05f);
        Assert.InRange(Find("Ball")!.Transform!.Position.Y, 0.4f, 1.5f);
        keys.SetKey(Tessera.Input.Key.W, true);
        Frames(180);
        Assert.Null(Find("Coin"));
        Assert.Equal(1, Find("Player")!.GetComponent<VisualScript>()!.GetVariable("coins").AsNumber());
        Assert.Equal(-6, Find("Falling Box")!.Transform!.Position.Z, 0.1f); // pushed against the solid box
        Assert.Equal(-5, Find("Player")!.Transform!.Position.Z, 0.1f);
        Assert.True(System.Numerics.Vector3.Distance(Find("Main Camera")!.Transform!.Position, Find("Player")!.Transform!.Position + new System.Numerics.Vector3(0, 5, 8)) < 0.2f);
        keys.SetKey(Tessera.Input.Key.Space, true);
        Frames(15);
        Assert.True(Find("Player")!.Transform!.Position.Y > 1.8f);
    }

    [AvaloniaFact]
    public void ADrawing_ThatIsInAScene_CanBeChanged_AndTheObjectShowsTheNewPicture()
    {
        var made = ProjectCreator.Create(_dir, "Pictures", "blank");
        foreach (var kind in new[] { CostumeKind.Vector, CostumeKind.Bitmap })
        {
            Open(made.ProjectFilePath);
            Click(Named<Button>("Draw"));
            var page = Get<DrawingWorkspace>("_drawingWorkspace");
            if (kind == CostumeKind.Vector) Click(Named<Button>("Draw with Shapes")); // the first drawing; later ones come from the + menu
            else typeof(DrawingWorkspace).GetMethod("Create", Private, [typeof(bool), typeof(int)])!.Invoke(page, [true, 32]);
            Settle();
            void Box(Rgba color, float from, float to)
            {
                page.Editor.Set(o => { o.Fill = DrawPaint.Solid(color); o.Stroke = o.Stroke with { Width = 0 }; });
                Click(Named<ToggleButton>("Rectangle"));
                Point On(float at) => page.Canvas.TranslatePoint(page.Canvas.ToScreen(new(at / 100 * page.Editor.Drawing!.Width, at / 100 * page.Editor.Drawing.Height)), _w!)!.Value;
                Drag(On(from), On(to));
            }
            Box(new(255, 0, 0), 20, 60);
            SaveAll();
            Click(Named<Button>("Add to Scene"));
            var name = Session.Selected!.Name;
            var picture = Session.Selected!.GetComponent<SpriteRenderer>()!.Sprite.Id;
            var drawing = page.Editor.Drawing!.Id;
            string File() => made.FullPath(ProjectLoader.Open(made.RootPath).Project!.Assets.Get(picture)!.RelativePath);
            var before = Convert.ToHexString(SHA256.HashData(System.IO.File.ReadAllBytes(File())));
            SaveAll();
            CloseWindow();

            Open(made.ProjectFilePath);
            typeof(MainWindow.MainWindow).GetMethod("EditDrawing", Private)!.Invoke(_w, [drawing]);
            Settle();
            page = Get<DrawingWorkspace>("_drawingWorkspace");
            Box(new(0, 0, 255), 62, 90);
            SaveAll();
            Assert.NotEqual(before, Convert.ToHexString(SHA256.HashData(System.IO.File.ReadAllBytes(File()))));
            CloseWindow();

            var issues = new IssueList();
            var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = made.RootPath }, issues);
            Assert.True(game is not null && issues.Items.Count == 0, string.Join("\n", issues.Items));
            var used = game!.Scene.FindByName(name)!.GetComponent<SpriteRenderer>()!.Sprite.Id;
            Assert.Equal(picture, used); // the same reference, the new picture
            Assert.True(System.IO.File.Exists(made.FullPath(game.Project.Assets.Get(used)!.RelativePath)));
        }
    }
}
