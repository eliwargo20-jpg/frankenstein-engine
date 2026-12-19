using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
using Tessera.Editor.SceneEditor;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;
using Point = Avalonia.Point;

namespace Tessera.Editor.Tests;

/// <summary>Making and changing particle effects in the real editor views.</summary>
public sealed class EffectEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-fx-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly EffectStore _store = new();
    private Window _window = new();

    public EffectEditorTests()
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
        _window = new Window { Width = 1000, Height = 900, Content = view };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return view;
    }

    private static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetName(c) == name);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private ParticleEffect AddPreset(string id) => _store.Add(ParticlePresets.All.First(p => p.Id == id).Build())!;
    private ParticleEffect OnDisk(string id) => ParticleEffectLibrary.Load(_project.RootPath, new IssueList()).Get(id)!;

    // ------------------------------------------------------------------------------------------------ store

    [AvaloniaFact]
    public void Edits_CanBeUndone_AndAreWrittenOnlyBySaving()
    {
        var id = AddPreset("fire").Id;
        var before = OnDisk(id).Emission.Rate.Max;
        _store.Edit(id, "Rate", e => e.Emission.Rate = 7);
        Assert.True(_store.IsDirty);
        Assert.Equal(before, OnDisk(id).Emission.Rate.Max);
        _store.Undo(id);
        Assert.False(_store.IsDirty);
        Assert.Equal(before, _store.Get(id)!.Emission.Rate.Max);
        _store.Redo(id);
        Assert.True(_store.SaveAll());
        Assert.Equal(7, OnDisk(id).Emission.Rate.Max);
        Assert.False(_store.IsDirty);
    }

    [AvaloniaFact]
    public void AddingAPresetTwice_KeepsItsPartsTogether_AndGivesFreeNames()
    {
        var (a, b) = (AddPreset("explosion"), AddPreset("explosion"));
        Assert.NotEqual(a.Name, b.Name);
        Assert.NotEmpty(b.UsedEffects);
        Assert.All(b.UsedEffects, id => Assert.NotNull(_store.Get(id)));
        Assert.Empty(a.UsedEffects.Intersect(b.UsedEffects));
        var issues = new IssueList();
        ParticleEffectLibrary.ValidateProject(_project, issues);
        Assert.DoesNotContain(issues.Items, i => i.Severity == IssueSeverity.Error);
    }

    [AvaloniaFact]
    public void DeletedEffect_LeavesACopyInTheBackups()
    {
        var e = AddPreset("smoke");
        Assert.True(_store.Delete(e.Id));
        Assert.False(File.Exists(_project.FullPath(e.RelativePath!)));
        Assert.Single(Directory.GetFiles(Path.Combine(_project.BackupPath, "Deleted")));
    }

    [AvaloniaFact]
    public void UnsavedEdit_IsRecoveredFromItsDraft()
    {
        var id = AddPreset("fire").Id;
        _store.Edit(id, "Rate", e => e.Emission.Rate = 7);
        _store.SaveDrafts(new DraftStore(_project));
        var reopened = new EffectStore();
        reopened.Attach(_project);
        Assert.True(reopened.RestoreDraft(Assert.Single(new DraftStore(_project).Find())));
        Assert.Equal(7, reopened.Get(id)!.Emission.Rate.Max);
        Assert.True(reopened.IsDirty);
    }

    [AvaloniaFact]
    public void DamagedEffectFile_IsReported_AndNotTouched()
    {
        var path = Path.Combine(_project.RootPath, "Effects", "Bad.effect.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ \"id\": ");
        _store.Attach(_project);
        Assert.NotEmpty(_store.LoadProblems);
        AddPreset("fire");
        _store.SaveAll();
        Assert.Equal("{ \"id\": ", File.ReadAllText(path));
    }

    // ------------------------------------------------------------------------------------------------ layers

    private static ParticlePreset Preset(string id) => ParticlePresets.All.First(p => p.Id == id);
    private string[] Layers(string id) => EffectStore.LayersOf(_store.Get(id)!).Select(s => s is null ? "(self)" : _store.Get(s.Effect.Id)!.Name).ToArray();

    [AvaloniaFact]
    public void Stacking_AddsMovesAndRemovesLayers_WithUndo()
    {
        var id = AddPreset("fire").Id;
        Assert.NotNull(_store.Stack(id, Preset("smoke")));
        Assert.NotNull(_store.Stack(id, Preset("sparks")));
        Assert.Equal(["(self)", "Smoke", "Sparks"], Layers(id)); // from back to front
        _store.MoveLayer(id, 1, -1);
        Assert.Equal(["Smoke", "(self)", "Sparks"], Layers(id));
        _store.MoveLayer(id, 0, -1); // already at the back
        _store.MoveLayer(id, 2, -1);
        Assert.Equal(["Smoke", "Sparks", "(self)"], Layers(id));
        _store.SaveAll();
        Assert.Equal(2, OnDisk(id).SubEffects.Effects.Count(s => s.Behind));
        _store.RemoveLayer(id, 0);
        Assert.Equal(["Sparks", "(self)"], Layers(id));
        Assert.Contains(_store.All, e => e.Name == "Smoke"); // only the layer is gone
        _store.Undo(id);
        Assert.Equal(["Smoke", "Sparks", "(self)"], Layers(id));
    }

    [AvaloniaFact]
    public void EveryPreset_CanBeStacked_AndAllLayersPlay()
    {
        foreach (var p in ParticlePresets.All)
        {
            var id = AddPreset("fire").Id;
            Assert.NotNull(_store.Stack(id, p));
        }
        var issues = new IssueList();
        ParticleEffectLibrary.ValidateProject(_project, issues); // the stacks themselves are not saved yet
        _store.SaveAll();
        ParticleEffectLibrary.ValidateProject(_project, issues);
        Assert.Empty(issues.Items);
    }

    [AvaloniaFact]
    public void StackingInACircle_OrTooDeep_IsRefusedWithAReason()
    {
        var (a, b, c) = (AddPreset("fire").Id, AddPreset("smoke").Id, AddPreset("explosion").Id);
        Assert.True(_store.Stack(a, b));
        Assert.False(_store.Stack(b, a));
        Assert.False(_store.Stack(a, a));
        Assert.Contains("play itself", _store.WhyNotStack(b, a));
        Assert.Contains("Too many", _store.WhyNotStack(b, c)); // fire > smoke > explosion > debris > smoke
        Assert.Null(_store.Stack(b, Preset("explosion")));
        Assert.True(_store.Stack(a, c));
    }

    [AvaloniaFact]
    public void Workspace_StacksTheShownPreset_OnTheEffectBefore()
    {
        var work = Show(new EffectWorkspace(_store));
        work.Select(Preset("fire"));
        Assert.DoesNotContain(work.GetVisualDescendants().OfType<Button>(), b => b.IsVisible && (AutomationProperties.GetName(b) ?? "").StartsWith("Stack on"));
        work.AddPreset(Preset("fire"));
        var fire = work.Selected!;
        work.Select(Preset("smoke"));
        Dispatcher.UIThread.RunJobs();
        Click(Named<Button>(work, "Stack on Fire"));
        Assert.Equal(fire, work.Selected);
        Assert.Equal(["(self)", "Smoke"], Layers(fire));
        var modules = Show(work.Modules);
        Click(Named<Button>(modules, "Move Smoke to the back"));
        Assert.Equal(["Smoke", "(self)"], Layers(fire));
        Dispatcher.UIThread.RunJobs();
        Click(Named<Button>(modules, "Edit layer Smoke"));
        Assert.Equal("Smoke", _store.Get(work.Selected)!.Name);
    }

    // ------------------------------------------------------------------------------------------------ makers

    [AvaloniaFact]
    public void Maker_IsChangedWithSliders_NamedAndAdded()
    {
        var work = Show(new EffectWorkspace(_store));
        Click(Named<Button>(work, "Make your own Slash"));
        var slash = Assert.IsType<SlashMaker>(work.SelectedMaker);
        _window.Close();
        var panel = Show(work.Modules);
        Named<Slider>(panel, "Size").Value = 3;
        Named<Slider>(panel, "Sparks").Value = 0;
        Named<CheckBox>(panel, "Flash").IsChecked = false;
        Assert.Equal((3f, 0, false), (slash.Size, slash.Sparks, slash.Flash));
        Assert.Empty(_store.All); // only previewed so far
        var name = Named<TextBox>(panel, "Name of the new effect");
        name.Focus();
        name.Text = "Ice Blade";
        Named<Slider>(panel, "Size").Focus(); // leaving the box takes the name over
        work.AddPreset(work.SelectedPreset!);
        Assert.Equal(["Ice Blade", "Ice Blade Edge", "Ice Blade Glow", "Ice Blade Lines"], _store.All.Select(e => e.Name));
        Assert.Equal(3, OnDisk(work.Selected!).Shape.Radius);
        Assert.Null(work.SelectedMaker);
        work.Select(slash);
        Click(Named<Button>(panel, "Start Over"));
        Assert.Equal(1.5f, slash.Size);
        Assert.Equal(1.5, Named<Slider>(panel, "Size").Value);
    }

    [AvaloniaFact]
    public void Maker_CanBeStackedOnAnEffect()
    {
        var work = Show(new EffectWorkspace(_store));
        work.AddPreset(Preset("fire"));
        var fire = work.Selected!;
        Click(Named<Button>(work, "Make your own Aura"));
        Dispatcher.UIThread.RunJobs();
        Click(Named<Button>(work, "Stack on Fire"));
        Assert.Equal(["(self)", "Aura"], Layers(fire));
    }

    [AvaloniaFact]
    public void Preview_GoesOnWhileASliderIsDragged()
    {
        var work = Show(new EffectWorkspace(_store));
        work.Select(EffectMaker.All()[2]);
        var canvas = work.Preview.Canvas;
        canvas.Playing = false;
        for (int i = 0; i < 30; i++) canvas.Step();
        var before = canvas.Time;
        var (library, effects) = (new ParticleEffectLibrary(), new AuraMaker { Size = 3 }.Build("Aura"));
        foreach (var e in effects) library.Put(e);
        canvas.Replace(library, effects[0].Id);
        canvas.Step();
        Assert.InRange(canvas.Time, before, before + 0.05f);
        Assert.True(canvas.Count > 0);
    }

    // ------------------------------------------------------------------------------------------------ modules

    [AvaloniaFact]
    public void ModuleCards_ChangeTheEffect()
    {
        var id = AddPreset("fire").Id;
        var view = Show(new EffectModulesView(_store));
        view.Show(id);
        Dispatcher.UIThread.RunJobs();

        Named<CheckBox>(view, "Use Collision").IsChecked = true;
        Assert.True(_store.Get(id)!.Collision.Enabled);

        Click(Named<Button>(view, "Look"));
        Dispatcher.UIThread.RunJobs();
        var duration = Named<TextBox>(view, "Duration");
        duration.Focus();
        duration.Text = "99999";
        _window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(600, _store.Get(id)!.Main.Duration); // kept inside the allowed range
        Assert.Equal("600", duration.Text);

        Click(Named<Button>(view, "Reset Main"));
        Assert.Equal(5, _store.Get(id)!.Main.Duration);
        _store.Undo(id);
        Assert.Equal(600, _store.Get(id)!.Main.Duration);
    }

    [AvaloniaFact]
    public void EverySettingOfEveryModule_HasAnEditor()
    {
        var id = _store.Add([new ParticleEffect { Name = "All" }])!.Id;
        _store.Edit(id, "All on", e =>
        {
            foreach (var m in e.Modules) m.Enabled = true;
            e.Emission.Bursts.Add(new ParticleBurst());
            e.SubEffects.Effects.Add(new SubEffect());
        });
        var view = Show(new EffectModulesView(_store));
        view.Show(id);
        Dispatcher.UIThread.RunJobs();
        var e = _store.Get(id)!;
        int expected = e.Modules.Sum(m => EffectSetting.Of(m.GetType()).Count) - 2 + EffectSetting.Of(typeof(ParticleBurst)).Count + EffectSetting.Of(typeof(SubEffect)).Count;
        int shown = view.GetLogicalDescendantsOfGrids().Sum(g => g.Children.OfType<TextBlock>().Count(t => Grid.GetColumn(t) == 0));
        Assert.Equal(expected, shown);
    }

    [AvaloniaFact]
    public void SettingsThatDoNotApply_AreHidden()
    {
        var id = _store.Add([new ParticleEffect { Name = "Shape" }])!.Id;
        var view = Show(new EffectModulesView(_store));
        view.Show(id);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Named<TextBox>(view, "Angle").IsVisible);
        Named<ComboBox>(view, "Shape").SelectedIndex = (int)EmitterShape.Line;
        Assert.False(Named<TextBox>(view, "Angle").IsVisible);
        Assert.True(Named<TextBox>(view, "Length").IsVisible);
    }

    // ------------------------------------------------------------------------------------------------ curves and gradients

    [AvaloniaFact]
    public void CurveEditor_AddsDragsAndDeletesPoints()
    {
        ParticleCurve? result = null;
        var editor = Show(new CurveEditor(ParticleCurve.Line(0, 1), null, 0, 1) { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top });
        editor.Changed += (c, _) => result = c;
        var canvas = editor.Canvas;
        Point At(Point p) => canvas.TranslatePoint(p, _window)!.Value;

        Assert.True(canvas.AddKey(0, 0.5f, 0.5f));
        Assert.Equal(3, result!.Keys.Count);
        var from = At(canvas.PointOf(0, 1));
        _window.MouseDown(from, MouseButton.Left);
        _window.MouseMove(from + new Avalonia.Vector(60, -1000)); // far above the top
        _window.MouseUp(from + new Avalonia.Vector(60, -1000), MouseButton.Left);
        Assert.Equal(1, result.Keys[1].Value);
        Assert.InRange(result.Keys[1].Time, 0.55f, 0.75f);

        _window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Assert.Equal(2, result.Keys.Count);
    }

    [AvaloniaFact]
    public void SteepHandles_NeverPushACurvePastItsLimits()
    {
        var canvas = new CurveCanvas(ParticleCurve.Through(0, 1, 0), null, 0, 1);
        canvas.SetKey(k => k with { Out = 500, In = 500 });
        Assert.All(canvas.Curves[0].Bake(), v => Assert.InRange(v, -0.001f, 1.001f));
    }

    [AvaloniaFact]
    public void GradientBar_AddsMovesAndDeletesStops()
    {
        var bar = Show(new GradientBar(ParticleGradient.Of("#FF0000", "#0000FF")) { Height = 64, Width = 420, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top });
        Point At(double x, double y) => bar.TranslatePoint(new Point(x, y), _window)!.Value;
        _window.MouseDown(At(210, 58), MouseButton.Left);
        _window.MouseMove(At(110, 58));
        _window.MouseUp(At(110, 58), MouseButton.Left);
        Assert.Equal(3, bar.Gradient.Colors.Count);
        Assert.Equal(0.25f, bar.Gradient.Colors[1].Time, 2);
        Assert.Equal(0.5f, bar.Gradient.Colors[1].Color.R, 1); // the color that was in the middle
        _window.MouseDown(At(210, 5), MouseButton.Left);
        _window.MouseUp(At(210, 5), MouseButton.Left);
        Assert.Equal(3, bar.Gradient.Alphas.Count);
        _window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Assert.Equal((3, 2), (bar.Gradient.Colors.Count, bar.Gradient.Alphas.Count));
    }

    // ------------------------------------------------------------------------------------------------ fine adjustments

    private EffectModulesView Cards(string id)
    {
        var view = Show(new EffectModulesView(_store));
        view.Show(id);
        Dispatcher.UIThread.RunJobs();
        return view;
    }

    private static TextBlock Label(Visual root, string text) => root.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text && t.Cursor is not null && t.IsEffectivelyVisible);

    [AvaloniaFact]
    public void Search_ShowsOnlySettingsThatMatch()
    {
        var view = Cards(AddPreset("fire").Id);
        var search = Named<TextBox>(view, "Search settings");
        search.Text = "glow";
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(Named<TextBox>(view, "Glow"));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBox>(), t => AutomationProperties.GetName(t) == "Duration");
        search.Text = "zzz";
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "No setting found.");
        search.Text = "";
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(Named<TextBox>(view, "Duration"));
    }

    [AvaloniaFact]
    public void DraggingALabel_ChangesItsNumber_InOneUndoStep()
    {
        var id = AddPreset("fire").Id;
        var view = Cards(id);
        var label = Label(view, "Duration");
        var at = label.TranslatePoint(new Point(5, 5), _window)!.Value;
        _window.MouseDown(at, MouseButton.Left);
        for (int i = 1; i <= 10; i++) _window.MouseMove(at + new Point(i * 5, 0));
        _window.MouseUp(at + new Point(50, 0), MouseButton.Left);
        Assert.Equal(7.5f, _store.Get(id)!.Main.Duration, 2); // 100 pixels double it
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("7.5", Named<TextBox>(view, "Duration").Text);
        _window.MouseMove(at + new Point(200, 0)); // not held any more
        Assert.Equal(7.5f, _store.Get(id)!.Main.Duration, 2);
        _store.Undo(id);
        Assert.Equal(5, _store.Get(id)!.Main.Duration);
    }

    [AvaloniaFact]
    public void ModuleSettings_CanBeCopiedToAnotherEffect()
    {
        var (from, to) = (AddPreset("fire").Id, AddPreset("smoke").Id);
        _store.Edit(from, "Look", e => (e.Look.Glow, e.Look.Opacity) = (0.7f, 0.4f));
        void Pick(string id, string card, string item)
        {
            var button = Named<Button>(Cards(id), $"Copy or paste {card}");
            var menu = (MenuFlyout)button.Flyout!;
            menu.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            var entry = menu.Items.OfType<MenuItem>().First(m => (string)m.Header! == item);
            if (entry.IsEnabled) entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            _window.Close();
        }
        Pick(from, "Look", "Copy these settings");
        var main = _store.Get(to)!.Main.ToJson().ToJsonString();
        Pick(to, "Main", "Paste settings"); // another card: nothing happens
        Assert.Equal(main, _store.Get(to)!.Main.ToJson().ToJsonString());
        Pick(to, "Look", "Paste settings");
        Assert.Equal((0.7f, 0.4f), (_store.Get(to)!.Look.Glow, _store.Get(to)!.Look.Opacity));
        _store.Undo(to);
        Assert.Equal(0, _store.Get(to)!.Look.Glow);
    }

    [AvaloniaFact]
    public void Layer_IsHiddenAndAdjustedInTheLayersCard_WithoutChangingItsEffect()
    {
        var fire = AddPreset("fire").Id;
        _store.Stack(fire, ParticlePresets.All.First(p => p.Id == "smoke"));
        var view = Cards(fire);
        var smoke = _store.Get(fire)!.SubEffects.Effects[^1].Effect.Id!;
        var before = _store.Get(smoke)!.Serialize();
        SubEffect Layer() => _store.Get(fire)!.SubEffects.Effects[^1];

        var shown = view.GetVisualDescendants().OfType<CheckBox>().First(c => AutomationProperties.GetName(c) == $"Show layer {_store.Get(smoke)!.Name}");
        shown.IsChecked = false;
        Assert.False(Layer().Shown);
        shown.IsChecked = true;

        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBox>(), t => AutomationProperties.GetName(t) == "Delay" && t.IsVisible);
        Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Adjust"));
        Dispatcher.UIThread.RunJobs();
        var delay = Named<TextBox>(view, "Delay");
        delay.Focus();
        delay.Text = "1.5";
        _window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(1.5f, Layer().Delay);
        Assert.Equal(before, _store.Get(smoke)!.Serialize());
    }

    [AvaloniaFact]
    public void OpeningALayer_KeepsTheWholeEffectPlaying_AndGoesBack()
    {
        var fire = AddPreset("fire").Id;
        _store.Stack(fire, ParticlePresets.All.First(p => p.Id == "smoke"));
        var smoke = _store.Get(fire)!.SubEffects.Effects[^1].Effect.Id!;
        _window = new Window { Width = 1300, Height = 900 };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,320") };
        var work = new EffectWorkspace(_store);
        Grid.SetColumn(work.Modules, 1);
        grid.Children.Add(work);
        grid.Children.Add(work.Modules);
        _window.Content = grid;
        _window.Show();
        work.Select(fire);
        Dispatcher.UIThread.RunJobs();
        Click(Named<Button>(work.Modules, $"Edit layer {_store.Get(smoke)!.Name}"));
        Dispatcher.UIThread.RunJobs();
        var texts = work.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.Contains('▸'));
        var back = work.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "← Back");
        Assert.True(back.IsVisible);
        Click(back);
        Dispatcher.UIThread.RunJobs();
        Assert.False(back.IsVisible);
    }

    // ------------------------------------------------------------------------------------------------ preview and workspace

    [AvaloniaFact]
    public void Workspace_PreviewsPresets_AddsThem_AndShowsEditsLive()
    {
        var work = Show(new EffectWorkspace(_store));
        var canvas = work.Preview.Canvas;
        work.Select(ParticlePresets.All.First(p => p.Id == "explosion"));
        canvas.Tick(0.05f);
        Assert.True(canvas.Count > 0);
        Assert.Empty(_store.All); // looking at a preset changes nothing

        work.AddPreset(ParticlePresets.All.First(p => p.Id == "fire"));
        var id = work.Selected!;
        for (int i = 0; i < 30; i++) canvas.Tick(0.05f);
        Assert.True(canvas.Count > 10);
        _store.Edit(id, "None", e => e.Emission.Enabled = false);
        for (int i = 0; i < 60; i++) canvas.Tick(0.05f);
        Assert.Equal(0, canvas.Count);
    }

    [AvaloniaFact]
    public void Preview_PausesAndStepsAndRepeatsTheSameWithTheSameSeed()
    {
        var id = AddPreset("sparks").Id;
        var canvas = Show(new EffectPreview()).Canvas;
        canvas.Show(_store.Library, id, _project);
        canvas.Playing = false;
        canvas.Restart();
        canvas.Tick(0.05f);
        Assert.Equal(0, canvas.Time);
        for (int i = 0; i < 40; i++) canvas.Step();
        Assert.Equal(40 / 60f, canvas.Time, 3);
        int count = canvas.Count;
        canvas.Restart();
        for (int i = 0; i < 40; i++) canvas.Step();
        Assert.Equal(count, canvas.Count);
        Assert.True(count > 0);
    }

    [AvaloniaFact]
    public void EffectThatOthersStart_IsStartedByThePreview()
    {
        AddPreset("explosion");
        var part = _store.All.First(e => e.Name.StartsWith("Debris Smoke"));
        var canvas = Show(new EffectPreview()).Canvas;
        canvas.Show(_store.Library, part.Id, _project);
        canvas.Tick(0.05f);
        Assert.True(canvas.StartedByOthers);
        Assert.Equal(10, canvas.Count);
    }

    [AvaloniaFact]
    public void VeryHeavyEffect_DoesNotBlockTheEditor()
    {
        var id = _store.Add([new ParticleEffect { Name = "Heavy" }])!.Id;
        _store.Edit(id, "Heavy", e => { e.Main.MaxParticles = ParticleEffect.MaxParticles; e.Emission.Rate = 10000; e.Main.Lifetime = 100; e.Force.Enabled = true; e.Force.Noise = 5; e.Trail.Enabled = true; });
        var canvas = Show(new EffectPreview()).Canvas;
        canvas.Show(_store.Library, id, _project);
        for (int i = 0; i < 150; i++) canvas.Tick(0.05f);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _store.Edit(id, "Edit", e => e.Main.Speed = 3);
        canvas.Invalidate();
        canvas.Tick(0.05f);
        Dispatcher.UIThread.RunJobs(); // the preview must leave time for the rest: this ends only when no tick is due
        Assert.True(watch.ElapsedMilliseconds < 3000, $"One edit took {watch.ElapsedMilliseconds} ms.");
    }

    // ------------------------------------------------------------------------------------------------ scene

    [AvaloniaFact]
    public async Task SelectedParticleSystem_PlaysInTheSceneView_AndIsDrawn()
    {
        var e = AddPreset("fire");
        var scene = new Scene("Main");
        var o = scene.CreateObject("Fire");
        o.AddComponent(new ParticleSystem2D { Effect = new AssetRef(e.Id) });
        var session = new EditorSession(_project, scene);
        var view = Show(new SceneViewport { Effects = _store });
        view.Attach(session);
        var system = session.Scene.FindByName("Fire")!.GetComponent<ParticleSystem2D>()!;
        session.Select(session.Scene.FindByName("Fire"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (system.AliveCount < 10 && watch.ElapsedMilliseconds < 5000) await Task.Delay(20); // the event loop runs, as in the editor
        Assert.True(system.AliveCount >= 10);
        Assert.True(watch.ElapsedMilliseconds < 2500, $"It took {watch.ElapsedMilliseconds} ms to make 10 particles.");
        session.Select((GameObject?)null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, system.AliveCount);
    }

    [AvaloniaFact]
    public void Inspector_ShowsTheModules_AndSharesTheirEdits()
    {
        var e = AddPreset("fire");
        var scene = new Scene("Main");
        scene.CreateObject("Fire").AddComponent(new ParticleSystem2D { Effect = new AssetRef(e.Id) });
        var session = new EditorSession(_project, scene);
        var inspector = Show(new InspectorPanel { Effects = _store });
        inspector.Attach(session);
        session.Select(session.Scene.FindByName("Fire"));
        Dispatcher.UIThread.RunJobs();
        Named<CheckBox>(inspector, "Use Trails").IsChecked = true;
        Assert.True(_store.Get(e.Id)!.Trail.Enabled);
        session.Select((GameObject?)null);
        session.Select(session.Scene.FindByName("Fire")); // the cards move to the new Inspector content
        Dispatcher.UIThread.RunJobs();
        Assert.True(Named<CheckBox>(inspector, "Use Trails").IsChecked);
    }

    // ------------------------------------------------------------------------------------------------ the whole window

    [AvaloniaFact]
    public async Task Window_UndoesSavesAndKeepsTheSceneSafe()
    {
        var old = Environment.GetEnvironmentVariable("FRANKENSTEIN_SETTINGS");
        Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", Path.Combine(_dir, "editor-settings.json"));
        try
        {
            var w = new Tessera.Editor.MainWindow.MainWindow(Directory.GetFiles(_project.RootPath, "*.gameproj").Single()) { Width = 1400, Height = 820 };
            _window = w;
            T Field<T>(string n) => (T)w.GetType().GetField(n, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
            object? Call(string n, params object[] a) => w.GetType().GetMethod(n, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, a);
            w.Show();
            for (int i = 0; i < 100 && Field<EditorSession?>("_session") is null; i++) await Task.Delay(50);
            var (session, store, work) = (Field<EditorSession>("_session"), Field<EffectStore>("_effects"), Field<EffectWorkspace>("_effectWorkspace"));
            work.AddPreset(ParticlePresets.All.First(p => p.Id == "fire"));
            var id = work.Selected!;
            session.CreateObject("Keep", null);
            int objects = session.Scene.Objects.Count;
            Call("EditEffect", id);
            store.Edit(id, "Rate", e => e.Emission.Rate = 7);
            await Task.Delay(50);

            w.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            Assert.NotEqual(7, store.Get(id)!.Emission.Rate.Max);
            Assert.Equal(objects, session.Scene.Objects.Count); // neither key reached the scene
            w.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control);
            Assert.Equal(7, store.Get(id)!.Emission.Rate.Max);
            Assert.Equal(true, w.GetType().GetProperty("HasUnsavedChanges", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w));
            w.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            Assert.Equal(7, OnDisk(id).Emission.Rate.Max);
            Assert.False(store.IsDirty);

            var duration = Named<TextBox>(work.ModulesView, "Duration"); // still being typed while Ctrl+S is pressed
            duration.Focus();
            duration.Text = "3";
            w.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            Assert.Equal(3, OnDisk(id).Main.Duration);
        }
        finally { Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", old); }
    }
}

internal static class EffectTestExtensions
{
    /// <summary>The grids with settings (two columns), also in folded cards.</summary>
    public static IEnumerable<Grid> GetLogicalDescendantsOfGrids(this Control root) =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<Grid>().Where(g => g.ColumnDefinitions.Count == 2 && g.ColumnDefinitions[0].Width.Value == 104);
}
