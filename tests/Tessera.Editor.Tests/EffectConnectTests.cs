using System.Numerics;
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
using Tessera.Editor.Effects;
using Tessera.Editor.Inspector;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Projects;
using Tessera.Validation;
using Point = Avalonia.Point;

namespace Tessera.Editor.Tests;

/// <summary>Controls of effects in the editor: the controls card, the Inspector, and connecting pieces with the mouse.</summary>
public sealed class EffectConnectTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-fxc-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly EffectStore _store = new();
    private Window _window = new();

    public EffectConnectTests()
    {
        _project = ProjectCreator.Create(_dir, "Game", "blank");
        _store.Attach(_project);
    }

    public void Dispose()
    {
        _window.Close();
        Directory.Delete(_dir, true);
    }

    private T Show<T>(T view) where T : Control
    {
        _window = new Window { Width = 1200, Height = 1000, Content = view };
        _window.Show();
        Wait();
        return view;
    }

    private static void Wait() => Dispatcher.UIThread.RunJobs();
    private static T Named<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetName(c) == name);
    private static bool Has(Visual root, string name) => root.GetVisualDescendants().OfType<Control>().Any(c => AutomationProperties.GetName(c) == name);
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Wait(); }
    private static MenuItem Item(ItemsControl menu, params string[] path)
    {
        MenuItem? at = null;
        foreach (var name in path)
            at = (at?.Items ?? menu.Items).OfType<MenuItem>().FirstOrDefault(i => i.Header as string == name)
                ?? throw new Xunit.Sdk.XunitException($"No '{name}' among: {string.Join(", ", (at?.Items ?? menu.Items).OfType<MenuItem>().Select(i => i.Header))}");
        return at!;
    }
    private static void Choose(ItemsControl menu, params string[] path)
    {
        var item = Item(menu, path);
        Assert.True(item.IsEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait();
    }

    private string Add(string preset = "fire") => _store.Add(ParticlePresets.All.First(p => p.Id == preset).Build())!.Id;
    private string AddPlain() { var e = new ParticleEffect { Name = "Plain" }; e.Color.Enabled = false; return _store.Add([e])!.Id; }
    private ParticleEffect Now(string id) => _store.Get(id)!;

    // ------------------------------------------------------------------------------------------------ controls card

    [AvaloniaFact]
    public void SimpleControls_AreAddedToAnOldEffectWithItsLayers()
    {
        var parts = ParticlePresets.All.First(p => p.Id == "explosion").Build();
        foreach (var e in parts) { foreach (var c in e.Controls.ToList()) e.RemoveSource(c.Id); foreach (var s in e.SubEffects.Effects) s.ControlLinks.Clear(); }
        var id = _store.Add(parts)!.Id;
        var view = new EffectModulesView(_store);
        view.Show(id);
        Show(new ScrollViewer { Content = view });
        Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add Color, Size and Speed"));
        Assert.Equal(["Color", "Size", "Speed"], Now(id).Controls.Select(c => c.Name));
        Assert.All(Now(id).SubEffects.Effects, s => Assert.Equal("color", s.ControlLinks["color"]));

        Named<Slider>(view, "Size").Value = 2;
        Assert.Equal(2, Now(id).FindControl("size")!.Value.Number);
        Assert.Equal("2", Named<TextBox>(view, "Size, number").Text);
        _store.Undo(id);
        Wait();
        Assert.Equal(1, Named<Slider>(view, "Size").Value);
        _store.Undo(id);
        Assert.Empty(Now(id).Controls);
    }

    [AvaloniaFact]
    public void Setting_BecomesAControl_AndIsDisconnected()
    {
        var id = AddPlain();
        _store.Edit(id, "x", e => e.Whole.Size = 0.4f);
        var view = new EffectModulesView(_store);
        view.Show(id);
        Show(new ScrollViewer { Content = view });
        ContextMenu MenuOf(string label)
        {
            var text = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == label && t.ContextMenu is not null);
            text.RaiseEvent(new ContextRequestedEventArgs()); // what a right-click does
            Wait();
            return text.ContextMenu!;
        }
        Choose(MenuOf("Size"), "Show as a Simple Control");
        var control = Assert.Single(Now(id).Controls);
        Assert.Equal(("Size", 0.4f), (control.Name, control.Value.Number));
        Assert.Equal(control.Id, Now(id).Whole.Links["size"].From);
        Assert.True(Has(view, "Size follows Size"));

        Choose(MenuOf("Speed"), "Connect to", "Size");
        Assert.Equal(control.Id, Now(id).Whole.Links["speed"].From);
        Click(Named<Button>(view, "Disconnect Speed"));
        Assert.False(Now(id).Whole.Links.ContainsKey("speed"));
        Choose(MenuOf("Size"), "Reset \"Size\"");
        Assert.Empty(Now(id).Whole.Links);
        Click(Named<Button>(view, "Remove control Size"));
        Assert.Empty(Now(id).Controls);
    }

    [AvaloniaFact]
    public void Layer_HasItsOwnValue_ForAControlOfItsEffect()
    {
        var (id, spark) = (AddPlain(), Add("sparks"));
        Assert.True(_store.Stack(id, spark));
        var view = new EffectModulesView(_store);
        view.Show(id);
        Show(new ScrollViewer { Content = view });
        view.Reveal("layer:0");
        Wait();
        var layer = view.GetVisualDescendants().OfType<Slider>().First(s => AutomationProperties.GetName(s) == "Size");
        layer.Value = 3;
        Assert.Equal(3, Now(id).SubEffects.Effects[0].ControlValues.Get("size")!.Value.Number);
        Assert.Equal(1, Now(spark).FindControl("size")!.Value.Number);
    }

    [AvaloniaFact]
    public void PastedSettings_LoseConnectionsTheOtherEffectDoesNotHave()
    {
        var (a, b) = (Add("fire"), AddPlain());
        var view = new EffectModulesView(_store);
        view.Show(a);
        Show(new ScrollViewer { Content = view });
        var linked = Now(a).Modules.First(m => m.Links.Count > 0 && !m.Always);
        void Use(string item)
        {
            var menu = (MenuFlyout)Named<Button>(view, $"Copy or paste {linked.Title}").Flyout!;
            menu.Items.OfType<MenuItem>().First(i => i.Header as string == item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait();
        }
        Use("Copy these settings");
        view.Show(b);
        Wait();
        Use("Paste settings");
        Assert.Empty(Now(b).Modules.First(m => m.Key == linked.Key).Links);
    }

    [AvaloniaFact]
    public void Inspector_GivesEveryObjectItsOwnValues()
    {
        var id = Add();
        var session = new EditorSession(_project, new Tessera.SceneManagement.Scene("Main"));
        var (a, b) = (session.Scene.CreateObject("A"), session.Scene.CreateObject("B"));
        foreach (var o in new[] { a, b }) o.AddComponent(new ParticleSystem2D { Effect = new AssetRef(id) });
        var panel = new InspectorPanel { Effects = _store };
        panel.Attach(session);
        Show(new ScrollViewer { Content = panel });
        session.Select(a);
        Wait();
        ParticleSystem2D Of(string name) => session.Scene.Objects.First(o => o.Name == name).GetComponent<ParticleSystem2D>()!;
        Named<Slider>(panel, "Size").Value = 2; // the first one is that of the object, above the settings of the effect
        Assert.Equal((2f, 0), (Of("A").Controls.Get("size")!.Value.Number, Of("B").Controls.Count));
        Assert.Equal(1, Now(id).FindControl("size")!.Value.Number);
        Click(Named<Button>(panel, "Reset Size"));
        Assert.Equal(0, Of("A").Controls.Count);
        session.Undo();
        Wait();
        Assert.Equal(2, Of("A").Controls.Get("size")!.Value.Number);
    }

    // ------------------------------------------------------------------------------------------------ connecting

    private EffectWorkspace Workspace(string id)
    {
        var w = new EffectWorkspace(_store);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,300"), Children = { w, w.Modules } };
        Grid.SetColumn(w.Modules, 1);
        Show(grid);
        w.Select(id);
        w.GetVisualDescendants().OfType<ToggleButton>().First(b => b.Content as string == "Connect").IsChecked = true;
        Wait();
        _window.CaptureRenderedFrame();
        return w;
    }

    private static EffectPiece Piece(EffectConnectCanvas c, string key) => c.Pieces.FirstOrDefault(p => p.Key == key) ?? throw new Xunit.Sdk.XunitException($"No piece {key} among {string.Join(", ", c.Pieces.Select(p => p.Key))}");

    private void Pull(EffectConnectCanvas c, Point from, Point to)
    {
        Point At(Point p) => c.TranslatePoint(c.ToScreen(p), _window)!.Value;
        _window.MouseDown(At(from), MouseButton.Left);
        _window.MouseMove(At(from + (to - from) / 2));
        _window.MouseMove(At(to));
        _window.MouseUp(At(to), MouseButton.Left);
        Wait();
        _window.CaptureRenderedFrame();
    }

    [AvaloniaFact]
    public void Wire_FromAControlToASetting_ConnectsIt_AndPulledOffDisconnectsIt()
    {
        var id = AddPlain();
        _store.Edit(id, "x", e => { e.Controls.Add(new EffectControl { Id = "power", Name = "Power", Value = EffectValue.Of(2) }); e.Controls.Add(new EffectControl { Id = "paint", Name = "Paint", Value = EffectValue.Of(Color.White) }); });
        var c = Workspace(id).Connect.Canvas;
        EffectPiece power = Piece(c, "power"), main = Piece(c, "module:main");
        Pull(c, power.Out(power.Outputs[0]), main.Bounds.Center);
        Assert.Empty(Now(id).Main.Links); // several settings fit, so it asks
        Assert.DoesNotContain(c.Menu!.Items.OfType<MenuItem>(), i => i.Header as string == "Color");
        Choose(c.Menu, "Size");
        c.Menu.Close();
        Assert.Equal("power", Now(id).Main.Links["size"].From);

        main = Piece(c, "module:main");
        var row = main.Inputs.First(i => i.Label == "Size");
        // A color does not fit on a number: nothing happens.
        var paint = Piece(c, "paint");
        Pull(c, paint.Out(paint.Outputs[0]), main.In(row));
        Assert.Equal("power", Now(id).Main.Links["size"].From);
        // Pulled off and dropped on nothing.
        Pull(c, main.In(row), new Point(main.In(row).X - 30, main.Bounds.Bottom + 400));
        Assert.Empty(Now(id).Main.Links);
        _store.Undo(id);
        Assert.Equal("power", Now(id).Main.Links["size"].From);
    }

    [AvaloniaFact]
    public void Module_IsSwitchedOffByPullingItsWire_AndOnAgain()
    {
        var id = Add();
        var c = Workspace(id).Connect.Canvas;
        var color = Piece(c, "module:color");
        Pull(c, color.In(color.Inputs[0]), new Point(-40, 700));
        Assert.False(Now(id).Color.Enabled);
        color = Piece(c, "module:color");
        Assert.True(color.Off);
        var root = Piece(c, "effect");
        Pull(c, root.Out(root.Outputs[0]), color.In(color.Inputs[0]));
        Assert.True(Now(id).Color.Enabled);
        // The start settings always belong to an effect.
        var main = Piece(c, "module:main");
        Pull(c, main.In(main.Inputs[0]), new Point(-40, 700));
        Assert.Contains(Piece(c, "module:main").Inputs, i => i is { Socket: null, From: not null });
        // Dropped on an empty place, the wire offers the modules that are off.
        Pull(c, Piece(c, "effect").Out(root.Outputs[0]), new Point(-40, 700));
        Choose(c.Menu!, "Collision");
        c.Menu!.Close();
        Assert.True(Now(id).Collision.Enabled);
        Assert.InRange(Vector2.Distance(new Vector2(-40, 700), Now(id).Places["module:collision"]), 0, 3);
    }

    [AvaloniaFact]
    public void AddedEffect_StartsAtTheMomentItIsWiredTo()
    {
        var (id, other) = (AddPlain(), Add("sparks"));
        _store.Stack(id, other);
        var c = Workspace(id).Connect.Canvas;
        EffectPiece root = Piece(c, "effect"), added = Piece(c, $"added:{other}#1");
        Pull(c, root.Out(root.Outputs.First(o => o.Id == "Death")), added.Bounds.TopLeft + new Point(60, 12));
        Assert.Equal(SubEffectWhen.Death, Now(id).SubEffects.Effects[0].When);
        // Particles go to modules, not to added effects.
        Pull(c, root.Out(root.Outputs[0]), added.Bounds.TopLeft + new Point(60, 12));
        Assert.Equal(SubEffectWhen.Death, Now(id).SubEffects.Effects[0].When);
        added = Piece(c, added.Key);
        Pull(c, added.In(added.Inputs[0]), new Point(-40, 700));
        Assert.False(Now(id).SubEffects.Effects[0].Shown);
        // Its color control follows a new control of this effect.
        added = Piece(c, added.Key);
        Pull(c, added.In(added.Inputs.First(i => i.Label == "Color")), new Point(0, 500));
        Choose(c.Menu!, "New Control");
        c.Menu!.Close();
        Assert.Equal(Assert.Single(Now(id).Controls).Id, Now(id).SubEffects.Effects[0].ControlLinks["color"]);
    }

    [AvaloniaFact]
    public void Calculation_IsMadeFromAWire_AndCannotGoInACircle()
    {
        var id = Add();
        var c = Workspace(id).Connect.Canvas;
        var size = Piece(c, "size");
        Pull(c, size.Out(size.Outputs[0]), new Point(0, 500));
        Choose(c.Menu!, "Calculation: Add");
        c.Menu!.Close();
        var made = Assert.Single(Now(id).Calculations);
        Assert.Equal("size", made.Links["a"].From);
        var piece = Piece(c, made.Id);
        Pull(c, piece.Out(piece.Outputs[0]), piece.In(piece.Inputs.First(i => i.Label == "B")));
        Assert.Single(Now(id).Calculations[0].Links);
        Assert.DoesNotContain(new Point(0, 500), c.Pieces.Where(p => p != Piece(c, made.Id)).Select(p => p.At));
    }

    [AvaloniaFact]
    public void Pieces_AreMovedAndTidiedAndRemoved_WithUndo()
    {
        var id = Add();
        var c = Workspace(id).Connect.Canvas;
        var size = Piece(c, "size");
        var from = size.Bounds.TopLeft + new Point(60, 12);
        Pull(c, from, from + new Point(30, 400));
        Assert.Equal(new Vector2((float)size.At.X, (float)size.At.Y), Now(id).Places["size"]);
        Assert.True(size.At.Y > 390);
        c.TidyUp();
        Assert.Empty(Now(id).Places);
        _store.Undo(id);
        Assert.Single(Now(id).Places);

        c.Focus();
        size = Piece(c, "size");
        Pull(c, size.Bounds.TopLeft + new Point(60, 12), size.Bounds.TopLeft + new Point(60, 12)); // a click selects it
        _window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        Wait();
        Assert.Null(Now(id).FindControl("size"));
        Assert.DoesNotContain(Now(id).Whole.Links.Values, l => l.From == "size");
        _store.Undo(id);
        Assert.NotNull(Now(id).FindControl("size"));
    }

    [AvaloniaFact]
    public void AutomaticPlaces_NeverOverlap_InAnyPreset()
    {
        foreach (var p in ParticlePresets.All)
        {
            var id = Add(p.Id);
            var pieces = EffectPieces.Of(Now(id), _store.Get);
            for (int i = 0; i < pieces.Count; i++)
                for (int j = 0; j < i; j++) Assert.False(pieces[i].Bounds.Intersects(pieces[j].Bounds), $"{p.Name}: {pieces[i].Title} and {pieces[j].Title}");
            Assert.Equal(pieces.Count, pieces.Select(x => x.Key).Distinct().Count());
            foreach (var x in pieces) foreach (var i in x.Inputs) if (i.From is { } f) Assert.Contains(pieces, y => y.Key == f.Piece && y.Outputs.Any(o => o.Id == f.Output));
        }
    }

    [AvaloniaFact]
    public void Preset_CannotBeConnectedBeforeItIsInTheProject()
    {
        var w = Workspace(Add());
        w.Select(ParticlePresets.All[0]);
        Wait();
        Assert.False(w.Connect.Canvas.IsVisible);
        Assert.Empty(w.Connect.Canvas.Pieces);
    }
}
