using System.Numerics;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.AssetManagement;
using Tessera.Drawings;
using Tessera.Editor.Animations;
using Tessera.Editor.Drawings;
using Tessera.Editor.Drawings.Tools;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Validation;
using Drawing = Tessera.Drawings.Drawing;

namespace Tessera.Editor.Tests;

/// <summary>The Draw page, used like a person does: with the pointer, the keys and the buttons that are on screen.</summary>
public sealed class DrawingPageTests : IDisposable
{
    private static readonly Rgba Red = new(255, 0, 0), Blue = new(0, 0, 255);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-draw-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly DrawingStore _store = new();
    private Window _window = new();
    private DrawingWorkspace _page = null!;

    public DrawingPageTests()
    {
        _project = ProjectCreator.Create(_dir, "Game", "blank");
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        _store.Attach(_project);
    }

    public void Dispose()
    {
        _window.Close();
        Directory.Delete(_dir, true);
    }

    /// <summary>Lays out and draws, because the pointer finds what was drawn last.</summary>
    private void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        _window.CaptureRenderedFrame()?.Dispose();
        Dispatcher.UIThread.RunJobs();
    }
    private DrawingEditor E => _page.Editor;
    private Drawing D => E.Drawing!;

    private void Show(CostumeKind kind, int size = 64, bool crisp = false, double width = 1300, double height = 800)
    {
        _page = new DrawingWorkspace(_store);
        _window = new Window { Width = width, Height = height, Content = _page };
        _window.Show();
        _store.Add(new Drawing { Name = "Hero", Width = size, Height = size, Crisp = crisp, Costumes = { Costume.Empty(kind, "costume1", size, size) } });
        _page.Reload();
        Settle();
        _page.Canvas.Fit();
        _page.Canvas.Focus();
        Settle();
        Assert.True(Point.Distance(_page.Canvas.TranslatePoint(new(_page.Canvas.Bounds.Width / 2, _page.Canvas.Bounds.Height / 2), _window)!.Value, At(size / 2f, size / 2f)) < 1);
        for (int i = 0; i < 50 && _window.InputHitTest(At(size / 2f, size / 2f)) != _page.Canvas; i++) { Thread.Sleep(5); Settle(); }
        Assert.Same(_page.Canvas, _window.InputHitTest(At(size / 2f, size / 2f)));
    }

    private T Named<T>(string name) where T : Control => _window.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetName(c) == name && c.IsEffectivelyVisible);
    private void Click(Button b) { Assert.True(b.IsEffectivelyEnabled, $"{AutomationProperties.GetName(b)} is off"); b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Settle(); }
    private void Tool(string name) { Click(Named<Avalonia.Controls.Primitives.ToggleButton>(name)); Assert.Equal(name, E.Tool.Name); }
    private void Key(PhysicalKey key, RawInputModifiers mod = RawInputModifiers.None) { _window.KeyPressQwerty(key, mod); _window.KeyReleaseQwerty(key, mod); Settle(); }

    private Point At(float x, float y) => _page.Canvas.TranslatePoint(_page.Canvas.ToScreen(new(x, y)), _window)!.Value;
    private void Drag(params (float X, float Y)[] points) => Drag(RawInputModifiers.None, points);
    private void Drag(RawInputModifiers keys, params (float X, float Y)[] points)
    {
        var a = At(points[0].X, points[0].Y);
        _window.MouseMove(a, keys);
        _window.MouseDown(a, MouseButton.Left, keys);
        foreach (var (x, y) in points.Skip(1)) _window.MouseMove(At(x, y), keys | RawInputModifiers.LeftMouseButton);
        var b = At(points[^1].X, points[^1].Y);
        _window.MouseUp(b, MouseButton.Left, keys);
        Settle();
    }
    private void Press(float x, float y) => Drag((x, y));
    private Rgba Pixel(int x, int y) => DrawingRenderer.Render(E.Costume!, D.Width, D.Height, D.Crisp)[x, y];
    private List<DrawItem> Items => E.Costume!.Layers.SelectMany(l => l.Items).ToList();
    private void Fill(Rgba c) => E.Set(o => { o.Fill = DrawPaint.Solid(c); o.Stroke = o.Stroke with { Width = 0 }; });

    // ------------------------------------------------------------------------------------------------ layout

    [AvaloniaFact]
    public void Layout_HasToolsLeft_PreviewUpperRight_SettingsBelowIt_AndCostumesAtTheBottom()
    {
        Show(CostumeKind.Vector);
        Rect In(Control c) => new(c.TranslatePoint(default, _window)!.Value, c.Bounds.Size);
        var (tools, canvas, preview, costumes) = (In(_window.GetVisualDescendants().OfType<ToolPanel>().Single()), In(_page.Canvas), In(_page.Preview), In(_page.Costumes));
        var colors = In(_window.GetVisualDescendants().OfType<PropertiesPanel>().Single());
        Assert.True(tools.Right <= canvas.X + 1 && canvas.Right <= preview.X, "tools, canvas, preview from left to right");
        Assert.True(preview.Right > _window.Width - 5 && preview.Bottom < _window.Height / 2, "the preview is in the upper right corner");
        Assert.True(colors.Y >= preview.Bottom && costumes.Y >= canvas.Bottom);
        Assert.True(canvas.Width > _window.Width * 0.6, "the canvas is the largest part");
    }

    [AvaloniaTheory]
    [InlineData(1300, 800)]
    [InlineData(760, 480)]
    public void Panels_CanBeHiddenAndReset_AndLeaveRoomInSmallWindows(int width, int height)
    {
        Show(CostumeKind.Vector, width: width, height: height);
        Assert.True(_page.Canvas.Bounds.Width >= 280 && _page.Canvas.Bounds.Height >= 120, $"canvas {_page.Canvas.Bounds}");
        double before = _page.Canvas.Bounds.Width;
        int told = 0;
        _page.ArrangementChanged += () => told++;
        _page.Arrangement = new DrawLayout { ShowTools = false, ShowPreview = false, ShowSettings = false, ShowCostumes = false };
        Settle();
        Assert.True(_page.Canvas.Bounds.Width > before + 200);
        Assert.False(_page.Preview.IsEffectivelyVisible);
        _page.Arrangement.Reset();
        _page.Arrangement = _page.Arrangement;
        Settle();
        Assert.True(_page.Preview.IsEffectivelyVisible);
        Assert.Equal(before, _page.Canvas.Bounds.Width);
    }

    [AvaloniaFact]
    public void EveryToolOnScreen_HasAName_ATip_AndAKey_AndNoTwoShareAKey()
    {
        Show(CostumeKind.Vector);
        foreach (var kind in new[] { CostumeKind.Vector, CostumeKind.Bitmap })
        {
            if (kind == CostumeKind.Bitmap) E.AddCostume(kind);
            Settle();
            var fit = E.Tools.Where(t => t.Fits(kind)).ToList();
            Assert.Equal(fit.Select(t => t.Name), _window.GetVisualDescendants().OfType<ToolPanel>().Single().GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Where(b => b.IsVisible).Select(b => AutomationProperties.GetName(b)!));
            Assert.Equal(fit.Count, fit.Select(t => t.Key).Distinct().Count());
            Assert.All(fit, t => Assert.True(t.Tip.Length > 10));
        }
    }

    // ------------------------------------------------------------------------------------------------ shapes

    [AvaloniaFact]
    public void Shapes_AreDrawnColoredGroupedAndUndone()
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Circle");
        Drag((4, 4), (20, 20), (28, 28));
        Tool("Rectangle");
        E.Set(o => o.Fill = DrawPaint.Solid(Blue));
        E.SelectNone();
        Drag((36, 36), (50, 50), (60, 60));
        Assert.Equal(2, Items.Count);
        Assert.Equal(Red, Pixel(16, 16));
        Assert.Equal(0, Pixel(5, 5).A); // outside the circle
        Assert.Equal(Blue, Pixel(37, 37));

        Key(PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(2, E.Selection.Count);
        E.SetStroke(E.Stroke with { Width = 2, Color = Rgba.White });
        Assert.All(Items.OfType<DrawPathItem>(), i => Assert.Equal(2, i.Stroke.Width));
        Key(PhysicalKey.G, RawInputModifiers.Control);
        Assert.IsType<DrawGroupItem>(Assert.Single(Items));
        Key(PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(2, Items.Count);

        while (_store.CanUndo(D.Id)) _store.Undo(D.Id);
        Assert.Empty(Items);
        while (_store.CanRedo(D.Id)) _store.Redo(D.Id);
        Assert.Equal(2, Items.Count);
        Assert.Equal(Blue, Pixel(50, 50));
    }

    [AvaloniaFact]
    public void Select_MovesAndStretches_AndDeleteRemoves()
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Rectangle");
        Drag((10, 10), (20, 20), (30, 30));
        Key(PhysicalKey.V);
        Assert.IsType<SelectTool>(E.Tool);
        Drag((20, 20), (25, 22), (30, 25));
        var b = E.SelectionBounds!.Value;
        Assert.True(Vector2.Distance(b.Min, new(20, 15)) < 1.5f, $"moved to {b}");
        Drag((b.Max.X, b.Max.Y), (45, 45), (50, 50));
        Assert.True(Vector2.Distance(E.SelectionBounds!.Value.Max, new(50, 50)) < 1.5f, $"stretched to {E.SelectionBounds}");
        var x = E.SelectionBounds!.Value.Min.X;
        Key(PhysicalKey.ArrowLeft);
        Assert.Equal(x - 1, E.SelectionBounds!.Value.Min.X, 3);
        Key(PhysicalKey.Delete);
        Assert.Empty(Items);
    }

    [AvaloniaFact]
    public void Pen_MakesAClosedShape_AndItsPointsCanBeMovedAndRounded()
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Pen");
        foreach (var (x, y) in new[] { (10f, 10f), (50f, 10f), (50f, 50f), (10f, 10f) }) Press(x, y);
        var shape = Assert.IsType<DrawPathItem>(Assert.Single(Items));
        Assert.True(shape.Contours[0].Closed);
        Assert.Equal(3, shape.Contours[0].Nodes.Count);
        Assert.Equal(Red, Pixel(45, 20));

        E.Select([shape.Id]);
        Key(PhysicalKey.A);
        var points = Assert.IsType<PointsTool>(E.Tool);
        Drag((50, 50), (45, 55), (40, 60));
        shape = (DrawPathItem)Items[0];
        Assert.True(Vector2.Distance(shape.Contours[0].Nodes[2].At, new(40, 60)) < 1, $"{shape.Contours[0].Nodes[2].At}");
        int straight = shape.Contours[0].Flatten().Count;
        points.SetSmooth(true);
        Assert.True(((DrawPathItem)Items[0]).Contours[0].Nodes[2] is { Smooth: true, Out: var way } && way.Length() > 5);
        Assert.True(((DrawPathItem)Items[0]).Contours[0].Flatten().Count > straight, "round lines have more steps");
    }

    [AvaloniaTheory]
    [InlineData(CombineMode.Union, 3)]
    [InlineData(CombineMode.Subtract, 1)]
    [InlineData(CombineMode.Intersect, 2)]
    public void TwoShapes_CanBeCombined(CombineMode mode, int where)
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Rectangle");
        Drag((5, 5), (30, 30), (40, 40));
        E.SelectNone();
        Drag((20, 20), (50, 50), (60, 60));
        E.SelectAll();
        E.Combine(mode);
        bool first = Pixel(10, 10).A > 0, both = Pixel(30, 30).A > 0, second = Pixel(55, 55).A > 0;
        Assert.Equal(where switch { 3 => (true, true, true), 1 => (true, false, false), _ => (false, true, false) }, (first, both, second));
    }

    // ------------------------------------------------------------------------------------------------ pixels

    [AvaloniaFact]
    public void NewPages_StartWithTheirOwnSettings()
    {
        Show(CostumeKind.Bitmap);
        foreach (var t in E.Tools.Where(t => t.Fits(CostumeKind.Bitmap)).ToList()) Tool(t.Name);
        E.AddCostume(CostumeKind.Vector);
        foreach (var t in E.Tools.Where(t => t.Fits(CostumeKind.Vector)).ToList()) Tool(t.Name);
        var (now, fresh) = (E.Options, new DrawOptions());
        Assert.All(typeof(DrawOptions).GetFields().Where(f => f.FieldType == typeof(float) || f.FieldType == typeof(int)), f => Assert.Equal((f.Name, f.GetValue(fresh)), (f.Name, f.GetValue(now))));
    }

    [AvaloniaFact]
    public void Brush_Paints_Eraser_TakesAway_AndOneStrokeIsOneUndoStep()
    {
        Show(CostumeKind.Bitmap);
        E.Set(o => { o.Fill = DrawPaint.Solid(Red); o.BrushSize = 10; o.Hardness = 1; o.Steady = 0; o.EraserSize = 6; });
        Tool("Brush");
        Drag((10, 32), (20, 32), (30, 32), (54, 32));
        Assert.Equal(Red, Pixel(32, 32));
        Assert.Equal(0, Pixel(32, 50).A);
        Tool("Eraser");
        Drag((32, 20), (32, 32), (32, 44));
        Assert.Equal(0, Pixel(32, 32).A);
        Assert.Equal(Red, Pixel(20, 32));
        _store.Undo(D.Id);
        Assert.Equal(Red, Pixel(32, 32));
        _store.Undo(D.Id);
        Assert.True(E.Costume!.Layers[0].Pixels!.IsBlank);
    }

    [AvaloniaFact]
    public void SelectedPixels_LimitTheBrush_AndCanBeMoved()
    {
        Show(CostumeKind.Bitmap);
        Fill(Red);
        Key(PhysicalKey.S);
        Drag((8, 8), (20, 20), (24, 24));
        Assert.NotNull(E.Mask);
        E.Set(o => (o.BrushSize, o.Hardness, o.Steady) = (30, 1, 0));
        Tool("Brush");
        Drag((16, 16), (30, 16), (50, 16));
        Assert.Equal(Red, Pixel(20, 16));
        Assert.Equal(0, Pixel(40, 16).A);
        Key(PhysicalKey.S);
        Drag((16, 16), (30, 30), (46, 46));
        Assert.Equal(0, Pixel(16, 16).A);
        Assert.Equal(Red, Pixel(46, 46));
        Key(PhysicalKey.Escape);
        Assert.Null(E.Mask);
    }

    [AvaloniaFact]
    public void PixelArt_StaysOnWholePixels_AndFillStopsAtEdges()
    {
        Show(CostumeKind.Bitmap, 16, crisp: true);
        Fill(Red);
        Tool("Pixel Pencil");
        Drag((8.5f, 0.5f), (8.5f, 8.5f), (8.5f, 15.5f));
        var p = E.Costume!.Layers[0].Pixels!;
        Assert.All(Enumerable.Range(0, 16), y => Assert.Equal(Red, p[8, y]));
        Assert.Equal(0, p[7, 8].A);
        E.Set(o => o.Fill = DrawPaint.Solid(Blue));
        Tool("Fill");
        Press(2.5f, 2.5f);
        p = E.Costume!.Layers[0].Pixels!;
        Assert.Equal((Blue, Red, 0), (p[0, 15], p[8, 3], p[9, 3].A));
        Tool("Eyedropper");
        Press(8.5f, 3.5f);
        Assert.Equal(Red, E.Fill.A);
    }

    [AvaloniaFact]
    public void Layers_AreDrawnOnTopOfEachOther_AndLockedOnesStayAsTheyAre()
    {
        Show(CostumeKind.Bitmap);
        E.Set(o => { o.Fill = DrawPaint.Solid(Red); o.BrushSize = 20; o.Hardness = 1; });
        Tool("Brush");
        Press(32, 32);
        Click(Named<Button>("Add layer"));
        E.Set(o => o.Fill = DrawPaint.Solid(Blue));
        Press(32, 32);
        Assert.Equal(Blue, Pixel(32, 32));
        E.EditLayer(E.LayerId!, "Hide", l => l.Visible = false);
        Assert.Equal(Red, Pixel(32, 32));
        Press(10, 10); // can't be seen, so nothing is painted
        Assert.True(E.Layer!.Pixels![10, 10].A == 0);
        E.EditLayer(E.LayerId!, "Show", l => l.Visible = true);
        Click(Named<Button>("Merge with the layer below"));
        Assert.Equal(Blue, Assert.Single(E.Costume!.Layers).Pixels![32, 32]);
    }

    // ------------------------------------------------------------------------------------------------ canvas and preview

    [AvaloniaFact]
    public void Canvas_ZoomsAtThePointer_PansWithSpace_AndFits()
    {
        Show(CostumeKind.Vector);
        var c = _page.Canvas;
        double fitted = c.Zoom;
        var at = At(10, 10);
        _window.MouseMove(at);
        _window.MouseWheel(at, new(0, 3));
        Assert.True(c.Zoom > fitted * 1.5);
        Assert.True(Point.Distance(at, At(10, 10)) < 1, "the point below the pointer stays there");
        Assert.Equal($"{c.Zoom * 100:0}%", Named<TextBlock>("Zoom").Text);

        var before = c.ToScreen(default);
        _window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        _window.MouseDown(at, MouseButton.Left);
        _window.MouseMove(at + new Avalonia.Vector(30, 20), RawInputModifiers.LeftMouseButton);
        _window.MouseUp(at + new Avalonia.Vector(30, 20), MouseButton.Left);
        _window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Assert.True(Point.Distance(before + new Avalonia.Vector(30, 20), c.ToScreen(default)) < 0.01);
        Assert.Empty(Items);
        Key(PhysicalKey.Digit0, RawInputModifiers.Control);
        Assert.Equal(fitted, c.Zoom, 6);
    }

    private Rgba OnScreen(Control c, Point p)
    {
        Settle();
        using var frame = _window.CaptureRenderedFrame()!;
        var at = c.TranslatePoint(p, _window)!.Value;
        using var stream = new MemoryStream();
        frame.Save(stream);
        return DrawingRenderer.Decode(stream.ToArray())[0][(int)at.X, (int)at.Y];
    }

    [AvaloniaFact]
    public void Preview_ShowsTheStroke_WhileItIsDrawn_WithoutSaving()
    {
        Show(CostumeKind.Bitmap);
        E.Set(o => { o.Fill = DrawPaint.Solid(Red); o.BrushSize = 40; o.Hardness = 1; o.Steady = 0; });
        Tool("Brush");
        var view = Named<Control>("Live preview");
        var middle = new Point(view.Bounds.Width / 2, view.Bounds.Height / 2);
        Assert.NotEqual(Red, OnScreen(view, middle));
        _window.MouseDown(At(32, 30), MouseButton.Left);
        _window.MouseMove(At(32, 34), RawInputModifiers.LeftMouseButton);
        Assert.True(_page.Canvas.IsBusy);
        Assert.Equal(Red, OnScreen(view, middle)); // the button is still held
        _window.MouseUp(At(32, 34), MouseButton.Left);
        Assert.True(_store.IsChanged(D.Id));
    }

    [AvaloniaFact]
    public void Preview_PlaysAllCostumes_AndStops()
    {
        Show(CostumeKind.Bitmap);
        Assert.False(Named<Button>("Play all costumes").IsEnabled);
        E.AddCostume(CostumeKind.Bitmap);
        E.AddCostume(CostumeKind.Vector);
        Settle();
        _page.Preview.Speed = 200;
        Click(Named<Button>("Play all costumes"));
        var seen = new HashSet<int>();
        for (int i = 0; i < 200 && seen.Count < 3; i++) { seen.Add(_page.Preview.Frame); Thread.Sleep(2); }
        Assert.Equal([0, 1, 2], seen.Order());
        Click(Named<Button>("Stop"));
        Assert.Equal(2, _page.Preview.Frame);
    }

    // ------------------------------------------------------------------------------------------------ costumes

    [AvaloniaFact]
    public void Costumes_AreAddedDuplicatedRenamedMovedAndDeleted()
    {
        Show(CostumeKind.Vector);
        E.AddCostume(CostumeKind.Bitmap);
        Click(Named<Button>("Duplicate costume"));
        Assert.Equal(["costume1", "costume2", "costume3"], D.Costumes.Select(c => c.Name));
        _page.AskName = (_, _, _) => Task.FromResult<string?>("jump");
        Click(Named<Button>("Rename"));
        Assert.Equal("jump", E.Costume!.Name);

        var (from, to) = (Named<Border>("Costume jump (open)"), Named<Border>("Costume costume1"));
        Point a = from.TranslatePoint(new(40, 40), _window)!.Value, b = to.TranslatePoint(new(5, 40), _window)!.Value;
        _window.MouseDown(a, MouseButton.Left);
        _window.MouseMove(a - new Avalonia.Vector(20, 0), RawInputModifiers.LeftMouseButton);
        _window.MouseMove(b, RawInputModifiers.LeftMouseButton);
        _window.MouseUp(b, MouseButton.Left);
        Settle();
        Assert.Equal(["jump", "costume1", "costume2"], D.Costumes.Select(c => c.Name));
        Click(Named<Button>("Delete costume"));
        Assert.Equal(["costume1", "costume2"], D.Costumes.Select(c => c.Name));
        _store.Undo(D.Id);
        Assert.Equal(3, D.Costumes.Count);
    }

    [AvaloniaFact]
    public void ChangingShapesIntoPixelsAndBack_KeepsTheOriginals()
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Rectangle");
        Drag((10, 10), (40, 40), (50, 50));
        E.ToPixels(default);
        Assert.Equal((CostumeKind.Bitmap, Red, 0), (E.Kind, Pixel(30, 30), Pixel(2, 2).A));
        E.ToShapes(8, false);
        Assert.Equal((CostumeKind.Vector, Red), (E.Kind, Pixel(30, 30)));
        Assert.NotEmpty(Items);
        Assert.Equal([CostumeKind.Vector, CostumeKind.Bitmap, CostumeKind.Vector], D.Costumes.Select(c => c.Kind));
        Assert.Single(D.Costumes[0].Layers[0].Items);
    }

    // ------------------------------------------------------------------------------------------------ saving

    [AvaloniaFact]
    public void Saved_AndOpenedAgain_NothingIsLost_AndTheGameSeesItsPicture()
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Rectangle");
        Drag((10, 10), (40, 40), (50, 50));
        E.AddCostume(CostumeKind.Bitmap);
        E.Set(o => (o.BrushSize, o.Hardness) = (20, 1));
        Tool("Brush");
        Press(32, 32);
        E.AddLayer();
        Assert.True(_store.SaveAll());
        var before = DrawingFormat.Serialize(D);

        var again = new DrawingStore();
        var project = ProjectLoader.Open(_project.ProjectFilePath).Project!;
        again.Attach(project);
        var d = again.Get(Assert.Single(again.All).Id)!;
        Assert.Equal(before, DrawingFormat.Serialize(d));
        Assert.Equal(2, d.Costumes[1].Layers.Count);
        var picture = project.Assets.Get(d.Texture)!;
        Assert.Equal((2, "costume1", "costume2"), (project.Assets.FrameCount(d.Texture), picture.Meta.Costumes[0], picture.Meta.Costumes[1]));
        var sheet = DrawingRenderer.Decode(File.ReadAllBytes(picture.FullPath))[0];
        Assert.Equal((Red, Red), (sheet[30, 30], sheet[sheet.Width - 32, sheet.Height - 32]));
        Assert.True(ProjectValidator.Validate(project.RootPath).IsValid);
    }

    [AvaloniaFact]
    public void Drafts_BringUnsavedDrawingsBack_AndDamagedFilesStayUntouched()
    {
        Show(CostumeKind.Bitmap);
        E.Set(o => o.Fill = DrawPaint.Solid(Red));
        Tool("Brush");
        Press(32, 32);
        var drafts = new DraftStore(_project);
        _store.SaveDrafts(drafts);

        var after = new DrawingStore();
        after.Attach(_project);
        Assert.True(after.Get(D.Id)!.Costumes[0].Layers[0].Pixels!.IsBlank);
        Assert.True(after.RestoreDraft(Assert.Single(drafts.Find())));
        Assert.Equal(Red, after.Get(D.Id)!.Costumes[0].Layers[0].Pixels![32, 32]);
        Assert.True(after.IsDirty);

        var file = _project.FullPath(_store.All.Single().Path);
        var text = File.ReadAllText(file)[..^60]; // cut off in the middle
        File.WriteAllText(file, text);
        var broken = new DrawingStore();
        broken.Attach(_project);
        Assert.Null(broken.Get(D.Id));
        Assert.True(broken.SaveAll());
        Assert.Equal(text, File.ReadAllText(file));
    }

    [AvaloniaFact]
    public void CostumesThatMove_TellWhatUsesThem()
    {
        Show(CostumeKind.Bitmap);
        E.AddCostume(CostumeKind.Bitmap);
        E.AddCostume(CostumeKind.Bitmap);
        _store.SaveAll();
        int[]? map = null;
        _store.CostumesMoved += (_, m) => map = m;
        E.MoveCostume(D.Costumes[2].Id, 0);
        E.SelectCostume(D.Costumes[1].Id);
        E.DeleteCostume();
        _store.SaveAll();
        Assert.Equal([-1, 1, 0], map!);
    }

    // ------------------------------------------------------------------------------------------------ files

    [AvaloniaFact]
    public async Task Import_BringsInPngAndSvg_AndSaysWhatWasLeftOut()
    {
        Show(CostumeKind.Vector);
        var red = new PixelImage(128, 32);
        for (int y = 0; y < 32; y++) for (int x = 0; x < 128; x++) red[x, y] = Red;
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='64' height='64'><rect x='8' y='8' width='40' height='40' fill='#0000ff'/><filter/><image href='x.png'/></svg>";
        await _page.ImportAsync([("wide.png", DrawingRenderer.Encode(red)), ("box.svg", Encoding.UTF8.GetBytes(svg)), ("bad.png", [1, 2, 3])], newDrawing: false);
        Assert.Equal(["costume1", "wide", "box"], D.Costumes.Select(c => c.Name));
        Assert.Equal((CostumeKind.Vector, Blue), (E.Kind, Pixel(20, 20)));
        E.SelectCostume(D.Costumes[1].Id);
        Assert.Equal((Red, 0), (Pixel(32, 32), Pixel(32, 20).A)); // made smaller, in its own proportions

        var said = _window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").First(t => t.Contains("bad.png"));
        Assert.Contains("smaller", said);
        await _page.ImportAsync([("wide.png", DrawingRenderer.Encode(red))], newDrawing: true);
        Assert.Equal((128, 32, "wide"), (D.Width, D.Height, D.Name));
        Assert.Equal(2, _store.All.Count);
    }

    [AvaloniaFact]
    public void Export_WritesPngSvgJpegAndSheets()
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Rectangle");
        Drag((16, 16), (40, 40), (48, 48));
        var shape = E.CostumeId!;
        List<(string Name, byte[] Bytes)> Write(ExportOptions o) => DrawingFiles.Write(D, shape, E.Selection.ToList(), E.Mask, o);
        PixelImage Read(ExportOptions o) => DrawingRenderer.Decode(Write(o).Single().Bytes)[0];

        var big = Read(new(Scale: 4));
        Assert.Equal((256, 256, Red, 0), (big.Width, big.Height, big[128, 128], big[4, 4].A));
        Assert.Equal(Rgba.White, Read(new(Format: ExportFormat.Jpeg))[2, 2]);
        var svg = Write(new(Format: ExportFormat.Svg)).Single();
        Assert.Equal("costume1.svg", svg.Name);
        Assert.Equal(Red, DrawingRenderer.Render(DrawingFiles.Read(svg.Name, svg.Bytes).Costumes[0], 64, 64, false)[30, 30]);
        var part = Read(new(ExportWhat.Selection));
        Assert.True(part.Width is >= 31 and <= 34, $"{part.Width}");

        E.AddCostume(CostumeKind.Bitmap);
        Assert.Throws<InvalidDataException>(() => Write(new(ExportWhat.EachCostume, ExportFormat.Svg)));
        Assert.Equal(["costume1.png", "costume2.png"], Write(new(ExportWhat.EachCostume)).Select(f => f.Name));
        var sheet = Read(new(ExportWhat.OneSheet, Gap: 2));
        Assert.Equal(66 * 2 * 66, sheet.Width * sheet.Height);
    }

    [AvaloniaFact]
    public void SpriteSheets_AreCutIntoPictures()
    {
        var sheet = new PixelImage(32, 32);
        sheet[1, 1] = Red;
        sheet[17, 1] = Blue;
        sheet[2, 18] = Red;
        var cut = DrawingFiles.CutSheet(sheet, 16, 16);
        Assert.Equal(3, cut.Count); // the last one is empty
        Assert.Equal((Red, Blue, Red), (cut[0][1, 1], cut[1][1, 1], cut[2][2, 2]));
        Assert.Equal(4, DrawingFiles.CutSheet(sheet, 16, 16, dropEmptyEnd: false).Count);
    }

    [AvaloniaFact]
    public void Canvas_IsCutAndTrimmed()
    {
        Show(CostumeKind.Vector);
        Fill(Red);
        Tool("Rectangle");
        Drag((16, 20), (40, 30), (48, 40));
        E.SelectNone();
        _page.Trim();
        Assert.Equal((32, 20), (D.Width, D.Height));
        Assert.Equal(Red, Pixel(0, 0));
        _store.Undo(D.Id);
        Assert.Equal((64, Red, 0), (D.Width, Pixel(30, 30), Pixel(2, 2).A));
    }

    // ------------------------------------------------------------------------------------------------ large ones

    [AvaloniaFact]
    public void LargeCanvas_WithManyLayers_StaysQuick()
    {
        Show(CostumeKind.Bitmap, 2048);
        for (int i = 0; i < 19; i++) E.AddLayer();
        E.Set(o => { o.Fill = DrawPaint.Solid(Red); o.BrushSize = 60; o.Steady = 0; });
        Tool("Brush");
        Drag((100, 100), (1900, 1900));
        _window.CaptureRenderedFrame()?.Dispose();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _window.MouseDown(At(300, 300), MouseButton.Left);
        const int moves = 30;
        for (int i = 0; i < moves; i++)
        {
            _window.MouseMove(At(300 + i * 20, 300 + i * 10), RawInputModifiers.LeftMouseButton);
            Settle();
            _window.CaptureRenderedFrame()?.Dispose();
        }
        _window.MouseUp(At(900, 600), MouseButton.Left);
        double each = clock.Elapsed.TotalMilliseconds / moves;
        Assert.True(each < 250, $"{each:0} ms for a move"); // generous, for a busy test computer; without the tiles it takes seconds
    }

    // ------------------------------------------------------------------------------------------------ the whole window

    [AvaloniaFact]
    public async Task Window_PutsDrawingsInTheScene_MakesAnimations_AndSaves()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var old = Environment.GetEnvironmentVariable("FRANKENSTEIN_SETTINGS");
        Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", Path.Combine(_dir, "editor-settings.json"));
        try
        {
            var w = new Tessera.Editor.MainWindow.MainWindow(_project.ProjectFilePath) { Width = 1400, Height = 820 };
            _window = w;
            T Field<T>(string n) => (T)w.GetType().GetField(n, hidden)!.GetValue(w)!;
            w.Show();
            for (int i = 0; i < 100 && Field<EditorSession?>("_session") is null; i++) await Task.Delay(50);
            var (session, store) = (Field<EditorSession>("_session"), Field<DrawingStore>("_drawings"));
            _page = Field<DrawingWorkspace>("_drawingWorkspace");
            var left = w.FindControl<Border>("LeftPanel")!;
            Assert.True(left.IsVisible);
            Click(Named<Button>("Draw"));
            Assert.False(left.IsVisible); // the page has panels of its own
            Click(_window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Draw with Shapes"));
            Fill(Red);
            Tool("Rectangle");
            Drag((60, 60), (150, 150), (200, 200));
            E.AddCostume(CostumeKind.Bitmap);
            int objects = session.Scene.Objects.Count;
            _page.Canvas.Focus();
            Key(PhysicalKey.Z, RawInputModifiers.Control); // the drawing, not the scene
            Assert.Single(D.Costumes);
            Key(PhysicalKey.Y, RawInputModifiers.Control);
            Assert.Equal(2, D.Costumes.Count);
            Key(PhysicalKey.S, RawInputModifiers.Control);
            Assert.False(store.IsDirty);
            Assert.Equal(true, session.Project.Assets.Get(D.Texture)?.Meta.IsSpriteSheet);

            E.SelectCostume(D.Costumes[1].Id);
            Click(Named<Button>("Add to Scene"));
            Assert.True(left.IsVisible);
            Assert.Equal(objects + 1, session.Scene.Objects.Count);
            var sprite = session.Selected!.GetComponent<SpriteRenderer>()!;
            Assert.Equal((D.Texture, 1, 2.56f), (sprite.Sprite.Id, sprite.Frame, sprite.Size.X));

            // The object keeps its costume when that gets another place.
            Click(Named<Button>("Draw"));
            E.MoveCostume(E.CostumeId!, 0);
            Key(PhysicalKey.S, RawInputModifiers.Control);
            Assert.Equal(0, session.Selected!.GetComponent<SpriteRenderer>()!.Frame);

            Click(Named<Button>("Animate"));
            var clip = Assert.Single(Field<AnimationStore>("_animations").All);
            Assert.Equal((D.Texture, 2), (clip.Texture, clip.FrameCount));
            Key(PhysicalKey.S, RawInputModifiers.Control); // or it asks before it closes
        }
        finally { Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", old); }
    }
}
